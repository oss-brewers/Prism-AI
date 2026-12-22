import { streamEvents, type components, type ServerEvent } from '@prismrag/client';

import { api, streamHeaders, useSessionStore } from './client';
import { useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Run = Schemas['RunDto'];
export type RunTrace = Schemas['RunTraceDto'];
export type TraceEntry = Schemas['TraceEntryDto'];
export type StartRunRequest = Schemas['StartRunRequest'];
export type DebugNodeResponse = Schemas['DebugNodeResponse'];

/** An event of an agent's run, as the stream sends it (product 05, section 4.2). */
export interface RunEvent {
  readonly run?: string;
  readonly sequence?: number | string;
  readonly at?: string;
  readonly type?: string;
  readonly nodeId?: string | null;
  readonly data?: unknown;
}

/** Follows a run: the events of its start, or of the reply that resumed it. */
export type RunStreamer = (
  agent: string,
  request: RunRequest,
  signal: AbortSignal,
) => AsyncIterable<ServerEvent<RunEvent>>;

/** What a run panel sends: a new run, a reply to a request for input, or a decision on an approval. */
export type RunRequest =
  | { readonly kind: 'start'; readonly body: StartRunRequest }
  | { readonly kind: 'respond'; readonly run: string; readonly requestId: string; readonly payload: unknown }
  | {
      readonly kind: 'approve';
      readonly run: string;
      readonly requestId: string;
      readonly approved: boolean;
      readonly reason?: string;
    };

function addressOf(agent: string, request: RunRequest): { path: string; body: unknown } {
  const base = `/api/v1/agents/${encodeURIComponent(agent)}/runs`;
  switch (request.kind) {
    case 'start':
      return { path: base, body: { ...request.body, stream: true } };
    case 'respond':
      return {
        path: `${base}/${encodeURIComponent(request.run)}/responses`,
        body: { requestId: request.requestId, payload: request.payload },
      };
    case 'approve':
      return {
        path: `${base}/${encodeURIComponent(request.run)}/approvals`,
        body: { requestId: request.requestId, approved: request.approved, reason: request.reason ?? null },
      };
  }
}

/**
 * Starts a run of an agent, or resumes one with a reply, and yields its events as they come (FR-AGT-040): the stream
 * of a start ends when the run rests, completed, failed or waiting for a person.
 */
export async function* streamRun(
  agent: string,
  request: RunRequest,
  signal: AbortSignal,
): AsyncGenerator<ServerEvent<RunEvent>> {
  const { path, body } = addressOf(agent, request);
  const post = new Request(`${globalThis.location.origin}${path}`, {
    method: 'POST',
    headers: await streamHeaders(),
    body: JSON.stringify(body),
    credentials: 'include',
  });
  yield* streamEvents<RunEvent>(post, { signal, retries: 0 });
}

/** Stops a run; one that already ended is left as it is. */
export async function cancelRun(agent: string, run: string): Promise<void> {
  await api.POST('/api/v1/agents/{agentId}/runs/{runId}:cancel', { params: { path: { agentId: agent, runId: run } } });
}

/** The trace of a run: each node's activation with its inputs, outputs, timing and failure (FR-AGT-041). */
export async function readTrace(agent: string, run: string): Promise<RunTrace> {
  const { data } = await api.GET('/api/v1/agents/{agentId}/runs/{runId}/trace', {
    params: { path: { agentId: agent, runId: run } },
  });
  if (!data) {
    throw new Error('The run has no trace.');
  }

  return data;
}

/** Runs one node alone with the values it reads (FR-AGT-042). */
export async function debugNode(
  agent: string,
  node: string,
  request: { nodes?: unknown; sys?: unknown; conv?: unknown },
): Promise<DebugNodeResponse> {
  const { data } = await api.POST('/api/v1/agents/{agentId}/nodes/{nodeId}:debug', {
    params: { path: { agentId: agent, nodeId: node } },
    body: request,
  });
  if (!data) {
    throw new Error('The node did not run.');
  }

  return data;
}

/** The runs of an agent, newest first, of a status when one is given. */
export function useRuns(agent: string, status: string | undefined) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<Run[]>(['agents', workspace ?? 'personal', agent, 'runs', status ?? 'all'], async () => {
    const { data } = await api.GET('/api/v1/agents/{agentId}/runs', {
      params: { path: { agentId: agent }, query: { limit: 100, ...(status ? { status } : {}) } },
    });
    return data?.items ?? [];
  });
}

/** The trace of a run, read when one is chosen. */
export function useTrace(agent: string, run: string | undefined) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<RunTrace>(
    ['agents', workspace ?? 'personal', agent, 'runs', run ?? '', 'trace'],
    () => readTrace(agent, run ?? ''),
    run !== undefined,
  );
}
