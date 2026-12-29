// FirstAgentJourney (STU-UX-1; T13.13): from a workspace with a model connection, a builder makes a solution, designs an agent with one tool,
// publishes it, makes a chat app over it and gets an answer, timed.
import { expect, test } from '@playwright/test';
import { agentToAnswer, ws } from './helpers';

export const journeyBudgetMs = 120_000;

test('a builder publishes a chat app over an agent with one tool and gets an answer', async ({ page }, info) => {
  test.setTimeout(journeyBudgetMs + 30_000);
  const started = Date.now();
  await page.goto(`${ws}/solutions`);
  await agentToAnswer(page, { newSolution: 'Claims desk', design: 'Claims agent', app: 'Claims chat' });
  const took = Date.now() - started;
  info.annotations.push({ type: 'duration', description: `${took} ms` });
  expect(took).toBeLessThan(journeyBudgetMs);
});
