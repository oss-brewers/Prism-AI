import type { ServerEvent } from '@prismrag/client';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import type { RunEvent, RunRequest } from '@/api/agentRuns';
import { agentCatalogue, supportAgent } from '@/canvas/canvasFixtures';
import { documentToCanvas } from '@/canvas/canvasSerializer';
import { createCanvasStore } from '@/canvas/canvasStore';
import type { CanvasDocument } from '@/canvas/document';
import { renderCanvas } from '@/test/canvas';

import { RunPanel } from './RunPanel';

function event(type: string, data: Record<string, unknown> = {}, nodeId: string | null = null): ServerEvent<RunEvent> {
  return { id: undefined, event: type, data: { run: 'run_1', type, nodeId, data } };
}

/** A stream that plays the events given for each request, in turn, and records the requests. */
function scripted(...plays: ServerEvent<RunEvent>[][]) {
  const requests: RunRequest[] = [];
  const streamer = async function* (_agent: string, request: RunRequest, signal: AbortSignal) {
    requests.push(request);
    for (const item of plays[requests.length - 1] ?? []) {
      if (signal.aborted) {
        return;
      }

      await Promise.resolve();
      yield item;
    }
  };
  return { streamer, requests };
}

const taskAgent: CanvasDocument = {
  schemaVersion: '1.0',
  kind: 'agent',
  nodes: [
    {
      id: 'begin',
      type: 'begin',
      config: {
        mode: 'task',
        inputs: [
          { name: 'order', label: 'Order number', type: 'text', required: true },
          { name: 'plan', label: 'Plan', type: 'dropdown', options: ['basic', 'pro'] },
          { name: 'count', type: 'number' },
          { name: 'urgent', type: 'boolean' },
          { name: 'file', type: 'file' },
        ],
      },
    },
  ],
  edges: [],
};

function show(
  document: CanvasDocument = supportAgent,
  stream = scripted(),
  canceller = vi.fn(async () => Promise.resolve()),
) {
  const store = createCanvasStore(documentToCanvas(document, agentCatalogue), agentCatalogue);
  renderCanvas(<RunPanel agentId="agt_1" streamer={stream.streamer} canceller={canceller} />, store);
  return { store, stream, canceller };
}

/** RunPanelTests (WP-6.16, a fake event source): a test run of an agent's draft. */
describe('RunPanel', () => {
  it("shows Begin's form for a task, and starts a test run with its values", async () => {
    const { stream } = show(taskAgent, scripted([event('run.started'), event('run.completed', { outputs: {} })]));

    expect(screen.getByRole('textbox', { name: /Order number/ })).toBeInTheDocument();
    expect(screen.getByRole('spinbutton', { name: 'count' })).toBeInTheDocument();
    expect(screen.queryByText('file')).toBeNull();
    await userEvent.type(screen.getByRole('textbox', { name: /Order number/ }), 'A-17');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    await waitFor(() => {
      expect(stream.requests).toHaveLength(1);
    });
    expect(stream.requests[0]).toEqual({
      kind: 'start',
      body: { inputs: expect.objectContaining({ order: 'A-17' }) as unknown, mode: 'test', stream: true },
    });
    expect(await screen.findByText('Succeeded')).toBeInTheDocument();
  });

  it("streams the answer, and gives the nodes' states to the canvas", async () => {
    const { store } = show(
      supportAgent,
      scripted([
        event('run.started', { session: 'ses_1' }),
        event('node.started', { nodeId: 'answer' }, 'answer'),
        event('content.delta', { text: 'We open ' }, 'answer'),
        event('content.delta', { text: 'at nine.' }, 'answer'),
        event(
          'node.completed',
          { durationMs: 120, usage: { inputTokens: 10, outputTokens: 5 }, port: 'default' },
          'answer',
        ),
        event('node.failed', { code: 'http.failed', message: 'No answer.', durationMs: 7 }, 'sorry'),
        event('run.completed', { outputs: {} }),
      ]),
    );

    expect(screen.getByText('Hi!')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'When do you open?');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    expect(await screen.findByText('We open at nine.')).toBeInTheDocument();
    await waitFor(() => {
      expect(store.getState().runStates.answer).toEqual({
        status: 'done',
        durationMs: 120,
        inputTokens: 10,
        outputTokens: 5,
        port: 'default',
      });
    });
    expect(store.getState().runStates.sorry).toMatchObject({ status: 'failed', error: 'No answer.' });
  });

  it('shows a request for input as text, and sends the reply, which resumes the run', async () => {
    const { stream } = show(
      supportAgent,
      scripted(
        [
          event('run.started'),
          event('input.requested', { requestId: 'req_1', data: { prompt: 'Your order number?' } }, 'ask'),
          event('run.suspended'),
        ],
        [event('run.resumed'), event('content.delta', { text: 'Found it.' }), event('run.completed', { outputs: {} })],
      ),
    );
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'Where is my order?');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    const asked = await screen.findByRole('region', { name: 'The run asks' });
    expect(within(asked).getByText('Your order number?')).toBeInTheDocument();
    expect(screen.getByText('Waiting')).toBeInTheDocument();
    await userEvent.type(within(asked).getByRole('textbox', { name: 'Your answer' }), 'A-17');
    await userEvent.click(within(asked).getByRole('button', { name: 'Reply' }));

    expect(await screen.findByText('Found it.')).toBeInTheDocument();
    expect(stream.requests[1]).toEqual({ kind: 'respond', run: 'run_1', requestId: 'req_1', payload: 'A-17' });
  });

  it('shows a request for a form, and sends its values', async () => {
    const { stream } = show(
      supportAgent,
      scripted([
        event('run.started'),
        event('input.requested', {
          requestId: 'req_2',
          data: {
            prompt: 'Details',
            schema: { type: 'object', properties: { email: { type: 'string', title: 'Email' } } },
          },
        }),
      ]),
    );
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'Hi');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    const asked = await screen.findByRole('region', { name: 'The run asks' });
    await userEvent.type(within(asked).getByRole('textbox', { name: 'Email' }), 'a@example.com');
    await userEvent.click(within(asked).getByRole('button', { name: 'Reply' }));
    await waitFor(() => {
      expect(stream.requests[1]).toEqual({
        kind: 'respond',
        run: 'run_1',
        requestId: 'req_2',
        payload: { email: 'a@example.com' },
      });
    });
  });

  it.each([
    ['Approve', true],
    ['Reject', false],
  ])('shows the tools a run would call, and sends the decision: %s', async (decision, approved) => {
    const { stream } = show(
      supportAgent,
      scripted([
        event('run.started'),
        event('tool.started', { callId: 'c1', name: 'web_search', arguments: { q: 'x' } }, 'answer'),
        event('tool.completed', { callId: 'c1', result: 'ok' }, 'answer'),
        event(
          'approval.requested',
          { requestId: 'apr_1', data: { tools: [{ name: 'send_email', arguments: { to: 'a@example.com' } }] } },
          'answer',
        ),
      ]),
    );
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'Mail them');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    const approval = await screen.findByRole('region', { name: 'Approval' });
    expect(within(approval).getByText('send_email')).toBeInTheDocument();
    expect(within(approval).getByText(/a@example.com/)).toBeInTheDocument();
    await userEvent.type(within(approval).getByRole('textbox', { name: 'Reason (optional)' }), 'Checked');
    await userEvent.click(within(approval).getByRole('button', { name: decision }));
    await waitFor(() => {
      expect(stream.requests[1]).toEqual({
        kind: 'approve',
        run: 'run_1',
        requestId: 'apr_1',
        approved,
        reason: 'Checked',
      });
    });
  });

  it('stops a run, and says so', async () => {
    let release: () => void = () => undefined;
    const requests: RunRequest[] = [];
    const streamer = async function* (_agent: string, request: RunRequest, signal: AbortSignal) {
      requests.push(request);
      yield event('run.started');
      await new Promise<void>((resolve) => {
        release = resolve;
        signal.addEventListener('abort', () => {
          resolve();
        });
      });
    };
    const canceller = vi.fn(async () => Promise.resolve());
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    renderCanvas(<RunPanel agentId="agt_1" streamer={streamer} canceller={canceller} />, store);
    fireEvent.change(screen.getByRole('textbox', { name: 'Message' }), { target: { value: 'Long task' } });
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    await userEvent.click(await screen.findByRole('button', { name: 'Stop' }));
    expect(canceller).toHaveBeenCalledWith('agt_1', 'run_1');
    expect(await screen.findByText('Stopped')).toBeInTheDocument();
    act(() => {
      release();
    });
  });

  it('says why a run could not start', async () => {
    const streamer = async function* (): AsyncGenerator<ServerEvent<RunEvent>> {
      await Promise.resolve();
      yield* [];
      throw new Error('The agent has errors.');
    };
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    renderCanvas(<RunPanel agentId="agt_1" streamer={streamer} />, store);
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'Hi');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('The agent has errors.');
  });
});
