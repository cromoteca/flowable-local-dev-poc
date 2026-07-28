import { APIRequestContext, Page } from '@playwright/test';

const KEYCLOAK_URL = process.env.KEYCLOAK_URL ?? 'http://localhost:8180';
const FRUIT_API_URL = process.env.FRUITAPI_URL ?? 'http://localhost:8090';

/**
 * Signs in through the real Keycloak login page (not a mock) — the same identity
 * provider and password-grant-eligible client ("angular-app") used by the app itself,
 * so these tests exercise real authentication end-to-end.
 */
export async function loginAs(page: Page, username: string, password: string): Promise<void> {
  await page.goto('/menu');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL(/\/realms\/juice-bar\//);
  await page.locator('#username').fill(username);
  await page.locator('#password').fill(password);
  await page.locator('#kc-login').click();
  await page.waitForURL(url => !url.toString().includes('/realms/juice-bar/'));
}

/** Fetches a real access token via the resource-owner password grant, mirroring KeycloakTokenClient in fruit-api.Tests. */
export async function getToken(
  request: APIRequestContext,
  username: string,
  password: string,
  clientId = 'angular-app'
): Promise<string> {
  const response = await request.post(`${KEYCLOAK_URL}/realms/juice-bar/protocol/openid-connect/token`, {
    form: { grant_type: 'password', client_id: clientId, username, password }
  });
  if (!response.ok()) {
    throw new Error(`Keycloak token request failed for '${username}': ${response.status()} ${await response.text()}`);
  }
  const body = await response.json();
  return body.access_token as string;
}

/** Sets fruit stock directly via the API (manager-only) — test setup, not part of what's under test. */
export async function setStock(
  request: APIRequestContext,
  managerToken: string,
  fruitId: number,
  quantity: number
): Promise<void> {
  const response = await request.put(`${FRUIT_API_URL}/api/stock/${fruitId}`, {
    headers: { Authorization: `Bearer ${managerToken}` },
    data: { quantity }
  });
  if (!response.ok()) {
    throw new Error(`Failed to set stock for fruit ${fruitId}: ${response.status()} ${await response.text()}`);
  }
}
