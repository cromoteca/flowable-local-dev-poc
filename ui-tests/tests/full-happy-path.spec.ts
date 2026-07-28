import { test, expect } from '@playwright/test';
import { loginAs, getToken, setStock } from './helpers';

// Fruit/recipe IDs as seeded in fruit-api/Program.cs (mirrors fruit-api.Tests/TestData.cs).
const MANGO_ID = 4;
const PINEAPPLE_ID = 12;
const ORANGE_ID = 3;

test('order flows through refill to collection, driven from the browser as customer, barista and stockroom', async ({ browser, request }) => {
  test.setTimeout(150_000);

  // Arrange: Mango is out of stock, so the claim will fail and force the refill path —
  // exercising the stockroom UI as well as the customer and barista ones.
  const managerToken = await getToken(request, 'manager1', 'test');
  await setStock(request, managerToken, MANGO_ID, 0);
  await setStock(request, managerToken, PINEAPPLE_ID, 10);
  await setStock(request, managerToken, ORANGE_ID, 10);

  // --- Customer: place the order ---
  const customerContext = await browser.newContext();
  const customerPage = await customerContext.newPage();
  await loginAs(customerPage, 'customer1', 'test');

  await customerPage.goto('/menu');
  const recipeCard = customerPage.locator('.recipe-card', { hasText: 'Tropical Sunshine' });
  await recipeCard.getByRole('button', { name: 'Add to cart' }).click();
  await customerPage.getByRole('link', { name: /Go to checkout/ }).click();
  await customerPage.getByRole('button', { name: 'Place order' }).click();

  await expect(customerPage.getByText('Order placed!')).toBeVisible();
  const successText = await customerPage.locator('.success-card').innerText();
  const orderId = successText.match(/order #(\d+)/i)?.[1];
  expect(orderId, `could not find an order id in: ${successText}`).toBeTruthy();
  const orderLabel = `Order #${orderId}`;

  // --- Barista: accept the order ---
  const baristaContext = await browser.newContext();
  const baristaPage = await baristaContext.newPage();
  await loginAs(baristaPage, 'barista1', 'test');
  await baristaPage.goto('/barista');

  // KNOWN GAP: before claiming, Flowable won't let the barista read case variables (403 "no
  // access"), so the pending card can't enrich itself with the order and falls back to a
  // plain label. Match on the single pending card rather than the order label.
  const pendingCard = baristaPage.locator('.task-card').filter({ hasText: 'Pending' });
  await expect(pendingCard).toHaveCount(1);
  await pendingCard.getByRole('button', { name: 'Accept Order' }).click();

  // The attempt-claim worker runs asynchronously, and the barista page polls for updates on
  // its own (no manual Refresh needed) — just wait for the order to land in "Waiting for
  // Stock" (insufficient Mango).
  const unavailableCard = baristaPage.locator('.task-card.unavailable', { hasText: orderLabel });
  await expect(unavailableCard).toBeVisible({ timeout: 20_000 });

  await unavailableCard.getByRole('button', { name: /Request Refills/ }).click();
  await expect(unavailableCard.getByRole('button', { name: 'Refills Requested ✓' })).toBeVisible();

  // --- Stockroom: fulfill the refill request ---
  const stockroomContext = await browser.newContext();
  const stockroomPage = await stockroomContext.newPage();
  await loginAs(stockroomPage, 'stockroom1', 'test');
  await stockroomPage.goto('/stockroom');

  const refillCard = stockroomPage.locator('.task-card', { hasText: orderLabel });
  await expect(refillCard).toBeVisible({ timeout: 20_000 });

  await refillCard.getByRole('button', { name: 'Ingredient Delivered ✓' }).click();
  await expect(refillCard).toBeHidden();

  // --- Barista: retry the claim, then prepare and mark ready ---
  // The barista page's own background poll picks up the fulfillment on its own.
  const preparingCard = baristaPage.locator('.task-card', { hasText: orderLabel }).filter({ hasText: 'Ingredients reserved' });
  await expect(unavailableCard.getByRole('button', { name: /Retry/ })).toBeEnabled({ timeout: 20_000 });
  await unavailableCard.getByRole('button', { name: /Retry/ }).click();

  // The retry re-runs the attempt-claim worker asynchronously — this hop has the longest chain
  // (complete task -> re-entry -> external worker poll cycle -> new task created -> next
  // background poll), so it gets a wider timeout than the other waits.
  await expect(preparingCard).toBeVisible({ timeout: 40_000 });
  await preparingCard.getByRole('button', { name: /Mark as Ready/ }).click();
  await expect(preparingCard).toBeHidden();

  // --- Customer: watch it become Ready and collect it ---
  // No reload needed — my-orders polls in the background too.
  await customerPage.goto('/my-orders');
  const orderCard = customerPage.locator('.order-card', { hasText: orderLabel });
  await expect(orderCard.getByText('Ready for pickup!')).toBeVisible({ timeout: 20_000 });

  await orderCard.getByRole('button', { name: /collected/ }).click();
  await expect(orderCard.getByText('Completed')).toBeVisible();
});
