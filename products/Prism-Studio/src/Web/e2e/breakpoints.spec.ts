// BreakpointJourney (design 12, section 4.2): each area at each width. Nothing overflows sideways; the areas that work below 768 px work
// there, and the others say that they need a wider screen; the canvas is read-only below 1024 px with a notice.
import { expect, test } from '@playwright/test';
import { ws } from './helpers';

const areas = [
  { path: `${ws}`, heading: 'Home', narrow: true },
  { path: `${ws}/solutions`, heading: 'Build', narrow: false },
  { path: `${ws}/apps`, heading: 'Apps', narrow: true },
  { path: `${ws}/inbox`, heading: 'Inbox', narrow: true },
  { path: `${ws}/runs`, heading: 'Runs', narrow: true },
  { path: `${ws}/catalogue/models`, heading: 'Catalogue', narrow: false },
  { path: `${ws}/context/datasets`, heading: 'Context', narrow: false },
  { path: `${ws}/operate/usage`, heading: 'Operate', narrow: false },
  { path: `${ws}/settings/members`, heading: 'Settings', narrow: false },
  { path: '/me', heading: 'Account', narrow: true },
] as const;

const widths = [1440, 1100, 900, 600] as const;

for (const width of widths) {
  test(`every area at ${width} px`, async ({ page }) => {
    test.setTimeout(120_000);
    await page.setViewportSize({ width, height: 900 });
    for (const area of areas) {
      await page.goto(`${area.path}?mock-latency=0`);
      if (width < 768 && !area.narrow) {
        await expect(page.getByText('This needs a wider screen'), area.path).toBeVisible();
      } else {
        await expect(page.getByRole('heading', { level: 1, name: area.heading }), area.path).toBeVisible();
      }
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      expect(overflow, `${area.path} overflows by ${overflow} px at ${width} px`).toBeLessThanOrEqual(1);
    }
  });
}

test('the canvas is read-only below 1024 px, with a notice', async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 900 });
  await page.goto(`${ws}/solutions/support/designs/intake?mock-latency=0`);
  await expect(page.getByText('The canvas is read-only on a screen this narrow. Open it on a wider one to edit.')).toBeVisible({ timeout: 20_000 });
  await expect(page.getByRole('button', { name: 'Tidy' })).toBeDisabled();
});
