import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import type { RunEvent, RunTrace } from '@/api/agentRuns';
import { defined } from '@/test/canvas';
import { renderWithProviders } from '@/test/render';

import { summarise, traceOf, TracePanel } from './TracePanel';

function event(type: string, nodeId: string | null, data: Record<string, unknown> = {}): RunEvent {
  return { run: 'run_1', type, nodeId, data };
}

const events: RunEvent[] = [
  event('run.started', null),
  event('node.started', 'begin'),
  event('node.completed', 'begin', { durationMs: 2, port: 'default' }),
  event('node.started', 'answer'),
  event('tool.started', 'answer', { callId: 'c1', name: 'web_search', arguments: { q: 'opening hours' } }),
  event('tool.completed', 'answer', { callId: 'c1', result: { hits: 3 } }),
  event('node.completed', 'answer', { durationMs: 340, usage: { inputTokens: 100, outputTokens: 20 } }),
  event('node.started', 'order'),
  event('node.failed', 'order', { code: 'http.failed', message: 'The order API answered 500.', durationMs: 50 }),
  event('node.started', 'ask'),
  event('input.requested', 'ask', { requestId: 'r1' }),
];

/** TracePanelTests (WP-6.16): the trace of a run. */
describe('TracePanel', () => {
  it('builds the tree of nodes from the events, in the order they began', () => {
    renderWithProviders(<TracePanel events={events} />);
    const tree = screen.getByRole('list', { name: 'Trace' });
    const nodes = within(tree)
      .getAllByRole('listitem')
      .filter((item) => item.parentElement === tree);

    expect(nodes.map((node) => node.getAttribute('aria-label'))).toEqual([
      'begin, Done',
      'answer, Done',
      'order, Failed',
      'ask, Waiting',
    ]);
    expect(within(defined(nodes[1])).getByText('340 ms')).toBeInTheDocument();
    expect(within(defined(nodes[1])).getByText('120 tokens')).toBeInTheDocument();
    expect(within(defined(nodes[0])).getByText('Went on by default')).toBeInTheDocument();
  });

  it('marks a failed node and shows its error', () => {
    renderWithProviders(<TracePanel events={events} />);
    const failed = screen.getByRole('listitem', { name: 'order, Failed' });

    expect(within(failed).getByRole('alert')).toHaveTextContent('http.failed: The order API answered 500.');
  });

  it('summarises a tool call with its arguments and its result', () => {
    renderWithProviders(<TracePanel events={events} />);
    const calls = screen.getByRole('list', { name: 'Tool calls' });

    expect(calls).toHaveTextContent('web_search({"q":"opening hours"}) → {"hits":3}');
  });

  it('takes the inputs, outputs and states of a past run from its trace', () => {
    const trace = {
      run: 'run_1',
      status: 'failed',
      nodes: [
        {
          nodeId: 'kb',
          step: 1,
          status: 'completed',
          startedAt: '2026-12-02T10:00:00Z',
          finishedAt: null,
          durationMs: 15,
          port: null,
          inputs: '{"query":"hours"}',
          outputs: '{"chunks":3}',
          usage: null,
          error: null,
        },
        {
          nodeId: 'order',
          step: 2,
          status: 'failed',
          startedAt: '2026-12-02T10:00:01Z',
          finishedAt: null,
          durationMs: null,
          port: null,
          inputs: null,
          outputs: null,
          usage: null,
          error: { code: 'http.failed' },
        },
      ],
    } as unknown as RunTrace;
    const traced = traceOf([], trace);

    expect(traced).toEqual([
      {
        nodeId: 'kb',
        status: 'completed',
        tools: [],
        inputs: '{"query":"hours"}',
        outputs: '{"chunks":3}',
        durationMs: 15,
      },
      { nodeId: 'order', status: 'failed', tools: [], error: '{"code":"http.failed"}' },
    ]);
    renderWithProviders(<TracePanel events={[]} trace={trace} />);
    expect(screen.getByText('Inputs: {"query":"hours"}')).toBeInTheDocument();
    expect(screen.getByText('Outputs: {"chunks":3}')).toBeInTheDocument();
  });

  it('says there is nothing to show before a run, and cuts a long value', () => {
    renderWithProviders(<TracePanel events={[]} />);

    expect(screen.getByText('Run the agent to see its trace.')).toBeInTheDocument();
    expect(summarise('x'.repeat(200))).toHaveLength(161);
    expect(summarise(undefined)).toBe('null');
  });
});
