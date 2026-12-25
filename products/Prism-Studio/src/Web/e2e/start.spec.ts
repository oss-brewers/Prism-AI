// The first journey: the client starts, reaches Studio (or the mock server) and shows who is signed in. T13.13 writes the journeys of
// STU-UX-1 and STU-UX-2.
import { expect, test } from '@playwright/test';

test('the client starts and shows who is signed in', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Prism AI Studio' })).toBeVisible();
  await expect(page.getByText(/^Signed in as /)).toBeVisible();
});
