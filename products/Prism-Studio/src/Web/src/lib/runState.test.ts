// The run reducer (L10, section 14): tables of event sequences and the states they give, a reconnection in mid-answer, and a run that parks.
import { describe, expect, it } from 'vitest';
import type { ServerEvent } from '@/api/sse';
import { applyRunEvent, idleRun, replay, timelineBound, totalCost, type RunEvent, type RunState } from './runState';

const ev = (event: string, data: RunEvent = {}, id?: string): ServerEvent<RunEvent> => (id ? { id, event, data } : { event, data });
const started = ev('run.started', { runId: 'run_1', design: 'intake', version: 3, mode: 'test' }, '1.0');

interface Row { name: string; events: ServerEvent<RunEvent>[]; expect: (s: RunState) => void }

const rows: Row[] = [
  {
    name: 'a streamed answer that completes',
    events: [started, ev('content.delta', { text: 'Your ', messageId: 'm1' }), ev('content.delta', { text: 'refund', messageId: 'm1' }),
      ev('message.completed', { messageId: 'm1', text: 'Your refund.' }, '1.1'), ev('run.completed', { runId: 'run_1', status: 'completed', durationMs: 900 }, '1.2')],
    expect: (s) => {
      expect(s.status).toBe('succeeded');
      expect(s.runId).toBe('run_1');
      expect(s.content).toBe('Your refund.');
      expect(s.events.map((e) => e.event)).toEqual(['run.started', 'message.completed', 'run.completed']);
    },
  },
  {
    name: 'nodes: started, completed with usage, failed and handled',
    events: [started, ev('node.started', { nodeId: 'a', nodeName: 'Agent', step: 1, input: { q: 'hi' } }),
      ev('node.completed', { nodeId: 'a', port: 'default', durationMs: 120, usage: { inputTokens: 10, outputTokens: 5, cost: 0.002 }, output: 'ok' }),
      ev('node.started', { nodeId: 'h', step: 2 }), ev('node.failed', { nodeId: 'h', code: 'http.timeout', message: 'Timed out', handled: true, durationMs: 30000 })],
    expect: (s) => {
      expect(s.status).toBe('running');
      expect(s.nodes.a).toMatchObject({ status: 'succeeded', name: 'Agent', order: 1, port: 'default', durationMs: 120, input: { q: 'hi' }, output: 'ok' });
      expect(s.nodes.a!.usage).toEqual({ inputTokens: 10, outputTokens: 5, cost: 0.002 });
      expect(s.nodes.h).toMatchObject({ status: 'failed', order: 2, port: 'error', error: { code: 'http.timeout', handled: true } });
      expect(totalCost(s)).toBe(0.002);
    },
  },
  {
    name: 'a node run twice in a loop adds its time and usage',
    events: [started, ev('node.started', { nodeId: 'l' }), ev('node.completed', { nodeId: 'l', port: 'default', durationMs: 10, usage: { inputTokens: 1, outputTokens: 1, cost: 0.1 } }),
      ev('node.started', { nodeId: 'l' }), ev('node.completed', { nodeId: 'l', port: 'default', durationMs: 15, usage: { inputTokens: 2, outputTokens: 3, cost: 0.2 } })],
    expect: (s) => {
      expect(s.nodes.l).toMatchObject({ activations: 2, durationMs: 25, usage: { inputTokens: 3, outputTokens: 4 } });
      expect(s.nodes.l!.usage!.cost).toBeCloseTo(0.3);
    },
  },
  {
    name: 'a tool call',
    events: [started, ev('tool.started', { toolCallId: 't1', name: 'lookup-order', nodeId: 'agent', arguments: { id: 42 } }),
      ev('tool.completed', { toolCallId: 't1', status: 'ok', durationMs: 80, result: { found: true } })],
    expect: (s) => expect(s.tools).toEqual([{ toolCallId: 't1', name: 'lookup-order', nodeId: 'agent', arguments: { id: 42 }, status: 'ok', durationMs: 80, result: { found: true } }]),
  },
  {
    name: 'a denied tool call',
    events: [started, ev('tool.started', { toolCallId: 't1', name: 'refund' }), ev('tool.completed', { toolCallId: 't1', status: 'denied', durationMs: 1 })],
    expect: (s) => expect(s.tools[0]!.status).toBe('denied'),
  },
  {
    name: 'a run that parks on an approval, then resumes and ends',
    events: [started, ev('approval.requested', { requestId: 'r1', inboxId: 'i1', title: 'Refund £40', assignees: ['dana'], canDecide: true }),
      ev('run.suspended', { reason: 'approval', waitingFor: ['r1'] })],
    expect: (s) => {
      expect(s.status).toBe('waiting');
      expect(s.suspended).toEqual({ reason: 'approval', waitingFor: ['r1'] });
      expect(s.pending).toEqual([{ kind: 'approval', requestId: 'r1', inboxId: 'i1', title: 'Refund £40', assignees: ['dana'], canDecide: true }]);
      const after = replay([ev('approval.decided', { requestId: 'r1', decision: 'approved', decidedBy: 'dana' }), ev('run.resumed', { runId: 'run_1' }),
        ev('run.completed', { runId: 'run_1', status: 'completed', durationMs: 1 })], s);
      expect(after.pending).toEqual([]);
      expect(after.suspended).toBeUndefined();
      expect(after.status).toBe('succeeded');
    },
  },
  {
    name: 'an input request and its answer',
    events: [started, ev('input.requested', { requestId: 'q1', inboxId: 'i2', prompt: 'Which order?', schema: { type: 'object' } }), ev('input.received', { requestId: 'q1' })],
    expect: (s) => expect(s.pending).toEqual([]),
  },
  {
    name: 'a failure',
    events: [started, ev('run.failed', { runId: 'run_1', code: 'model.unavailable', message: 'No model answered', retryable: true, nodeId: 'a' })],
    expect: (s) => {
      expect(s.status).toBe('failed');
      expect(s.error).toEqual({ code: 'model.unavailable', message: 'No model answered', retryable: true, nodeId: 'a' });
    },
  },
  { name: 'an expiry', events: [started, ev('run.failed', { code: 'studio.run.expired', message: 'Expired', retryable: false })], expect: (s) => expect(s.status).toBe('expired') },
  { name: 'a cancellation', events: [started, ev('run.cancelled', { runId: 'run_1' })], expect: (s) => expect(s.status).toBe('cancelled') },
  {
    name: 'usage, citations, warnings and dropped events',
    events: [started, ev('usage', { inputTokens: 100, outputTokens: 40, cost: 0.01, currency: 'GBP', byModel: [] }),
      ev('citations', { citations: [{ start: 0, end: 4, sources: [0] }], sources: [{ id: 's1', documentName: 'Policy.pdf', pages: [2] }] }),
      ev('warning', { code: 'citation.unattributed', message: 'One citation was not attributed' }), ev('events.dropped', { count: 3 })],
    expect: (s) => {
      expect(s.usage).toEqual({ inputTokens: 100, outputTokens: 40, cost: 0.01, currency: 'GBP' });
      expect(totalCost(s)).toBe(0.01);
      expect(s.citations!.sources[0]!.documentName).toBe('Policy.pdf');
      expect(s.warnings).toHaveLength(1);
      expect(s.dropped).toBe(3);
    },
  },
];

describe('applyRunEvent', () => {
  it.each(rows)('$name', ({ events, expect: check }) => check(replay(events)));

  it('rebuilds the answer after a reconnection in mid-answer', () => {
    // The deltas between the drop and the reconnection are lost; the snapshot carries the text so far, and later deltas append to it.
    const s = replay([started, ev('content.delta', { text: 'Your ref', messageId: 'm1' }), ev('reconnect'),
      ev('message.snapshot', { messageId: 'm1', text: 'Your refund was ' }, '1.4'), ev('content.delta', { text: 'issued.', messageId: 'm1' })]);
    expect(s.content).toBe('Your refund was issued.');
    expect(s.status).toBe('running');
  });

  it('starts a new answer for a new message', () => {
    const s = replay([started, ev('content.delta', { text: 'First.', messageId: 'm1' }), ev('content.delta', { text: 'Second', messageId: 'm2' })]);
    expect(s.content).toBe('Second');
  });

  it('is pure', () => {
    const before = replay([started]);
    const copy = structuredClone(before);
    applyRunEvent(before, ev('node.started', { nodeId: 'x' }));
    expect(before).toEqual(copy);
  });

  it('keeps the last 2,000 events and no deltas', () => {
    let s = replay([started]);
    for (let i = 0; i < timelineBound + 10; i += 1) s = applyRunEvent(s, ev('warning', { code: 'w', message: String(i) }));
    s = applyRunEvent(s, ev('content.delta', { text: 'x', messageId: 'm' }));
    expect(s.events).toHaveLength(timelineBound);
    expect(s.events.at(-1)!.data.message).toBe(String(timelineBound + 9));
  });

  it('replays from idle', () => {
    expect(replay([])).toBe(idleRun);
  });
});
