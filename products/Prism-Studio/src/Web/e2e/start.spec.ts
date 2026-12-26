// The client starts, reaches Studio (or the mock server) and offers the person's workspaces.
import { expect, test } from '@playwright/test';

test('the client starts and offers the person\'s workspaces', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Your workspaces' })).toBeVisible();
  await page.getByRole('link', { name: /Customer care/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
});
