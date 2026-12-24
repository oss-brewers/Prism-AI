import type { ServerEvent } from '@prismrag/client';

import type { RunEvent } from '@/api/agentRuns';
import type { NodeRunState } from '@/canvas/document';

/** A tool an Agent node called, with its arguments and, once it answered, its result. */
export interface ToolCall {
  readonly callId: string;
  readonly nodeId: string | null;
  readonly name: string;
  readonly arguments: unknown;
  readonly result?: unknown;
  readonly done: boolean;
}

/** What a run waits for: a person's input, as text or a form, or a decision on the tools a node would call. */
export interface PendingRequest {
  readonly kind: 'input' | 'approval';
  readonly requestId: string;
  readonly nodeId: string | null;
  readonly prompt?: string | undefined;
  readonly schema?: Record<string, unknown>;
  readonly tools?: readonly { readonly name: string; readonly arguments: unknown }[];
}

/** Where a run stands, as its events say. */
export type RunStatus = 'idle' | 'running' | 'waiting' | 'succeeded' | 'failed' | 'cancelled' | 'expired';

/** A run as the run panel, the overlay and the trace see it: everything its events told. */
export interface RunState {
  readonly run?: string | undefined;
  readonly session?: string | undefined;
  readonly status: RunStatus;
  /** The text the run answered, as it streams. */
  readonly content: string;
  readonly nodes: Readonly<Record<string, NodeRunState>>;
  readonly tools: readonly ToolCall[];
  readonly pending?: PendingRequest | undefined;
  readonly error?: string | undefined;
  readonly events: readonly RunEvent[];
}

export const idleRun: RunState = { status: 'idle', content: '', nodes: {}, tools: [], events: [] };

type Json = Record<string, unknown>;

function objectOf(value: unknown): Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Json) : {};
}

function text(value: unknown): string | undefined {
  return typeof value === 'string' ? value : undefined;
}

function number(value: unknown): number | undefined {
  if (typeof value === 'number') {
    return value;
  }

  return typeof value === 'string' && value.trim() !== '' && !Number.isNaN(Number(value)) ? Number(value) : undefined;
}

function withNode(
  state: RunState,
  nodeId: string | null | undefined,
  change: (current: NodeRunState) => NodeRunState,
): RunState {
  if (!nodeId) {
    return state;
  }

  const current = state.nodes[nodeId] ?? { status: 'running' };
  return { ...state, nodes: { ...state.nodes, [nodeId]: change(current) } };
}

/** What a failure says: its detail, or its title, or its code. */
function problemOf(value: unknown): string {
  const problem = objectOf(value);
  return (
    text(problem.detail) ?? text(problem.title) ?? text(problem.message) ?? text(problem.code) ?? 'The run failed.'
  );
}

/**
 * Applies one event of a run to what is known of it (product 05, section 4.2): node starts, ends and failures with
 * their duration and tokens; the answer's text as it streams; tool calls and their results; a request for input or
 * approval, which the run waits on; and how the run ended.
 */
export function applyRunEvent(state: RunState, event: ServerEvent<RunEvent>): RunState {
  const body = event.data;
  const type = body.type ?? event.event;
  const data = objectOf(body.data);
  const nodeId = body.nodeId ?? text(data.nodeId) ?? null;
  const next: RunState = { ...state, events: [...state.events, body], ...(body.run ? { run: body.run } : {}) };
  switch (type) {
    case 'run.started':
      return { ...next, status: 'running', ...(text(data.session) ? { session: text(data.session) } : {}) };
    case 'run.resumed':
      return { ...next, status: 'running' };
    case 'node.started':
      return withNode(next, nodeId, () => ({ status: 'running' }));
    case 'node.completed': {
      const usage = objectOf(data.usage);
      return withNode(next, nodeId, () => ({
        status: 'done',
        ...(number(data.durationMs) === undefined ? {} : { durationMs: number(data.durationMs) }),
        ...(number(usage.inputTokens) === undefined ? {} : { inputTokens: number(usage.inputTokens) }),
        ...(number(usage.outputTokens) === undefined ? {} : { outputTokens: number(usage.outputTokens) }),
        ...(text(data.port) ? { port: text(data.port) } : {}),
      }));
    }
    case 'node.failed':
      return withNode(next, nodeId, () => ({
        status: 'failed',
        error: text(data.message) ?? text(data.code) ?? 'Failed.',
        ...(number(data.durationMs) === undefined ? {} : { durationMs: number(data.durationMs) }),
      }));
    case 'content.delta':
      return { ...next, content: next.content + (text(data.text) ?? '') };
    case 'tool.started':
      return {
        ...next,
        tools: [
          ...next.tools,
          {
            callId: text(data.callId) ?? String(next.tools.length),
            nodeId,
            name: text(data.name) ?? '',
            arguments: data.arguments,
            done: false,
          },
        ],
      };
    case 'tool.completed':
      return {
        ...next,
        tools: next.tools.map((call) =>
          call.callId === text(data.callId) ? { ...call, result: data.result, done: true } : call,
        ),
      };
    case 'input.requested':
    case 'approval.requested': {
      const asked = objectOf(data.data);
      const tools = Array.isArray(asked.tools)
        ? asked.tools.map((tool) => ({ name: text(objectOf(tool).name) ?? '', arguments: objectOf(tool).arguments }))
        : undefined;
      const pending: PendingRequest = {
        kind: type === 'approval.requested' ? 'approval' : 'input',
        requestId: text(data.requestId) ?? '',
        nodeId,
        ...(text(asked.prompt) ? { prompt: text(asked.prompt) } : {}),
        ...(typeof asked.schema === 'object' && asked.schema !== null ? { schema: asked.schema as Json } : {}),
        ...(tools ? { tools } : {}),
      };
      return withNode({ ...next, status: 'waiting', pending }, nodeId, (current) => ({
        ...current,
        status: 'waiting',
      }));
    }
    case 'run.suspended':
      return { ...next, status: 'waiting' };
    case 'run.completed':
      return { ...next, status: 'succeeded', pending: undefined };
    case 'run.failed':
      return { ...next, status: 'failed', pending: undefined, error: problemOf(body.data) };
    case 'run.cancelled':
      return { ...next, status: 'cancelled', pending: undefined };
    case 'run.expired':
      return { ...next, status: 'expired', pending: undefined };
    default:
      return next;
  }
}
