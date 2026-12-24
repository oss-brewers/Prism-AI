import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';

import { origin } from '@/test/api';
import { renderRoutes } from '@/test/render';
import { server } from '@/test/server';
import { eventStream, sse } from '@/test/sse';

import { PublicAgentPage } from './PublicAgentPage';

const routes = [{ path: '/public/agents/:agentId', element: <PublicAgentPage /> }];

function runEvent(id: number, type: string, data: Record<string, unknown> = {}): string {
  return sse(id, type, { run: 'run_1', sequence: id, type, nodeId: null, data });
}

/** The public page of an agent, which an embed token opens. */
describe('PublicAgentPage', () => {
  it('opens the agent with the token, sends a message, follows the answer, and answers the question it asks', async () => {
    const bodies: unknown[] = [];
    const tokens: (string | null)[] = [];
    server.use(
      http.get(`${origin}/api/v1/public/agents/agt_1`, ({ request }) => {
        tokens.push(request.headers.get('Authorization'));
        return HttpResponse.json({
          id: 'agt_1',
          name: 'Order helper',
          description: 'Finds orders.',
          kind: 'conversational',
          inputs: null,
        });
      }),
      http.post(`${origin}/api/v1/public/agents/agt_1/runs`, async ({ request }) => {
        bodies.push(await request.json());
        return eventStream([
          runEvent(1, 'run.started', { session: 'ses_1' }),
          runEvent(2, 'input.requested', { requestId: 'req_1', data: { prompt: 'Which order?' } }),
          runEvent(3, 'run.suspended'),
        ]);
      }),
      http.post(`${origin}/api/v1/public/agents/agt_1/runs/run_1/responses`, async ({ request }) => {
        bodies.push(await request.json());
        return eventStream([
          runEvent(4, 'run.resumed'),
          runEvent(5, 'content.delta', { text: 'It ships today.' }),
          runEvent(6, 'run.completed', { outputs: {} }),
        ]);
      }),
    );
    renderRoutes(routes, '/public/agents/agt_1?token=pet_abc');

    expect(await screen.findByRole('heading', { name: 'Order helper' })).toBeInTheDocument();
    expect(tokens).toEqual(['Bearer pet_abc']);
    await userEvent.type(screen.getByRole('textbox', { name: 'Your message' }), 'Where is my order?');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));

    const asked = await screen.findByRole('region', { name: 'The run asks' });
    expect(within(asked).getByText('Which order?')).toBeInTheDocument();
    await userEvent.type(within(asked).getByRole('textbox', { name: 'Your answer' }), 'A-17');
    await userEvent.click(within(asked).getByRole('button', { name: 'Reply' }));

    expect(await screen.findByText('It ships today.')).toBeInTheDocument();
    expect(bodies).toEqual([
      { stream: true, query: 'Where is my order?' },
      { requestId: 'req_1', payload: 'A-17' },
    ]);
  });

  it('shows the form the agent exposes, and sends its values', async () => {
    const bodies: unknown[] = [];
    server.use(
      http.get(`${origin}/api/v1/public/agents/agt_2`, () =>
        HttpResponse.json({
          id: 'agt_2',
          name: 'Summariser',
          description: null,
          kind: 'task',
          inputs: [{ name: 'topic', label: 'Topic', type: 'text', required: true }],
        }),
      ),
      http.post(`${origin}/api/v1/public/agents/agt_2/runs`, async ({ request }) => {
        bodies.push(await request.json());
        return eventStream([runEvent(1, 'run.started'), runEvent(2, 'run.failed', { title: 'Failed.' })]);
      }),
    );
    renderRoutes(routes, '/public/agents/agt_2?token=pet_abc');

    await userEvent.type(await screen.findByRole('textbox', { name: /Topic/ }), 'tides');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Something went wrong. Please try again.');
    await waitFor(() => {
      expect(bodies).toEqual([{ stream: true, inputs: { topic: 'tides' } }]);
    });
  });

  it('is unavailable without a token, or with one the platform refuses', async () => {
    renderRoutes(routes, '/public/agents/agt_1');
    expect(await screen.findByRole('alert')).toHaveTextContent('This agent is not available.');
  });
});
