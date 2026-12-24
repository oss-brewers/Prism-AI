import { render } from '@testing-library/react';
import { vi } from 'vitest';
import { App } from '../App';
import { AuthProvider, CREDENTIAL_KEY, TOKEN_KEY } from '../auth';
import { href } from '../router';
import type { ApprovalQueueItem, ApprovalRequestSpec, PendingRequest, RunRecord, TenantRecord, TenantSettingsVersion } from '../api/types';

// A fake of the host's routes: answers from handlers keyed by "METHOD /path" (the path decoded, so a request id's %2F reads as '/'), and records
// every call. The fixtures are typed with the console's types of the server's records, and request bodies are checked against the OpenAPI
// document's (schema.gen.ts) in the tests.

export interface RecordedCall {
  method: string;
  path: string;
  query: URLSearchParams;
  headers: Headers;
  credentials: RequestCredentials | undefined;
  body: unknown;
}

type Handler = (call: RecordedCall, index: number) => Response | Promise<Response>;

export const API = '/agents-api';

export function json(body: unknown, status = 200, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } });
}

export function problem(status: number, code: string, detail: string, retryable = false): Response {
  return new Response(JSON.stringify({ type: `urn:prism:agents:error:${code}`, title: 'Refused.', status, detail, code, retryable, traceId: '00-trace-01' }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });
}

export const noContent = () => new Response(null, { status: 204 });
export const accepted = () => new Response(null, { status: 202 });

/** A server-sent event stream that sends these frames and closes. */
export function stream(frames: { id?: number; event: string; data: Record<string, unknown> }[]): Response {
  const text = frames.map((f) => `${f.id ? `id: ${f.id}\n` : ''}event: ${f.event}\ndata: ${JSON.stringify(f.data)}\n\n`).join(': keep-alive\n\n');
  const bytes = new TextEncoder().encode(text);
  return new Response(
    new ReadableStream<Uint8Array>({
      start(controller) {
        // In two pieces, so that a frame is split across reads.
        const half = Math.floor(bytes.length / 2);
        controller.enqueue(bytes.slice(0, half));
        controller.enqueue(bytes.slice(half));
        controller.close();
      },
    }),
    { status: 200, headers: { 'Content-Type': 'text/event-stream' } },
  );
}

export function fakeAgents(handlers: Record<string, Handler>) {
  const calls: RecordedCall[] = [];
  const counts = new Map<string, number>();
  const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(typeof input === 'string' ? input : input instanceof URL ? input.href : input.url, 'http://console.test');
    const method = (init?.method ?? 'GET').toUpperCase();
    let body: unknown = undefined;
    if (typeof init?.body === 'string') {
      try {
        body = JSON.parse(init.body);
      } catch {
        body = init.body;
      }
    }
    const call: RecordedCall = { method, path: decodeURIComponent(url.pathname), query: url.searchParams, headers: new Headers(init?.headers), credentials: init?.credentials, body };
    calls.push(call);
    const key = `${method} ${call.path}`;
    const index = counts.get(key) ?? 0;
    counts.set(key, index + 1);
    const handler = handlers[key];
    return handler ? handler(call, index) : problem(404, 'test.no_fake', `No fake for ${key}`);
  });
  return { fetchImpl: fetchImpl as unknown as typeof fetch, calls, called: (method: string, path: string) => calls.filter((c) => c.method === method && c.path === path) };
}

/** A JWT-shaped token (not signed: the console never verifies one). */
export function token(claims: Record<string, unknown> = {}): string {
  const encode = (value: unknown) => btoa(JSON.stringify(value)).replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
  return `${encode({ alg: 'none', typ: 'JWT' })}.${encode({ sub: 'ops@example.test', exp: Math.floor(Date.now() / 1000) + 3600, ...claims })}.sig`;
}

/** Renders the console at a path inside it, signed in with a token unless told otherwise. */
export function renderConsole(path: string, fetchImpl: typeof fetch, options: { signedIn?: 'token' | 'host' | false } = {}) {
  const mode = options.signedIn ?? 'token';
  if (mode === 'token') {
    sessionStorage.setItem(CREDENTIAL_KEY, 'token');
    sessionStorage.setItem(TOKEN_KEY, token());
  } else if (mode === 'host') {
    sessionStorage.setItem(CREDENTIAL_KEY, 'host');
  }
  window.history.replaceState(null, '', href(path));
  return render(
    <AuthProvider fetchImpl={fetchImpl} base={API}>
      <App />
    </AuthProvider>,
  );
}

// ------------------------------------------------------------------ fixtures, in the server's JSON

export const RUN = 'run_01JAPPROVE';
export const REQUEST = `${RUN}/2/call_1`;
const inAnHour = new Date(Date.now() + 3_600_000).toISOString();

export function runRecord(over: Partial<RunRecord> = {}): RunRecord {
  return {
    tenant: 'acme',
    id: RUN,
    rootRun: RUN,
    session: 'ses_01J',
    user: 'user:ana',
    agentName: 'support',
    agentVersion: '3',
    status: 'waitingForApproval',
    statusAt: '2026-12-24T10:00:00Z',
    stepCount: 2,
    inputTokens: 1200,
    outputTokens: 300,
    cost: 0.0123,
    currency: 'USD',
    activeTime: '00:00:04.5000000',
    createdAt: '2026-12-24T09:59:00Z',
    ...over,
  };
}

export const approvalTerms = {
  subject: 'tool:refund_order',
  rule: 'agent:0',
  approvers: { assignees: ['user:lead', 'group:finance'], requiredApprovers: 2, onExpiry: 'reject', escalationAssignees: ['user:cfo'], allowEdit: true, separateFromRequester: true },
  expiresAt: inAnHour,
  reason: 'Refunds over 100 need two approvers.',
};

export const pendingApproval: PendingRequest = { requestId: REQUEST, kind: 'approval', step: 2, callId: 'call_1', tool: 'refund_order', approval: approvalTerms };

export const queueItem: ApprovalQueueItem = {
  requestId: REQUEST,
  tenant: 'acme',
  run: RUN,
  agent: 'support',
  agentVersion: '3',
  step: 2,
  callId: 'call_1',
  tool: 'refund_order',
  subject: 'tool:refund_order',
  rule: 'agent:0',
  reason: 'Refunds over 100 need two approvers.',
  requestedFor: 'user:ana',
  assignees: ['user:lead', 'group:finance'],
  requiredApprovers: 2,
  approvals: 1,
  escalated: false,
  allowEdit: true,
  raisedAt: '2026-12-24T10:00:00Z',
  expiresAt: inAnHour,
  argumentsSha256: 'a'.repeat(64),
};

export function approvalSpec(over: Partial<ApprovalRequestSpec> = {}): ApprovalRequestSpec {
  return {
    requestId: REQUEST,
    subject: 'tool:refund_order',
    tenant: 'acme',
    agent: 'support',
    agentVersion: '3',
    run: RUN,
    step: 2,
    callId: 'call_1',
    tool: 'refund_order',
    arguments: { order: '42', amount: 180 },
    argumentsSha256: 'a'.repeat(64),
    risk: 'stateChanging',
    requestedFor: 'user:ana',
    expiresAt: inAnHour,
    onExpiry: 'reject',
    approvers: approvalTerms.approvers,
    rule: 'agent:0',
    reason: 'Refunds over 100 need two approvers.',
    ...over,
  };
}

export function tenantRecord(over: Partial<TenantRecord> = {}): TenantRecord {
  return { id: 'globex', status: 'active', displayName: 'Globex', settingsVersion: 2, createdAt: '2026-12-01T00:00:00Z', ...over };
}

export const settingsVersion: TenantSettingsVersion = {
  tenant: 'acme',
  version: 3,
  changedBy: 'user:admin',
  changedAt: '2026-12-20T10:00:00Z',
  settings: { captureContent: false, approvals: { rules: [{ subject: 'tool:refund_order', mode: 'requireApproval', assignees: ['user:lead'], requiredApprovers: 1 }] } },
};
