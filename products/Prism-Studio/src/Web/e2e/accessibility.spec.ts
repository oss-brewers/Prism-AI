// AccessibilitySuite (STU-UX-3; design 12, section 9): every screen and the main dialogs without an axe violation, in a real browser where
// contrast and layout count; and the keyboard journeys: skip links, the command palette, a dialog that keeps and returns focus.
import { expect, test } from '@playwright/test';
import { axeViolations, ws } from './helpers';

const screens = [
  `${ws}`, `${ws}/solutions`, `${ws}/solutions/support`, `${ws}/solutions/support/designs/intake`, `${ws}/apps`, `${ws}/apps/support-chat`,
  `${ws}/apps/support-chat/access`, `${ws}/apps/support-chat/chat/ses_1`, `${ws}/inbox`, `${ws}/runs`, `${ws}/runs/run_04/trace`,
  `${ws}/catalogue/models`, `${ws}/catalogue/playground`, `${ws}/catalogue/tools`, `${ws}/catalogue/mcp`, `${ws}/catalogue/skills`,
  `${ws}/catalogue/guardrails`, `${ws}/catalogue/sandboxes`, `${ws}/catalogue/prompts`, `${ws}/catalogue/secrets`,
  `${ws}/context/datasets`, `${ws}/context/datasets/ds_policies`, `${ws}/context/retrieval`, `${ws}/operate/usage`, `${ws}/operate/audit`,
  `${ws}/operate/evaluation`, `${ws}/operate/health`, `${ws}/settings/workspace`, `${ws}/settings/members`, `${ws}/settings/keys`,
  `${ws}/settings/policy`, `${ws}/settings/retention`, '/me', '/admin/workspaces', '/workspaces',
];

test.describe('every screen', () => {
  for (const path of screens) {
    test(path, async ({ page }) => {
      test.setTimeout(90_000);
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(`${path}${path.includes('?') ? '&' : '?'}mock-latency=0`);
      await expect(page.getByRole('heading', { level: 1 }).first()).toBeAttached({ timeout: 60_000 });
      // Not network idle: the inbox and a dataset hold their event streams open. A moment for the queries to answer.
      await page.waitForTimeout(800);
      expect(await axeViolations(page)).toEqual([]);
    });
  }
});

test('the main dialogs', async ({ page }) => {
  test.setTimeout(90_000);
  await page.setViewportSize({ width: 1440, height: 900 });
  const check = async (name: string) => {
    const dialog = page.getByRole('dialog', { name }).or(page.getByRole('alertdialog', { name }));
    await expect(dialog).toBeVisible();
    // After the opening motion: mid-fade, text is measured against a half-drawn surface.
    await page.waitForTimeout(500);
    expect(await axeViolations(page, '[role="dialog"], [role="alertdialog"]'), name).toEqual([]);
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
  };
  await page.goto(`${ws}/solutions?mock-latency=0`);
  await page.getByRole('button', { name: 'New solution' }).click();
  await check('New solution');
  await page.getByRole('link', { name: 'Support assistant' }).first().click();
  await page.getByRole('button', { name: 'New design' }).click();
  await check('New design');
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Apps' }).click();
  await page.getByRole('button', { name: 'New app' }).first().click();
  await check('New app');
  await page.getByRole('link', { name: 'Support chat' }).first().click();
  await page.getByRole('button', { name: 'Set live' }).click();
  await check('Set a version of Support chat live');
  await page.keyboard.press('Control+k');
  await expect(page.getByRole('combobox', { name: 'Command palette' })).toBeFocused();
  await page.waitForTimeout(500);
  expect(await axeViolations(page, '[role="dialog"]'), 'command palette').toEqual([]);
  await page.keyboard.press('Escape');
});

test('keyboard: the skip link reaches the content, and a dialog keeps focus and gives it back', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(`${ws}/apps?mock-latency=0`);
  await expect(page.getByRole('heading', { level: 1, name: 'Apps' })).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to content' })).toBeFocused();
  await page.keyboard.press('Enter');
  const opener = page.getByRole('button', { name: 'New app' }).first();
  await opener.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'New app' });
  await expect(dialog).toBeVisible();
  for (let i = 0; i < 8; i += 1) {
    await page.keyboard.press('Tab');
    expect(await page.evaluate(() => document.activeElement?.closest('[role="dialog"]') !== null), `focus left the dialog after ${i + 1} tabs`).toBe(true);
  }
  await page.keyboard.press('Escape');
  await expect(opener).toBeFocused();
});
