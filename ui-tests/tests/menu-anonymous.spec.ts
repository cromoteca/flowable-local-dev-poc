import { test, expect } from '@playwright/test';

test('an anonymous visitor sees a sign-in prompt on the menu, not a load error', async ({ page }) => {
  await page.goto('/menu');

  const authPrompt = page.locator('.auth-prompt');
  await expect(authPrompt.getByText('Sign in to view the menu.')).toBeVisible();
  await expect(authPrompt.getByRole('button', { name: 'Sign in' })).toBeVisible();

  // Regression guard: recipes must never be fetched (and therefore never fail) before login.
  await expect(page.getByText('Could not load the menu')).toHaveCount(0);
  await expect(page.locator('.recipe-card')).toHaveCount(0);
});
