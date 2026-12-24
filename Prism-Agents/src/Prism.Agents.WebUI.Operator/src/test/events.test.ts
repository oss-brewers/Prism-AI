import { describe, expect, it, vi } from 'vitest';
import { createAgentsApi } from '../api/agents';
import { createClient } from '../api/client';
import { followRunEvents, parseFrames, type StreamedEvent, type StreamState } from '../api/events';
import { fakeAgents, json, problem, runRecord, stream } from './fakeAgents';

const event = (type: string, extra: Record<string, unknown> = {}) => ({ type, run: 'run_1', agent: 'support', at: '2026-12-24T10:00:00Z', ...extra });

function follow(fetchImpl: typeof fetch, lastEventId: string | null = null) {
  const api = createAgentsApi(createClient({ getCredential: () => ({ kind: 'token', token: 't' }), fetchImpl }), '/agents-api');
  const events: StreamedEvent[] = [];
  const states: StreamState[] = [];
  const handle = followRunEvents(api, 'run_1', { lastEventId, onEvent: (e) => events.push(e), onState: (s) => states.push(s) });
  return { events, states, handle };
}

describe('the event stream', () => {
  it('parses frames, leaves out comments and keeps an unfinished frame for the next read', () => {
    const { frames, rest } = parseFrames('id: 1\nevent: step.started\ndata: {"a":1}\n\n: keep-alive\n\nevent: content.delta\ndata: {"text":"Hi"}\n\nid: 2\nevent: st');
    expect(frames).toEqual([
      { id: '1', event: 'step.started', data: '{"a":1}' },
      { id: null, event: 'content.delta', data: '{"text":"Hi"}' },
    ]);
    expect(rest).toBe('id: 2\nevent: st');
  });

  it('resumes after the last sequence with Last-Event-ID when the connection drops, and stops at the end of the run', async () => {
    const host = fakeAgents({
      'GET /agents-api/runs/run_1/events': (_, i) =>
        i === 0
          ? stream([
              { id: 1, event: 'run.started', data: event('run.started') },
              { event: 'content.delta', data: event('content.delta', { text: 'Hel' }) },
              { id: 2, event: 'step.started', data: event('step.started') },
            ])
          : stream([{ id: 3, event: 'run.completed', data: event('run.completed', { reason: 'completed' }) }]),
      'GET /agents-api/runs/run_1': () => json(runRecord({ id: 'run_1', status: 'running' })),
    });
    const { events, states } = follow(host.fetchImpl);
    await vi.waitFor(() => expect(states.at(-1)?.phase).toBe('ended'));

    const streams = host.called('GET', '/agents-api/runs/run_1/events');
    expect(streams).toHaveLength(2);
    expect(streams[0]!.headers.get('Last-Event-ID')).toBeNull();
    expect(streams[1]!.headers.get('Last-Event-ID')).toBe('2');
    expect(streams[1]!.headers.get('Accept')).toBe('text/event-stream');
    expect(events.map((e) => `${e.id ?? '-'} ${e.type}`)).toEqual(['1 run.started', '- content.delta', '2 step.started', '3 run.completed']);
    expect(states.map((s) => s.phase)).toEqual(['connecting', 'open', 'reconnecting', 'open', 'ended']);
  });

  it('resumes from a sequence it is given, and ends when the run had already ended', async () => {
    const host = fakeAgents({
      'GET /agents-api/runs/run_1/events': () => stream([]),
      'GET /agents-api/runs/run_1': () => json(runRecord({ id: 'run_1', status: 'completed' })),
    });
    const { states } = follow(host.fetchImpl, '7');
    await vi.waitFor(() => expect(states.at(-1)?.phase).toBe('ended'));
    expect(host.called('GET', '/agents-api/runs/run_1/events')[0]!.headers.get('Last-Event-ID')).toBe('7');
  });

  it('stops on a refusal, and on the error frame of a stream that failed', async () => {
    const refused = follow(fakeAgents({ 'GET /agents-api/runs/run_1/events': () => problem(404, 'run.not_found', 'There is no run.') }).fetchImpl);
    await vi.waitFor(() => expect(refused.states.at(-1)?.phase).toBe('failed'));
    expect(refused.states.at(-1)?.error?.code).toBe('run.not_found');

    const failing = follow(fakeAgents({ 'GET /agents-api/runs/run_1/events': () => stream([{ event: 'error', data: { code: 'agent.unexpected', retryable: false, detail: 'Broken.' } }]) }).fetchImpl);
    await vi.waitFor(() => expect(failing.states.at(-1)?.phase).toBe('failed'));
    expect(failing.states.at(-1)?.error).toMatchObject({ code: 'agent.unexpected', message: 'Broken.' });
  });

  it('retries a stream limit and stops when asked', async () => {
    const host = fakeAgents({ 'GET /agents-api/runs/run_1/events': () => problem(429, 'request.stream_limit', 'Too many.', true) });
    const { states, handle } = follow(host.fetchImpl);
    await vi.waitFor(() => expect(host.called('GET', '/agents-api/runs/run_1/events').length).toBeGreaterThanOrEqual(2));
    handle.stop();
    expect(states.at(-1)?.phase).toBe('stopped');
  });
});
