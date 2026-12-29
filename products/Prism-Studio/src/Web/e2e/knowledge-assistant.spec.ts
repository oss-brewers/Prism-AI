// KnowledgeAssistantJourney (STU-UX-2; T13.13): the first journey with a context layer: the agent retrieves from the solution's layer through
// a Knowledge attachment, is published, and answers in a chat app, timed.
import { expect, test } from '@playwright/test';
import { agentToAnswer, ws } from './helpers';

const budgetMs = 120_000;

test('a builder publishes an agent with a context layer and gets an answer', async ({ page }, info) => {
  test.setTimeout(budgetMs + 30_000);
  const started = Date.now();
  await page.goto(`${ws}/solutions`);
  await agentToAnswer(page, { solution: 'Staff handbook', design: 'Handbook assistant', app: 'Handbook chat', layer: 'Policies' });
  const took = Date.now() - started;
  info.annotations.push({ type: 'duration', description: `${took} ms` });
  expect(took).toBeLessThan(budgetMs);
});
