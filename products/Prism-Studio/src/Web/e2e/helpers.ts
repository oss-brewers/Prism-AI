// What the journeys share: the workspace's address, axe run in the page, and a draft written through the API the page itself uses (the mock
// server's worker answers it in the "mock" project; the host answers it in the "host" project).
import { createRequire } from 'node:module';
import { expect, type Page } from '@playwright/test';

export const ws = '/w/default';
const require = createRequire(import.meta.url);

/** Runs axe in the page and returns its violations, each with the nodes it found them on. */
export async function axeViolations(page: Page, include?: string): Promise<{ id: string; impact: string | null; help: string; nodes: string[] }[]> {
  await page.addScriptTag({ path: require.resolve('axe-core/axe.min.js') });
  return page.evaluate(async (selector) => {
    const axe = (window as unknown as { axe: { run: (c: unknown, o: unknown) => Promise<{ violations: { id: string; impact: string | null; help: string; nodes: { target: string[] }[] }[] }> } }).axe;
    // Fluent's focus manager places hidden, focusable sentinels (data-tabster-dummy) at the edges of trapped areas and moves focus on at
    // once when they receive it; axe's aria-hidden-focus cannot know that. They are left out; everything else is checked.
    const exclude = [['[data-tabster-dummy]']];
    const result = await axe.run(selector ? { include: [[selector]], exclude } : { exclude }, { resultTypes: ['violations'] });
    return result.violations.map((v) => ({ id: v.id, impact: v.impact, help: v.help, nodes: v.nodes.map((n) => n.target.join(' ')) }));
  }, include ?? null);
}

export async function expectAccessible(page: Page, include?: string): Promise<void> {
  expect(await axeViolations(page, include)).toEqual([]);
}

/** Writes a design's draft through the API from the page, against the hash it reads first. */
export async function writeDraft(page: Page, solution: string, design: string, document: unknown): Promise<void> {
  const status = await page.evaluate(async ({ solution, design, document }) => {
    const base = `/api/v1/workspaces/default/solutions/${solution}/designs/${design}/draft`;
    const draft = await (await fetch(base)).json() as { documentHash: string };
    const put = await fetch(base, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ baseHash: draft.documentHash, document }) });
    return put.status;
  }, { solution, design, document });
  expect(status).toBe(200);
}

/** A flow of n message steps in a grid, each connected to the next. */
export function flowOf(n: number): unknown {
  const nodes = [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } },
    ...Array.from({ length: n - 1 }, (_, i) => ({ id: `m${i}`, type: 'message', name: `Message ${i}`, config: { text: `Step ${i}` } }))];
  const edges = nodes.slice(1).map((node, i) => ({ from: nodes[i]!.id, to: node.id }));
  const layout = Object.fromEntries(nodes.map((node, i) => [node.id, { x: (i % 20) * 280, y: Math.floor(i / 20) * 160 }]));
  return { schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] }, nodes, edges, layout };
}

/** A builder's journey to an answer (STU-UX-1, STU-UX-2): an agent with one tool, and optionally a context layer, published and chatted to. */
export async function agentToAnswer(page: Page, options: { solution?: string; newSolution?: string; design: string; app: string; layer?: string }): Promise<void> {
  if (options.newSolution) {
    await page.getByRole('button', { name: 'New solution' }).click();
    const newSolution = page.getByRole('dialog', { name: 'New solution' });
    await newSolution.getByRole('textbox', { name: /^Name/ }).fill(options.newSolution);
    await newSolution.getByRole('button', { name: 'Create solution' }).click();
    await expect(page.getByRole('heading', { level: 1, name: options.newSolution })).toBeVisible();
  } else if (options.solution) {
    await page.getByRole('link', { name: options.solution }).first().click();
    await expect(page.getByRole('heading', { level: 1, name: options.solution })).toBeVisible();
  }
  await page.getByRole('button', { name: 'New design' }).click();
  const newDesign = page.getByRole('dialog', { name: 'New design' });
  await newDesign.getByRole('radio', { name: /^Agent —/ }).check();
  await newDesign.getByRole('textbox', { name: /^Name/ }).fill(options.design);
  await newDesign.getByRole('button', { name: 'Create design' }).click();

  await page.getByRole('button', { name: 'Start with a blank canvas' }).click();
  await page.getByRole('tab', { name: 'Outline' }).click();
  await page.getByRole('button', { name: 'Open the settings of Agent' }).click();
  const agent = page.getByRole('complementary', { name: 'Settings of Agent' });
  await agent.getByRole('textbox', { name: /^Instructions/ }).fill('Help customers with their claims. Look up the order first.');
  await agent.getByRole('textbox', { name: /^Model/ }).fill('openai/gpt-5-mini');
  const palette = page.getByRole('navigation', { name: 'Steps' });
  await palette.getByRole('button', { name: 'Add Tool' }).click();
  await page.getByRole('button', { name: 'Open the settings of Tool' }).click();
  await page.getByRole('complementary', { name: 'Settings of Tool' }).getByRole('textbox', { name: /^Tool/ }).fill('lookup-order');
  if (options.layer) {
    await palette.getByRole('button', { name: 'Add Knowledge' }).click();
    await page.getByRole('button', { name: 'Open the settings of Knowledge' }).click();
    await page.getByRole('complementary', { name: 'Settings of Knowledge' }).getByRole('combobox', { name: /^Context layer/ }).selectOption({ label: options.layer });
  }
  await expect(page.getByText('Saved', { exact: true })).toBeVisible({ timeout: 15_000 });

  await page.getByRole('toolbar', { name: 'Canvas tools' }).getByRole('button', { name: 'Publish' }).click();
  const publish = page.getByRole('dialog', { name: 'Publish this design' });
  await expect(publish.getByText('The checklist has no errors.')).toBeVisible();
  await publish.getByRole('button', { name: 'Publish' }).click();
  await expect(page.getByRole('dialog', { name: 'Published' })).toContainText(/Version \d+ is published\./);
  await page.getByRole('dialog', { name: 'Published' }).getByRole('button', { name: 'Done' }).click();

  // Within the app, not by address: the mock server's data lives in the page, and a reload would start it afresh.
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Apps' }).click();
  await page.getByRole('button', { name: 'New app' }).first().click();
  const newApp = page.getByRole('dialog', { name: 'New app' });
  await newApp.getByRole('textbox', { name: /^Name/ }).fill(options.app);
  await newApp.getByRole('combobox', { name: /^Design/ }).selectOption({ label: options.design });
  await newApp.getByRole('button', { name: 'Create app' }).click();
  await expect(page.getByRole('heading', { level: 1, name: options.app })).toBeVisible();

  await page.getByRole('button', { name: 'Chat' }).click();
  await page.getByRole('textbox', { name: 'Message' }).fill('Where is my refund?');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: 'Messages' })).toContainText('Your refund was issued on 12 December.');
}
