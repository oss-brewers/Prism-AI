// One reducer for a run's events (L10, section 14; L09, section 4). It builds the chat view, the test pane, the run page and the canvas's
// overlay, and replays a finished run from its events. It is pure: the same events give the same state.
import type { ServerEvent } from '@/api/sse';

export type RunStatus = 'idle' | 'running' | 'waiting' | 'succeeded' | 'failed' | 'cancelled' | 'expired';

export interface Usage {
  inputTokens: number;
  outputTokens: number;
  cost?: number;
  currency?: string;
}

export interface NodeRunState {
  status: 'running' | 'succeeded' | 'failed';
  name?: string;
  /** The order in which the node started, from 1. */
  order: number;
  activations: number;
  port?: string;
  durationMs?: number;
  usage?: Usage;
  retries?: number;
  error?: { code: string; message: string; handled: boolean };
  /** Present only for a caller who may read the run's content (L07, section 4.4). */
  input?: unknown;
  output?: unknown;
}

export interface ToolCall {
  toolCallId: string;
  name: string;
  nodeId?: string;
  arguments?: unknown;
  status: 'running' | 'ok' | 'error' | 'denied';
  durationMs?: number;
  result?: unknown;
}

export type PendingRequest =
  | { kind: 'approval'; requestId: string; inboxId: string; title: string; details?: string; assignees: string[]; expiresAt?: string; canDecide: boolean }
  | { kind: 'input'; requestId: string; inboxId: string; prompt: string; schema: Record<string, unknown> };

export interface CitationSource {
  id: string;
  kind?: string;
  documentName: string;
  pages?: number[];
  score?: number;
  link?: string;
  sourceUrl?: string;
  /** The context binding, dataset, document and chunk of a passage a run retrieved (T10.5), which the source viewer opens it through. */
  binding?: string;
  dataset?: string;
  document?: string;
  chunkId?: string | null;
}

export interface Citations {
  citations: { start: number; end: number; sources: number[] }[];
  sources: CitationSource[];
}

/** The events of L09, section 4, with the fields the reducer reads. */
export type RunEvent = Record<string, unknown>;

export interface RunState {
  status: RunStatus;
  runId?: string;
  content: string;
  messageId?: string;
  reasoning?: string;
  nodes: Record<string, NodeRunState>;
  tools: ToolCall[];
  pending: PendingRequest[];
  citations?: Citations;
  usage?: Usage;
  error?: { code: string; message: string; retryable: boolean; nodeId?: string };
  suspended?: { reason: string; waitingFor: unknown[] };
  warnings: { code: string; message: string }[];
  /** Events the server could not keep for this caller: the client fetches the run and its trace. */
  dropped: number;
  /** The last 2,000 events, for the timeline. Deltas are transient and not kept. */
  events: ServerEvent<RunEvent>[];
}

export const timelineBound = 2000;

export const idleRun: RunState = { status: 'idle', content: '', nodes: {}, tools: [], pending: [], warnings: [], dropped: 0, events: [] };

const transient = new Set(['content.delta', 'reasoning.delta']);
const str = (v: unknown): string => (typeof v === 'string' ? v : '');
const num = (v: unknown): number | undefined => (typeof v === 'number' && Number.isFinite(v) ? v : undefined);

function usageOf(v: unknown): Usage | undefined {
  if (v === null || typeof v !== 'object') return undefined;
  const u = v as Record<string, unknown>;
  const out: Usage = { inputTokens: num(u.inputTokens) ?? 0, outputTokens: num(u.outputTokens) ?? 0 };
  const cost = num(u.cost);
  if (cost !== undefined) out.cost = cost;
  if (typeof u.currency === 'string') out.currency = u.currency;
  return out;
}

function withNode(state: RunState, id: string, change: (node: NodeRunState) => NodeRunState): RunState {
  const prior = state.nodes[id] ?? { status: 'running', order: Object.keys(state.nodes).length + 1, activations: 0 };
  return { ...state, nodes: { ...state.nodes, [id]: change(prior) } };
}

function withoutPending(state: RunState, requestId: string): RunState {
  return { ...state, pending: state.pending.filter((p) => p.requestId !== requestId) };
}

function reduce(state: RunState, e: ServerEvent<RunEvent>): RunState {
  const d = e.data ?? {};
  switch (e.event) {
    case 'run.started':
      return { ...idleRun, status: 'running', runId: str(d.runId), events: state.events };
    case 'run.resumed':
    {
      const { suspended: _suspended, ...rest } = state;
      return { ...rest, status: 'running' };
    }
    case 'node.started': {
      const id = str(d.nodeId);
      return withNode(state, id, (n) => {
        const next: NodeRunState = { ...n, status: 'running', activations: n.activations + 1 };
        if (typeof d.nodeName === 'string') next.name = d.nodeName;
        if ('input' in d) next.input = d.input;
        delete next.error;
        return next;
      });
    }
    case 'node.completed': {
      const id = str(d.nodeId);
      return withNode(state, id, (n) => {
        const next: NodeRunState = { ...n, status: 'succeeded', port: str(d.port) || 'default' };
        const ms = num(d.durationMs);
        if (ms !== undefined) next.durationMs = (n.durationMs ?? 0) + ms;
        const usage = usageOf(d.usage);
        if (usage) {
          const prior = n.usage;
          next.usage = prior
            ? { ...usage, inputTokens: prior.inputTokens + usage.inputTokens, outputTokens: prior.outputTokens + usage.outputTokens, ...(usage.cost !== undefined || prior.cost !== undefined ? { cost: (prior.cost ?? 0) + (usage.cost ?? 0) } : {}) }
            : usage;
        }
        const retries = num(d.retries);
        if (retries !== undefined) next.retries = retries;
        if ('output' in d) next.output = d.output;
        return next;
      });
    }
    case 'node.failed': {
      const id = str(d.nodeId);
      return withNode(state, id, (n) => {
        const next: NodeRunState = { ...n, status: 'failed', error: { code: str(d.code), message: str(d.message), handled: d.handled === true } };
        const ms = num(d.durationMs);
        if (ms !== undefined) next.durationMs = (n.durationMs ?? 0) + ms;
        if (d.handled === true) next.port = 'error';
        return next;
      });
    }
    case 'content.delta': {
      const messageId = str(d.messageId);
      // A new message starts a new answer; a later turn of the same run does not append to the last one.
      const content = state.messageId !== undefined && messageId !== '' && messageId !== state.messageId ? str(d.text) : state.content + str(d.text);
      return { ...state, content, ...(messageId ? { messageId } : {}) };
    }
    case 'reasoning.delta':
      return { ...state, reasoning: (state.reasoning ?? '') + str(d.text) };
    case 'message.snapshot':
      // Sent once after a reconnection in mid-answer: the text so far, which the deltas lost in the drop would have built.
      return { ...state, content: str(d.text), messageId: str(d.messageId) || state.messageId } as RunState;
    case 'message.completed': {
      const next: RunState = { ...state, content: str(d.text) || state.content };
      if (typeof d.messageId === 'string') next.messageId = d.messageId;
      if (d.citations && typeof d.citations === 'object') next.citations = d.citations as Citations;
      return next;
    }
    case 'tool.started': {
      const call: ToolCall = { toolCallId: str(d.toolCallId), name: str(d.name), status: 'running' };
      if (typeof d.nodeId === 'string') call.nodeId = d.nodeId;
      if ('arguments' in d) call.arguments = d.arguments;
      return { ...state, tools: [...state.tools.filter((t) => t.toolCallId !== call.toolCallId), call] };
    }
    case 'tool.completed': {
      const id = str(d.toolCallId);
      const status = d.status === 'error' || d.status === 'denied' ? d.status : 'ok';
      return {
        ...state,
        tools: state.tools.map((t) => {
          if (t.toolCallId !== id) return t;
          const next: ToolCall = { ...t, status };
          const ms = num(d.durationMs);
          if (ms !== undefined) next.durationMs = ms;
          if ('result' in d) next.result = d.result;
          return next;
        }),
      };
    }
    case 'approval.requested': {
      const request: PendingRequest = {
        kind: 'approval', requestId: str(d.requestId), inboxId: str(d.inboxId), title: str(d.title),
        assignees: Array.isArray(d.assignees) ? d.assignees.map(String) : [], canDecide: d.canDecide === true,
        ...(typeof d.details === 'string' ? { details: d.details } : {}),
        ...(typeof d.expiresAt === 'string' ? { expiresAt: d.expiresAt } : {}),
      };
      return { ...withoutPending(state, request.requestId), pending: [...withoutPending(state, request.requestId).pending, request] };
    }
    case 'input.requested': {
      const request: PendingRequest = {
        kind: 'input', requestId: str(d.requestId), inboxId: str(d.inboxId), prompt: str(d.prompt),
        schema: d.schema && typeof d.schema === 'object' ? (d.schema as Record<string, unknown>) : {},
      };
      return { ...withoutPending(state, request.requestId), pending: [...withoutPending(state, request.requestId).pending, request] };
    }
    case 'approval.decided':
    case 'input.received':
      return withoutPending(state, str(d.requestId));
    case 'usage': {
      const usage = usageOf(d);
      return usage ? { ...state, usage } : state;
    }
    case 'citations':
      return { ...state, citations: { citations: Array.isArray(d.citations) ? (d.citations as Citations['citations']) : [], sources: Array.isArray(d.sources) ? (d.sources as CitationSource[]) : [] } };
    case 'run.suspended':
      return { ...state, status: 'waiting', suspended: { reason: str(d.reason), waitingFor: Array.isArray(d.waitingFor) ? d.waitingFor : [] } };
    case 'run.completed':
      return { ...state, status: 'succeeded', pending: [] };
    case 'run.failed': {
      const error: NonNullable<RunState['error']> = { code: str(d.code), message: str(d.message), retryable: d.retryable === true };
      if (typeof d.nodeId === 'string') error.nodeId = d.nodeId;
      return { ...state, status: d.code === 'studio.run.expired' ? 'expired' : 'failed', error, pending: [] };
    }
    case 'run.cancelled':
      return { ...state, status: 'cancelled', pending: [] };
    case 'events.dropped':
      return { ...state, dropped: state.dropped + (num(d.count) ?? 0) };
    case 'warning':
      return { ...state, warnings: [...state.warnings, { code: str(d.code), message: str(d.message) }] };
    default:
      // `reconnect`, the agents' and guardrails' events, retrieval and attachments: kept for the timeline only.
      return state;
  }
}

export function applyRunEvent(state: RunState, event: ServerEvent<RunEvent>): RunState {
  const next = reduce(state, event);
  if (transient.has(event.event)) return next;
  const events = next.events.length >= timelineBound ? [...next.events.slice(next.events.length - timelineBound + 1), event] : [...next.events, event];
  return { ...next, events };
}

/** A finished run replayed from its events. */
export function replay(events: readonly ServerEvent<RunEvent>[], from: RunState = idleRun): RunState {
  return events.reduce(applyRunEvent, from);
}

/** The run's cost: the usage event's when there is one, otherwise the sum of the nodes'. */
export function totalCost(state: RunState): number | undefined {
  if (state.usage?.cost !== undefined) return state.usage.cost;
  const costs = Object.values(state.nodes).map((n) => n.usage?.cost).filter((c): c is number => c !== undefined);
  return costs.length > 0 ? costs.reduce((a, b) => a + b, 0) : undefined;
}

export function isActive(state: RunState): boolean {
  return state.status === 'running' || state.status === 'waiting';
}
