import { describe, expect, it } from 'vitest';

import { answer, signedIn } from '@/test/api';
import { eventStream, sse } from '@/test/sse';

import { cancelRun, debugNode, readTrace, streamRun, type RunRequest } from './agentRuns';
import { useSessionStore } from './client';

async function collect(agent: string, request: RunRequest): Promise<string[]> {
  const types: string[] = [];
  for await (const event of streamRun(agent, request, new AbortController().signal)) {
    types.push(event.event);
  }

  return types;
}

describe('AgentRunsApiTests', () => {
  it('starts a run as a stream, with the workspace and the anti-forgery token, and reads its events', async () => {
    signedIn();
    useSessionStore.getState().setWorkspace('ws_personal');
    const sent = answer('post', '/api/v1/agents/ag_1/runs', () =>
      eventStream([sse(1, 'run.started', { run: 'run_1' }), sse(2, 'run.completed', { run: 'run_1' })]),
    );

    const types = await collect('ag_1', { kind: 'start', body: { query: 'hello' } });

    expect(types).toEqual(['run.started', 'run.completed']);
    const request = sent[0];
    expect(request?.headers.get('X-Workspace-Id')).toBe('ws_personal');
    expect(request?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    expect(await request?.json()).toEqual({ query: 'hello', stream: true });
  });

  it('answers a question and an approval of a waiting run at their own addresses', async () => {
    signedIn();
    const replies = answer('post', '/api/v1/agents/ag_1/runs/run_1/responses', () =>
      eventStream([sse(5, 'run.resumed', {}), sse(6, 'run.completed', {})]),
    );
    const approvals = answer('post', '/api/v1/agents/ag_1/runs/run_1/approvals', () =>
      eventStream([sse(7, 'run.completed', {})]),
    );

    expect(
      await collect('ag_1', { kind: 'respond', run: 'run_1', requestId: 'req_1', payload: { from: '1 June' } }),
    ).toEqual(['run.resumed', 'run.completed']);
    expect(await collect('ag_1', { kind: 'approve', run: 'run_1', requestId: 'req_2', approved: false })).toEqual([
      'run.completed',
    ]);

    expect(await replies[0]?.json()).toEqual({ requestId: 'req_1', payload: { from: '1 June' } });
    expect(await approvals[0]?.json()).toEqual({ requestId: 'req_2', approved: false, reason: null });
  });

  it('cancels a run, reads its trace, and runs a node alone', async () => {
    signedIn();
    const cancelled = answer('post', '/api/v1/agents/ag_1/runs/run_1\\:cancel', null, 204);
    answer('get', '/api/v1/agents/ag_1/runs/run_1/trace', { run: 'run_1', entries: [] });
    answer('post', '/api/v1/agents/ag_1/nodes/reply\\:debug', { outputs: { text: 'hi' }, events: [] });

    await cancelRun('ag_1', 'run_1');
    const trace = await readTrace('ag_1', 'run_1');
    const debugged = await debugNode('ag_1', 'reply', { sys: { query: 'hi' } });

    expect(cancelled).toHaveLength(1);
    expect(trace).toMatchObject({ run: 'run_1' });
    expect(debugged).toMatchObject({ outputs: { text: 'hi' } });
  });
});
