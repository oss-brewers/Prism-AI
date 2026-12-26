// Real files uploaded through XMLHttpRequest with their progress, which jsdom cannot carry (T13.7 and T13.12 left this to the browser tier):
// a chat attachment sent with a message, and a document dropped into a dataset of the Context area.
import { expect, test } from '@playwright/test';
import { ws } from './helpers';

test('a chat attachment uploads and goes with the message', async ({ page }) => {
  await page.goto(`${ws}/apps/support-chat/chat/ses_2?mock-latency=0`);
  await page.locator('input[type="file"]').setInputFiles({ name: 'receipt.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4 receipt') });
  const chips = page.getByRole('list', { name: 'Attachments' });
  await expect(chips).toContainText('receipt.pdf');
  await expect(chips.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '1');
  await page.getByRole('textbox', { name: 'Message' }).fill('Here is the receipt');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: 'Messages' })).toContainText('receipt.pdf');
  await expect(page.getByRole('list', { name: 'Messages' })).toContainText('Your refund was issued on 12 December.');
});

test('a document uploads into a dataset', async ({ page }) => {
  await page.goto(`${ws}/context/datasets/ds_policies?mock-latency=0`);
  await expect(page.getByRole('list', { name: 'Documents' })).toBeVisible();
  await page.locator('input[type="file"]').setInputFiles({ name: 'Returns.txt', mimeType: 'text/plain', buffer: Buffer.from('Returns are accepted within 30 days.') });
  await expect(page.getByText('Returns.txt uploaded')).toBeVisible();
  await expect(page.getByRole('group', { name: 'Returns.txt' })).toContainText('Queued');
});
