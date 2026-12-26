// CanvasScaleJourney (STU-PERF-1; L10, section 6.5): a canvas of 200 steps is interactive within 1.5 s of opening, and a drag at 500 steps
// holds 50 frames a second. The canvas's module is loaded once first, so that the measure is the canvas and not the development server.
import { expect, test, type Locator, type Page } from '@playwright/test';
import { flowOf, writeDraft, ws } from './helpers';

/** A step drawn inside the canvas's visible box (steps a little outside it are drawn too, ready for a pan). */
async function stepInView(page: Page): Promise<Locator> {
  const id = await page.evaluate(() => {
    const area = document.querySelector('.react-flow')!.getBoundingClientRect();
    const inside = [...document.querySelectorAll<HTMLElement>('.react-flow__node')].find((n) => {
      const r = n.getBoundingClientRect();
      return r.left > area.left + 20 && r.top > area.top + 20 && r.right < area.right - 220 && r.bottom < area.bottom - 140;
    });
    return inside?.dataset.id ?? null;
  });
  expect(id).not.toBeNull();
  return page.locator(`.react-flow__node[data-id="${id}"]`);
}

async function openIntake(page: Page): Promise<number> {
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Build' }).click();
  await page.getByRole('link', { name: 'Support assistant' }).first().click();
  const started = Date.now();
  await page.getByRole('link', { name: 'Intake' }).first().click();
  // Only the steps in view are drawn (onlyRenderVisibleElements past 100): one of them is the measure.
  await expect(page.locator('.react-flow__node').first()).toBeAttached({ timeout: 10_000 });
  // Interactive: a step takes a double-click and opens its settings.
  const box = (await (await stepInView(page)).boundingBox())!;
  await page.mouse.dblclick(box.x + box.width / 2, box.y + box.height / 2);
  await expect(page.getByRole('complementary', { name: /^Settings of / })).toBeVisible();
  return Date.now() - started;
}

// One at a time: each measure has the machine to itself.
test.describe.configure({ mode: 'serial' });

test.beforeEach(async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  // Without the mock server's made-up latency: the measure is the canvas.
  await page.goto(`${ws}/solutions/support/designs/triage-agent?mock-latency=0`);
  await expect(page.getByRole('application', { name: /^Canvas/ })).toBeVisible();
});

test('200 steps are interactive within 1.5 s', async ({ page }, info) => {
  await writeDraft(page, 'support', 'intake', flowOf(200));
  const took = await openIntake(page);
  info.annotations.push({ type: 'interactive', description: `${took} ms` });
  expect(took).toBeLessThan(1500);
});

test('a drag at 500 steps holds 50 frames a second', async ({ page }, info) => {
  await writeDraft(page, 'support', 'intake', flowOf(500));
  await openIntake(page);
  const box = (await (await stepInView(page)).boundingBox())!;
  await page.evaluate(() => {
    const w = window as unknown as { frames_: number[]; counting: boolean };
    w.frames_ = [];
    w.counting = true;
    const tick = (t: number) => { w.frames_.push(t); if (w.counting) requestAnimationFrame(tick); };
    requestAnimationFrame(tick);
  });
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 60; i += 1) {
    await page.mouse.move(box.x + box.width / 2 + i * 6, box.y + box.height / 2 + i * 3);
    await page.waitForTimeout(16);
  }
  await page.mouse.up();
  const fps = await page.evaluate(() => {
    const w = window as unknown as { frames_: number[]; counting: boolean };
    w.counting = false;
    const f = w.frames_;
    return f.length > 1 ? ((f.length - 1) * 1000) / (f[f.length - 1]! - f[0]!) : 0;
  });
  info.annotations.push({ type: 'fps', description: fps.toFixed(1) });
  expect(fps).toBeGreaterThanOrEqual(50);
});
