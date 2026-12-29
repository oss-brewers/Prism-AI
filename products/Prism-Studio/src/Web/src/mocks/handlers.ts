// The mock server's handlers (L10, section 10). One router answers every route of api/pending.ts from the in-memory database: a list, an item,
// a create, a change and a delete by the shape of the path, and the few routes whose answers have their own form (the current user, the node
// catalogue, a draft, a stream). A route that has no behaviour yet answers studio.plane.unsupported naming the package that serves it, and
// each screen's package gives it one. Latency (200–800 ms in the browser) and failures on demand (?mock-fail=<code>) are simulated.
import { http, HttpResponse, type HttpHandler } from 'msw';
import { pendingRoutes, type Method, type PendingRoute } from '../api/pending';
import catalogueFixture from '../../../../tests/fixtures/canvas/catalogue.json';
import { db, type Row } from './db';
import { emptyDocument } from './seed';

export interface MockOptions {
  /** Milliseconds of latency: [min, max]. None in tests. */
  latency?: readonly [number, number];
  /** Also answer the routes Studio serves (npm run dev:mock), where there is no host. */
  described?: boolean;
  /** The page's query, read for mock-fail. */
  pageQuery?: () => string;
  /** Answer the routes Studio serves that the client uses, from the same database: in tests and in dev:mock, never against a host. */
  doubles?: boolean;
}

/** The status of a problem code (L09, section 6), for failures on demand. */
const statusOf: Record<string, number> = {
  'studio.auth.required': 401,
  'studio.auth.sign_in_failed': 401,
  'studio.auth.forbidden': 403,
  'studio.not_found': 404,
  'studio.workspace.not_active': 409,
  'studio.design.draft_changed': 409,
  'studio.design.locked': 423,
  'studio.design.invalid': 422,
  'studio.context.unavailable': 503,
  'studio.plane.unavailable': 503,
  'studio.plane.unsupported': 501,
  'studio.rate_limited': 429,
  'studio.internal': 500,
};

export function problem(code: string, detail: string, status = statusOf[code] ?? 400, extra: Record<string, unknown> = {}): Response {
  const headers: Record<string, string> = { 'Content-Type': 'application/problem+json', 'X-Trace-Id': 'mock-trace' };
  if (status === 429) headers['Retry-After'] = '2';
  return new Response(JSON.stringify({
    type: `https://prism.studio/problems/${code}`, title: detail, status, code, detail,
    retryable: status === 429 || status === 503, traceId: 'mock-trace', ...extra,
  }), { status, headers });
}

interface Compiled extends PendingRoute {
  pattern: RegExp;
  names: string[];
}

/** `{name}` becomes a segment without a slash or a colon, so that `{solution}:export` splits where the path does. */
export function compile(path: string): { pattern: RegExp; names: string[] } {
  const names: string[] = [];
  const source = path.split(/(\{[^}]+\})/).map((part) => {
    const param = /^\{([^}]+)\}$/.exec(part);
    if (param) {
      names.push(param[1]!);
      return '([^/:]+)';
    }
    return part.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  }).join('');
  return { pattern: new RegExp(`^${source}$`), names };
}

const routes: Compiled[] = pendingRoutes.map((r) => ({ ...r, ...compile(r.path) }));

export function match(method: string, pathname: string): { route: Compiled; params: Record<string, string> } | undefined {
  for (const route of routes) {
    if (route.method !== method) continue;
    const m = route.pattern.exec(pathname);
    if (m) return { route, params: Object.fromEntries(route.names.map((n, i) => [n, decodeURIComponent(m[i + 1]!)])) };
  }
  return undefined;
}

/** The collection a path names: its last literal segment, or the one before its last parameter. */
function collectionOf(path: string): string {
  const segments = path.split('/').filter((s) => s !== '' && !s.includes(':'));
  const literal = segments.filter((s) => !s.startsWith('{'));
  return literal[literal.length - 1] ?? '';
}

const parents: Record<string, string> = { solution: 'solution', app: 'app', design: 'design' };

function page(items: Row[], url: URL): Response {
  const limit = Math.min(200, Math.max(1, Number(url.searchParams.get('limit') ?? 50)));
  const start = Number(url.searchParams.get('cursor') ?? 0);
  const q = url.searchParams.get('q')?.toLowerCase();
  const filtered = q ? items.filter((i) => JSON.stringify(i).toLowerCase().includes(q)) : items;
  const slice = filtered.slice(start, start + limit).map(({ workspace: _w, ...rest }) => rest);
  const next = start + limit < filtered.length ? String(start + limit) : undefined;
  return HttpResponse.json(next === undefined ? { items: slice } : { items: slice, nextCursor: next });
}

async function body(request: Request): Promise<Record<string, unknown>> {
  try {
    return (await request.json()) as Record<string, unknown>;
  } catch {
    return {};
  }
}

/** A scripted run as server-sent events (L09, section 4), typed out at a reading pace. */
export function runStream(text: string, pace = 0, extra: Record<string, unknown> = {}): Response {
  const encoder = new TextEncoder();
  const runId = `run_${Date.now().toString(36)}`;
  let seq = 0;
  const frame = (event: string, data: unknown) => {
    seq += 1;
    return encoder.encode(`id: ${seq}\nevent: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
  };
  const stream = new ReadableStream<Uint8Array>({
    async start(controller) {
      controller.enqueue(frame('run.started', { runId, design: 'intake', version: 8, mode: 'test', ...extra }));
      for (const word of text.split(/(?<= )/)) {
        if (pace > 0) await new Promise((r) => setTimeout(r, pace));
        controller.enqueue(frame('content.delta', { text: word, messageId: 'msg_1' }));
      }
      controller.enqueue(frame('message.completed', { messageId: 'msg_1', text }));
      controller.enqueue(frame('run.completed', { runId, status: 'completed', durationMs: 900 }));
      controller.close();
    },
  });
  return new Response(stream, { headers: { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' } });
}

/** A test run's stream: each node started and completed in turn with its time and cost, then the answer, if any. */
export function testRunStream(nodes: readonly { id: string; name?: string }[], text: string, options: { echo?: unknown } = {}): Response {
  const encoder = new TextEncoder();
  const runId = `run_${Date.now().toString(36)}`;
  let seq = 0;
  const frame = (event: string, data: unknown, transient = false) => {
    seq += 1;
    return encoder.encode(`${transient ? '' : `id: ${seq}.0\n`}event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
  };
  const stream = new ReadableStream<Uint8Array>({
    start(controller) {
      controller.enqueue(frame('run.started', { runId, design: 'draft', version: 0, mode: 'test' }));
      nodes.forEach((n, i) => {
        controller.enqueue(frame('node.started', { nodeId: n.id, ...(n.name ? { nodeName: n.name } : {}), step: i + 1, input: options.echo ?? { text: 'Where is my refund?' } }));
        controller.enqueue(frame('node.completed', { nodeId: n.id, port: 'default', durationMs: 120 * (i + 1), usage: { inputTokens: 200, outputTokens: 40, cost: 0.0012 }, output: options.echo ?? { text: 'ok' } }));
      });
      if (text) {
        for (const word of text.split(/(?<= )/)) controller.enqueue(frame('content.delta', { text: word, messageId: 'msg_1' }, true));
        controller.enqueue(frame('message.completed', { messageId: 'msg_1', text }));
      }
      controller.enqueue(frame('usage', { inputTokens: 200 * nodes.length, outputTokens: 40 * nodes.length, cost: 0.0012 * nodes.length, currency: 'GBP', byModel: [] }));
      controller.enqueue(frame('run.completed', { runId, status: 'completed', durationMs: 900 }));
      controller.close();
    },
  });
  return new Response(stream, { headers: { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' } });
}

/** The playground's answer for one model: its words, then its usage. A model whose name says "broken" fails. */
function playgroundStream(model: string): Response {
  if (model.includes('broken')) return problem('model.unavailable', 'The model did not answer.', 503, { retryable: false });
  const encoder = new TextEncoder();
  const text = `Answer from ${model}.`;
  return new Response(new ReadableStream<Uint8Array>({
    start(controller) {
      const send = (event: string, data: unknown, id?: number) => controller.enqueue(encoder.encode(`${id ? `id: ${id}\n` : ''}event: ${event}\ndata: ${JSON.stringify(data)}\n\n`));
      send('run.started', { runId: `pg_${model}` }, 1);
      for (const word of text.split(/(?<= )/)) send('content.delta', { text: word, messageId: 'm' });
      send('message.completed', { messageId: 'm', text }, 2);
      send('usage', { inputTokens: 24, outputTokens: 6, cost: model.includes('gpt-5-mini') ? 0.0001 : 0.0009, currency: 'GBP', byModel: [] }, 3);
      send('run.completed', { runId: `pg_${model}`, status: 'completed', durationMs: 640 }, 4);
      controller.close();
    },
  }), { headers: { 'Content-Type': 'text/event-stream' } });
}

/** A stream that stays open and sends nothing until the test or the page closes it (an inbox with nothing new). */
function openStreamResponse(): Response {
  return new Response(new ReadableStream<Uint8Array>({ start() { /* held open */ } }), { headers: { 'Content-Type': 'text/event-stream' } });
}

/** A run's events as they would have been recorded, for the run page's timeline: finite for a finished run, held open for one that waits. */
function runEvents(run: Row): Response {
  const encoder = new TextEncoder();
  const lines: [string, Record<string, unknown>][] = [['run.started', { runId: run.id, design: (run.design as { slug?: string })?.slug, version: run.version, mode: run.mode }]];
  const trace = db.list('traces').find((tr) => tr.runId === run.id);
  for (const n of (trace?.nodes as { nodeId: string; activations: { status: string; port?: string; durationMs?: number }[] }[] | undefined) ?? []) {
    lines.push(['node.started', { nodeId: n.nodeId, step: 1 }]);
    for (const a of n.activations) if (a.status === 'completed') lines.push(['node.completed', { nodeId: n.nodeId, port: a.port ?? 'default', durationMs: a.durationMs ?? 0 }]);
  }
  if (run.status === 'completed') lines.push(['message.completed', { messageId: 'm', text: 'Done.' }], ['run.completed', { runId: run.id, status: 'completed', durationMs: 1000 }]);
  if (run.status === 'failed') lines.push(['run.failed', { runId: run.id, code: 'tool.unreachable', message: 'The invoice service did not answer.', retryable: true }]);
  if (run.status === 'waiting') lines.push(['run.suspended', { reason: 'approval', waitingFor: [] }]);
  const done = ['completed', 'failed', 'cancelled'].includes(String(run.status));
  return new Response(new ReadableStream<Uint8Array>({
    start(controller) {
      lines.forEach(([event, data], i) => controller.enqueue(encoder.encode(`id: ${i + 1}.0\nevent: ${event}\ndata: ${JSON.stringify(data)}\n\n`)));
      if (done) controller.close();
    },
  }), { headers: { 'Content-Type': 'text/event-stream' } });
}

function runView(run: Row): Record<string, unknown> {
  const { workspace: _w, ...rest } = run;
  return { component: (run.design as { kind?: string })?.kind === 'flow' ? 'workflow' : 'agents', ...rest, links: { events: `/api/v1/workspaces/${String(run.workspace)}/runs/${run.id}/events` } };
}

/** An uploaded file, as the attachment routes answer for it. */
async function attachment(request: Request): Promise<Response> {
  const form = await request.formData().catch(() => null);
  const file = form?.get('file');
  if (!(file instanceof Blob)) return problem('studio.validation', 'No file was sent.', 422);
  const name = (file as File).name || 'file';
  return HttpResponse.json({ blob: `blob_${Math.random().toString(36).slice(2, 10)}`, name, sizeBytes: file.size, mediaType: file.type || 'application/octet-stream' }, { status: 201 });
}

type Resolver = (request: Request, params: Record<string, string>, url: URL, route: PendingRoute) => Promise<Response> | Response;

// ---- Identity (design 12, sections 6.1 and 6.14) --------------------------------------------------------------------------------------

/** The mock's accounts: this password signs in; mfa@ then asks for a second factor; throttled@ is held back. */
export const mockPassword = 'correct horse battery';
export const mockCode = '123456';

function me(): Row {
  const row = db.list('me')[0]!;
  const now = Date.now();
  return { ...row, session: { idleExpiresAt: new Date(now + 8 * 3600_000).toISOString(), absoluteExpiresAt: new Date(now + 7 * 86_400_000).toISOString() } };
}

function mfaOf(): { enrolled: boolean; methods: string[] } {
  return db.list('me')[0]!.mfa as { enrolled: boolean; methods: string[] };
}

const identity: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/me': () => HttpResponse.json(me()),
  'PATCH /api/v1/me': async (request) => {
    const changes = await body(request);
    db.update('me', db.list('me')[0]!.id, {
      ...(typeof changes.name === 'string' ? { name: changes.name } : {}),
      ...(typeof changes.locale === 'string' ? { locale: changes.locale } : {}),
    });
    return HttpResponse.json(me());
  },
  'GET /api/v1/auth/options': () => HttpResponse.json({ tenancy: 'multi', password: true, passkeys: true, providers: [{ id: 'entra', name: 'Contoso Entra ID' }] }),
  'POST /api/v1/auth/sign-in': async (request) => {
    const { email, password } = await body(request) as { email?: string; password?: string };
    if (email === 'throttled@example.test') return problem('studio.rate_limited', 'Too many attempts.', 429);
    if (password !== mockPassword) return problem('studio.auth.sign_in_failed', 'The email or password is not right.');
    if (email === 'mfa@example.test') return HttpResponse.json({ mfaRequired: true, methods: ['totp', 'passkey', 'recovery'] });
    return HttpResponse.json(me());
  },
  'POST /api/v1/auth/mfa': async (request) => {
    const sent = await body(request) as { method?: string; code?: string };
    if (sent.method === 'passkey' || (sent.method === 'totp' && sent.code === mockCode) || (sent.method === 'recovery' && sent.code === 'abcd-efgh')) {
      return HttpResponse.json(me());
    }
    return problem('studio.auth.sign_in_failed', 'That code is not right.');
  },
  'POST /api/v1/auth/passkey/options': () => HttpResponse.json({
    challenge: 'Y2hhbGxlbmdlLWZyb20tc3R1ZGlv', rpId: 'localhost', timeout: 60_000, userVerification: 'preferred', allowCredentials: [],
  }),
  'POST /api/v1/auth/passkey': () => HttpResponse.json(me()),
  'POST /api/v1/auth/forgot-password': () => HttpResponse.json({ sent: true }, { status: 202 }),
  'POST /api/v1/auth/sign-out': () => new Response(null, { status: 204 }),
  'GET /api/v1/me/mfa': () => HttpResponse.json(mfaOf()),
  'GET /api/v1/me/sessions': () => HttpResponse.json({ items: db.list('userSessions') }),
  'DELETE /api/v1/me/sessions': () => {
    for (const s of db.list('userSessions')) db.remove('userSessions', s.id);
    return new Response(null, { status: 204 });
  },
  'DELETE /api/v1/me/sessions/{session}': (_r, p) =>
    (db.remove('userSessions', p.session!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'There is no such session.')),
  'GET /api/v1/me/passkeys': () => HttpResponse.json({ items: db.list('passkeys') }),
  'POST /api/v1/me/passkeys/options': () => HttpResponse.json({
    challenge: 'cmVnaXN0ZXItY2hhbGxlbmdl', rp: { name: 'Prism AI Studio', id: 'localhost' },
    user: { id: 'dXNyX2RhbmE', name: 'dana@example.test', displayName: 'Dana Ilić' }, pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
    timeout: 60_000, excludeCredentials: [],
  }),
  'POST /api/v1/me/passkeys': async (request) => {
    const { name } = await body(request) as { name?: string };
    return HttpResponse.json(db.insert('passkeys', { name: name ?? 'Passkey', createdAt: new Date().toISOString() }), { status: 201 });
  },
  'DELETE /api/v1/me/passkeys/{passkey}': (_r, p) =>
    (db.remove('passkeys', p.passkey!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'There is no such passkey.')),
  'POST /api/v1/me/mfa/totp': () => HttpResponse.json({
    secret: 'JBSWY3DPEHPK3PXP', uri: 'otpauth://totp/Prism%20AI%20Studio:dana%40example.test?secret=JBSWY3DPEHPK3PXP&issuer=Prism%20AI%20Studio',
  }),
  'POST /api/v1/me/mfa/totp:confirm': async (request) => {
    const { code } = await body(request) as { code?: string };
    if (code !== mockCode) {
      return problem('studio.validation', 'That code is not right.', 422, { errors: [{ field: 'code', code: 'invalid', message: 'That code is not right. Codes change every 30 seconds.' }] });
    }
    db.update('me', db.list('me')[0]!.id, { mfa: { enrolled: true, methods: [...new Set([...mfaOf().methods, 'totp'])] } });
    return HttpResponse.json({ recoveryCodes: ['abcd-efgh', 'ijkl-mnop', 'qrst-uvwx', 'yzab-cdef', 'ghij-klmn', 'opqr-stuv', 'wxyz-abcd', 'efgh-ijkl', 'mnop-qrst', 'uvwx-yzab'] });
  },
  'DELETE /api/v1/me/mfa/totp': () => {
    const methods = mfaOf().methods.filter((m) => m !== 'totp');
    db.update('me', db.list('me')[0]!.id, { mfa: { enrolled: methods.length > 0, methods } });
    return new Response(null, { status: 204 });
  },
};

// ---- Workspaces (design 12, section 6.1): a creation is followed through GET /provisioning ------------------------------------------------

/** The steps of a workspace's creation, in order. A workspace whose address contains "fail" stops at Prism Gateway until retried. */
export const provisioningSteps = ['studio', 'agents', 'gateway', 'runs', 'audit', 'active'] as const;

const workspaceRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'POST /api/v1/workspaces': async (request) => {
    const { name, slug } = await body(request) as { name?: string; slug?: string };
    if (!name || !slug) {
      return problem('studio.validation', 'A name and an address are needed.', 422, { errors: [{ field: name ? 'slug' : 'name', code: 'required', message: 'This is needed.' }] });
    }
    if (db.find('workspaces', slug)) {
      return problem('studio.validation', 'That address is taken.', 422, { errors: [{ field: 'slug', code: 'taken', message: 'That address is taken.' }] });
    }
    db.insert('workspaces', { slug, name, state: 'provisioning', role: 'owner' });
    const row = db.list('me')[0]!;
    db.update('me', row.id, { workspaces: [...(row.workspaces as unknown[]), { id: `wsp_${slug}`, slug, name, role: 'owner' }] });
    const operation = db.insert('operations', { workspace: slug, kind: 'create', done: 0, failing: slug.includes('fail'), createdAt: new Date().toISOString() });
    return HttpResponse.json({ id: operation.id, state: 'running' }, { status: 202, headers: { Location: `/api/v1/workspaces/${slug}/provisioning` } });
  },
  'POST /api/v1/workspaces/{workspace}/provisioning:retry': (_r, p) => {
    const operation = db.list('operations', p.workspace).find((o) => o.kind === 'create');
    if (operation) db.update('operations', operation.id, { failing: false });
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/groups': async (request, p) => {
    const sent = await body(request) as { name?: string; source?: string; role?: string; members?: string[] };
    const created = db.insert('groups', { workspace: p.workspace, name: sent.name ?? '', source: sent.source ?? 'local', members: sent.members ?? [], ...(sent.role ? { role: sent.role } : {}) });
    const { workspace: _w, ...rest } = created;
    return HttpResponse.json(rest, { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/invitations': async (request, p) => {
    const { emails, role } = await body(request) as { emails?: string[]; role?: string };
    const inviter = db.list('me')[0]!;
    const now = new Date();
    const created = (emails ?? []).map((email) => db.insert('invitations', {
      workspace: p.workspace, email, role: role ?? 'viewer', invitedBy: { id: inviter.id, name: inviter.name }, invitedAt: now.toISOString(),
      expiresAt: new Date(now.getTime() + 7 * 86_400_000).toISOString(),
    }));
    return HttpResponse.json({ items: created.map(({ workspace: _w, ...rest }) => rest) }, { status: 201 });
  },
};

/** One step further on each read, so that a test can follow a creation without waiting. */
/** The policy as GET /policy answers: the workspace's own, the combination in force, the deployment's bounds and each component's state. */
function policyView(row: Row): Record<string, unknown> {
  const policy = row.policy as { tools?: { maxRisk?: string }; limitCeiling?: Record<string, number> };
  const deployment = row.deployment as { maxRisk: string; limitCeiling: Record<string, number> } & Record<string, unknown>;
  const order = ['ReadOnly', 'StateChanging', 'Destructive'];
  const lower = (a?: string, b?: string) => (a && b ? order[Math.min(order.indexOf(a), order.indexOf(b))] : a ?? b);
  const ceiling = Object.fromEntries(Object.keys({ ...deployment.limitCeiling, ...policy.limitCeiling }).map((k) => [k, Math.min(deployment.limitCeiling[k] ?? Infinity, policy.limitCeiling?.[k] ?? Infinity)]));
  return {
    version: row.version, policy, deployment,
    effective: { ...deployment, version: row.version, maxRisk: lower(deployment.maxRisk, policy.tools?.maxRisk), limitCeiling: ceiling },
    projection: row.projection ?? [],
  };
}

function provisioning(workspace: string): Response {
  const ws = db.find('workspaces', workspace);
  if (!ws) return problem('studio.not_found', 'There is no such workspace.');
  const deletion = db.list('operations', workspace).find((o) => o.kind === 'delete');
  if (deletion) {
    // A deletion is followed to its end: each read moves it a step, and the last one removes the workspace.
    const steps = ['apps', 'runs', 'components', 'data', 'deleted'];
    const done = Math.min(steps.length, Number(deletion.done) + 1);
    db.update('operations', deletion.id, { done });
    const finished = done === steps.length;
    const at = String(deletion.createdAt);
    return HttpResponse.json({ workspace, state: finished ? 'deleted' : 'deleting', targets: [], operation: { id: deletion.id, workspace, kind: 'delete', state: finished ? 'completed' : 'running', steps: steps.slice(0, done).map((step) => ({ step, outcome: 'done', at })), createdAt: at, ...(finished ? { completedAt: at } : {}) } });
  }
  const operation = db.list('operations', workspace).find((o) => o.kind === 'create');
  if (!operation) return HttpResponse.json({ workspace, state: ws.state, targets: [], operation: null });
  const at = String(operation.createdAt);
  let done = Number(operation.done);
  const blocked = operation.failing === true && done === 2;
  if (!blocked && done < provisioningSteps.length) {
    done += 1;
    db.update('operations', operation.id, { done });
  }
  const steps: { step: string; outcome: string; at: string; detail?: string }[] = provisioningSteps.slice(0, done).map((step) => ({ step, outcome: 'done', at }));
  if (blocked) steps.push({ step: 'gateway', outcome: 'failed', at, detail: 'Prism Gateway refused the tenant: its quota service did not answer.' });
  const finished = done === provisioningSteps.length;
  if (finished && ws.state !== 'active') db.update('workspaces', ws.id, { state: 'active' });
  return HttpResponse.json({
    workspace,
    state: finished ? 'active' : 'provisioning',
    targets: [{
      target: 'gateway', state: blocked ? 'failed' : done > 2 ? 'applied' : 'pending', wantedVersion: 1, appliedVersion: done > 2 ? 1 : 0, attempts: blocked ? 2 : 1,
      ...(blocked ? { nextAttemptAt: new Date(Date.now() + 60_000).toISOString(), lastError: 'its quota service did not answer' } : {}),
    }],
    operation: { id: operation.id, workspace, kind: 'create', state: finished ? 'completed' : blocked ? 'failed' : 'running', steps, createdAt: at, ...(finished ? { completedAt: at } : {}) },
  });
}

// ---- Solutions (design 12, sections 6.2 and 6.3) ---------------------------------------------------------------------------------------

function slugOf(text: string): string {
  return text.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'solution';
}

function freshSlug(collection: string, base: string, workspace?: string): string {
  let slug = base;
  for (let n = 2; db.find(collection, slug, workspace); n += 1) slug = `${base}-${n}`;
  return slug;
}

function person(): { id: string; name: string } {
  const row = db.list('me')[0]!;
  return { id: row.id, name: String(row.name) };
}

const solutionRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'POST /api/v1/workspaces/{workspace}/solutions': async (request, p) => {
    const sent = await body(request) as { name?: string; description?: string; slug?: string };
    const now = new Date().toISOString();
    const name = String(sent.name ?? 'Solution');
    const { workspace: _w, ...row } = db.insert('solutions', { workspace: p.workspace, slug: freshSlug('solutions', String(sent.slug ?? slugOf(name)), p.workspace), name, description: sent.description ?? '', designs: 0, apps: 0, updatedAt: now, updatedBy: person() });
    return HttpResponse.json(row, { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/models/catalogue': (_r, p) => HttpResponse.json({ items: db.list('models', p.workspace).map(({ workspace: _w, ...rest }) => rest) }),
  'GET /api/v1/workspaces/{workspace}/gallery': (_r, _p, url) => {
    const kind = url.searchParams.get('kind');
    return HttpResponse.json({ items: db.list('gallery').filter((t) => !kind || t.kind === kind) });
  },
  'POST /api/v1/workspaces/{workspace}/solutions:from-template': async (request, p) => {
    const { template, name } = await body(request) as { template?: string; name?: string; mapping?: unknown };
    const found = db.find('gallery', template ?? '');
    if (!found) return problem('studio.not_found', 'There is no such template.');
    const now = new Date().toISOString();
    const title = name || String(found.name);
    const solution = db.insert('solutions', { workspace: p.workspace, slug: freshSlug('solutions', slugOf(title), p.workspace), name: title, description: found.description, designs: 1, apps: 0, updatedAt: now, updatedBy: person() });
    db.insert('designs', { workspace: p.workspace, solution: solution.id, slug: slugOf(String(found.name)), name: found.name, kind: found.kind, draftRevision: 1, updatedAt: now, updatedBy: person(), document: found.document, documentHash: `h-${solution.id}-1` });
    const { workspace: _w, ...rest } = solution;
    return HttpResponse.json(rest, { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs': async (request, p) => {
    const sent = await body(request) as { name?: string; kind?: string; slug?: string };
    const solution = db.find('solutions', p.solution!, p.workspace);
    if (!solution) return problem('studio.not_found', 'There is no such solution.');
    if (!sent.name || !sent.kind) return problem('studio.validation', 'A name and a kind are needed.', 422, { errors: [{ field: sent.name ? 'kind' : 'name', code: 'required', message: 'This is needed.' }] });
    const now = new Date().toISOString();
    const design = db.insert('designs', {
      workspace: p.workspace, solution: solution.id, slug: freshSlug('designs', sent.slug || slugOf(sent.name), p.workspace), name: sent.name, kind: sent.kind,
      draftRevision: 1, updatedAt: now, updatedBy: person(),
      document: { schemaVersion: '2.0', kind: sent.kind, settings: {}, variables: {}, nodes: [], edges: [], layout: {} }, documentHash: `h-new-${Date.now()}`,
    });
    db.update('solutions', solution.id, { designs: Number(solution.designs ?? 0) + 1, updatedAt: now });
    const { workspace: _w, document: _d, documentHash: _h, ...rest } = design;
    return HttpResponse.json(rest, { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}:export': (_r, p) => {
    const solution = db.find('solutions', p.solution!, p.workspace);
    if (!solution) return problem('studio.not_found', 'There is no such solution.');
    const designs = db.list('designs', p.workspace, { solution: solution.id }).map(({ workspace: _w, ...d }) => d);
    const file = JSON.stringify({ format: 'prism-solution', version: 1, solution: { name: solution.name, description: solution.description }, designs }, null, 2);
    return HttpResponse.json({ id: `op_${Date.now()}`, state: 'succeeded', result: { fileName: `${solution.slug}.prism.json`, contentType: 'application/json', blob: btoa(unescape(encodeURIComponent(file))) } }, { status: 202 });
  },
  'POST /api/v1/workspaces/{workspace}/solutions:import': async (request, p) => {
    const { blob } = await body(request) as { blob?: string };
    let parsed: { format?: string; solution?: { name?: string; description?: string }; designs?: Row[] } = {};
    try {
      parsed = JSON.parse(decodeURIComponent(escape(atob(blob ?? '')))) as typeof parsed;
    } catch {
      return problem('studio.design.unreadable', 'This file is not a solution package.', 422);
    }
    if (parsed.format !== 'prism-solution' || !parsed.solution?.name) return problem('studio.design.unreadable', 'This file is not a solution package.', 422);
    const now = new Date().toISOString();
    const designs = parsed.designs ?? [];
    const solution = db.insert('solutions', { workspace: p.workspace, slug: freshSlug('solutions', slugOf(parsed.solution.name), p.workspace), name: parsed.solution.name, description: parsed.solution.description, designs: designs.length, apps: 0, updatedAt: now, updatedBy: person() });
    for (const d of designs) {
      const { id: _id, ...rest } = d;
      db.insert('designs', {
        draftRevision: 1, documentHash: `h-import-${Date.now()}`,
        document: { schemaVersion: '2.0', kind: rest.kind, settings: {}, variables: {}, nodes: [], edges: [], layout: {} },
        ...rest, workspace: p.workspace, solution: solution.id, updatedAt: now, updatedBy: person(),
      });
    }
    return HttpResponse.json({ id: `op_${Date.now()}`, state: 'succeeded', result: { solution: solution.slug } }, { status: 202 });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/releases': async (request, p) => {
    const { designs, notes } = await body(request) as { designs?: { design: string; draftHash: string }[]; notes?: string };
    const now = new Date().toISOString();
    const publications = (designs ?? []).map(({ design, draftHash }) => {
      const row = db.find('designs', design, p.workspace);
      if (!row) return null;
      const number = Number(row.latestVersion ?? 0) + 1;
      db.update('designs', row.id, { latestVersion: number, updatedAt: now });
      const version = db.insert('versions', { design: row.id, number, documentHash: draftHash, publishedAt: now, publishedBy: person(), ...(notes ? { notes } : {}) });
      return { version, unchanged: false, entry: { kind: String(row.kind), name: String(row.slug), version: String(number) }, artefacts: [], pins: {}, warnings: [], liveIn: [] };
    }).filter(Boolean);
    const solution = db.find('solutions', p.solution!, p.workspace);
    const number = db.list('releases', p.workspace, { solution: String(solution?.id) }).length + 1;
    const release = db.insert('releases', {
      workspace: p.workspace, solution: String(solution?.id), number, publishedAt: now, publishedBy: person(), ...(notes ? { notes } : {}),
      publications: publications.map((x) => ({ design: x!.entry.name, version: Number(x!.entry.version) })),
    });
    return HttpResponse.json({ release: release.id, number, publications, unlisted: [] }, { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/releases': (_r, p) => {
    const solution = db.find('solutions', p.solution!, p.workspace);
    if (!solution) return problem('studio.not_found', 'There is no such solution or design.');
    const items = db.list('releases', p.workspace, { solution: solution.id }).sort((a, b) => Number(b.number) - Number(a.number))
      .map(({ workspace: _w, solution: _s, ...view }) => view);
    return HttpResponse.json({ items });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish': async (request, p) => {
    const row = db.find('designs', p.design!, p.workspace);
    if (!row) return problem('studio.not_found', 'No such design.');
    const { draftHash, notes } = await body(request) as { draftHash?: string; notes?: string };
    if (draftHash !== row.documentHash) return problem('studio.design.draft_changed', 'Someone saved this draft since you opened it.', 409);
    const now = new Date().toISOString();
    const number = Number(row.latestVersion ?? 0) + 1;
    db.update('designs', row.id, { latestVersion: number, updatedAt: now });
    const version = db.insert('versions', { design: row.id, number, documentHash: draftHash, publishedAt: now, publishedBy: person(), document: row.document, ...(notes ? { notes } : {}) });
    const { document: _d, design: _g, workspace: _w, ...view } = version;
    return HttpResponse.json({ version: view, unchanged: false, entry: { kind: String(row.kind), name: String(row.slug), version: String(number) }, artefacts: [], pins: {}, warnings: [], liveIn: [] }, { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}': (_r, p) => {
    const row = db.find('designs', p.design!, p.workspace);
    const version = row ? db.list('versions').find((v) => v.design === row.id && String(v.number) === p.number) : undefined;
    if (!row || !version) return problem('studio.not_found', 'No such version.');
    const { design: _g, workspace: _w, ...view } = version;
    return HttpResponse.json({ ...view, document: version.document ?? emptyDocument(String(row.kind)) });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}:restore': async (request, p) => {
    const row = db.find('designs', p.design!, p.workspace);
    const version = row ? db.list('versions').find((v) => v.design === row.id && String(v.number) === p.number) : undefined;
    if (!row || !version) return problem('studio.not_found', 'No such version.');
    const { draftHash } = await body(request) as { draftHash?: string };
    if (draftHash !== row.documentHash) return problem('studio.design.draft_changed', 'Someone saved this draft since you opened it.', 409);
    const revision = Number(row.draftRevision) + 1;
    const documentHash = `h-${row.slug}-${revision}`;
    const updatedAt = new Date().toISOString();
    db.update('designs', row.id, { document: version.document ?? emptyDocument(String(row.kind)), draftRevision: revision, documentHash, updatedAt });
    return HttpResponse.json({ revision, documentHash, updatedAt });
  },
  'PUT /api/v1/workspaces/{workspace}/apps/{app}/live': async (request, p) => {
    const app = db.find('apps', p.app!, p.workspace);
    if (!app) return problem('studio.not_found', 'No such app.');
    const { version } = await body(request) as { version?: number };
    const { workspace: _w, ...view } = db.update('apps', app.id, { liveVersion: version, updatedAt: new Date().toISOString() })!;
    return HttpResponse.json(view);
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run': (_r, p) => {
    const row = db.find('designs', p.design!, p.workspace);
    const nodes = ((row?.document as { nodes?: { id: string; name?: string }[] } | undefined)?.nodes ?? []).slice(0, 6);
    return testRunStream(nodes, 'Your refund was issued on 12 December.');
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/nodes/{node}:run': async (request, p) => {
    const { input } = await body(request) as { input?: unknown };
    return testRunStream([{ id: p.node! }], '', { echo: input });
  },
};

/** Routes whose answers have their own form. */
const special: Partial<Record<`${Method} ${string}`, Resolver>> = {
  ...identity,
  ...workspaceRoutes,
  ...solutionRoutes,
  'GET /api/v1/workspaces': (_r, _p, url) => page(db.list('workspaces'), url),
  'GET /api/v1/workspaces/{workspace}': (_r, p) => {
    const row = db.find('workspaces', p.workspace!);
    return row ? HttpResponse.json(row) : problem('studio.not_found', 'No such workspace.');
  },
  'GET /api/v1/workspaces/{workspace}/catalog/nodes': (_r, _p, url) => {
    // The shared fixture catalogue (tests/fixtures/canvas), which the golden documents are validated against.
    const kind = (url.searchParams.get('kind') ?? 'flow') as keyof typeof catalogueFixture.kinds;
    const nodes = catalogueFixture.kinds[kind] ?? [];
    return HttpResponse.json({
      etag: 'W/"cat-mock"', capabilities: { context: true, sandbox: true, bindings: ['main'] },
      categories: catalogueFixture.categories, nodes,
    }, { headers: { ETag: 'W/"cat-mock"' } });
  },
  'GET /api/v1/workspaces/{workspace}/catalog/capabilities': () => HttpResponse.json({ context: true, sandbox: true, bindings: ['main'] }),
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft': (_r, p) => {
    const design = db.find('designs', p.design!, p.workspace);
    if (!design) return problem('studio.not_found', 'No such design.');
    return HttpResponse.json({
      designId: design.id, kind: design.kind, revision: design.draftRevision, documentHash: design.documentHash, document: design.document,
      upgradedFrom: null, findings: { forHash: design.documentHash, items: [] }, updatedBy: design.updatedBy, updatedAt: design.updatedAt,
    });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock': (_r, p) => {
    const design = db.find('designs', p.design!, p.workspace);
    if (!design) return problem('studio.not_found', 'No such design.');
    const holder = design.lockedBy as { id: string; name: string } | undefined;
    const me = db.list('me')[0]!;
    if (holder && holder.id !== me.id) return problem('studio.design.locked', `${holder.name} is editing this design.`, 423, { details: { holder: holder.name } });
    return HttpResponse.json({ holder: { id: me.id, name: me.name }, until: new Date(Date.now() + 120_000).toISOString(), mine: true });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock': () => new Response(null, { status: 204 }),
  'PUT /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft': async (request, p) => {
    const design = db.find('designs', p.design!, p.workspace);
    if (!design) return problem('studio.not_found', 'No such design.');
    const { baseHash, document } = await body(request);
    if (baseHash !== design.documentHash) {
      return problem('studio.design.draft_changed', 'Someone saved this draft since you opened it.', 409, { current: { document: design.document, documentHash: design.documentHash, revision: design.draftRevision } });
    }
    const revision = Number(design.draftRevision) + 1;
    const documentHash = `h-${design.slug}-${revision}`;
    const updatedAt = new Date().toISOString();
    db.update('designs', design.id, { document, draftRevision: revision, documentHash, updatedAt });
    return HttpResponse.json({ revision, documentHash, updatedAt });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate': async (request, p) => {
    const design = db.find('designs', p.design!, p.workspace);
    const sent = await body(request);
    const forHash = typeof sent.baseHash === 'string' ? sent.baseHash : String(design?.documentHash ?? '');
    return HttpResponse.json({ forHash, passesRun: [1, 2, 3, 4, 5, 6], counts: { error: 0, warning: 0, info: 0 }, findings: [] });
  },
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages': async (request, p) => {
    const app = db.find('apps', p.app!, p.workspace);
    if (!app) return problem('studio.not_found', 'No such app.');
    const { text } = await body(request) as { text?: string };
    const now = new Date().toISOString();
    let session = p.session === 'new' ? undefined : db.find('sessions', p.session!, p.workspace);
    session ??= db.insert('sessions', { app: app.id, workspace: p.workspace, title: String(text ?? '').slice(0, 60) || 'New conversation', startedAt: now, lastMessageAt: now, state: 'idle' });
    // "Repeat: …" has the made-up model answer with what follows, as a model may repeat what it was given: the browser's HostileContentSuite.
    const answer = typeof text === 'string' && text.startsWith('Repeat: ') ? text.slice('Repeat: '.length) : 'Your refund was issued on 12 December.';
    db.insert('messages', { session: session.id, role: 'user', text: String(text ?? ''), at: now });
    db.insert('messages', { session: session.id, role: 'assistant', text: answer, at: now });
    return runStream(answer, 0, { sessionId: session.id });
  },
  'GET /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages': (_r, p) =>
    HttpResponse.json({ items: db.list('messages').filter((m) => m.session === p.session).map(({ session: _s, ...m }) => m) }),
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}:cancel': () => new Response(null, { status: 204 }),
  'POST /api/v1/workspaces/{workspace}/apps/{app}/attachments': async (request) => attachment(request),
  'POST /api/v1/public/apps/{token}/attachments': async (request) => attachment(request),
  'GET /api/v1/public/apps/{token}': (_r, p) => {
    const token = db.list('embedTokens').find((e) => e.value === p.token);
    const app = token ? db.find('apps', String(token.app)) : undefined;
    return app ? HttpResponse.json({ name: app.name, greeting: `Hello! Ask ${String(app.name)} anything.` }) : problem('studio.auth.token_invalid', 'This link is not valid.', 401);
  },
  'GET /api/v1/workspaces/{workspace}/inbox/events': () => openStreamResponse(),
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate': async (request, p) => {
    const row = db.find('designs', p.design!, p.workspace);
    if (!row) return problem('studio.not_found', 'No such design.');
    const { version, reapply, confirm } = await body(request) as { version?: number; reapply?: string; confirm?: boolean };
    const previous = row.activeVersion ?? null;
    const all = reapply === 'all-documents';
    const datasets = [{ dataset: 'ds_handbook', documents: 12, affected: 12, reingesting: all && confirm ? 12 : 0 }];
    if (all && !confirm) return HttpResponse.json({ version, reapply, activated: false, datasets });
    db.update('designs', row.id, { activeVersion: version });
    return HttpResponse.json({ version, reapply: reapply ?? 'new-documents', activated: true, datasets, previous });
  },
  'POST /api/v1/workspaces/{workspace}/context-bindings/{binding}:check': (_r, p) => {
    const b = db.find('context-bindings', p.binding!);
    return HttpResponse.json(b?.state === 'reachable' ? { ok: true, state: 'reachable', version: b.version } : { ok: false, state: String(b?.state ?? 'unreachable'), message: String(b?.message ?? 'It did not answer.') });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample': async (request) => {
    const form = await request.formData().catch(() => null);
    const file = form?.get('file');
    const name = file instanceof Blob ? ((file as File).name || 'sample') : 'sample';
    return HttpResponse.json({ document: name, stages: [
      { nodeId: 'parse', stage: '1', label: 'Parse', summary: '3 pages, 2 tables', items: ['Page 1: Refund policy', 'Page 2: Time limits', 'Table: Refund amounts'] },
      { nodeId: 'chunk', stage: '2', label: 'Chunk', summary: '12 chunks of about 400 tokens', items: ['Refunds are issued within 14 days…', 'Damaged items are refunded in full…'] },
      { nodeId: 'index', stage: '7', label: 'Index', summary: '12 chunks indexed', items: ['keyword and vector index'] },
    ] });
  },
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:try-retrieval': async (request) => {
    const { question, node, compare } = await body(request) as { question?: string; node?: string; compare?: string };
    if (!question?.trim()) return problem('studio.validation', 'Ask a question.');
    const trial = (nodeId: string) => ({ nodeId, template: `layer-${nodeId}`, steps: [
      { stage: 'retrieve', status: 'succeeded', output: { chunks: [{ text: 'Refunds are issued within 14 days…' }] }, durationMs: 42 },
      { stage: 'answer', status: 'succeeded', output: { text: 'Within 14 days.' }, durationMs: 380 },
    ] });
    return HttpResponse.json({ question, trials: [trial(node ?? 'strategy'), ...(compare ? [trial(compare)] : [])] });
  },
  // Operate (design 12, section 6.11)
  'GET /api/v1/workspaces/{workspace}/usage': (_r, p, url) => {
    const days = new Map<string, { cost: number | null; inputTokens: number; outputTokens: number; unpricedCalls: number }>();
    for (const u of db.list('usage', p.workspace)) {
      const d = days.get(String(u.day)) ?? { cost: null as number | null, inputTokens: 0, outputTokens: 0, unpricedCalls: 0 };
      days.set(String(u.day), { cost: u.cost === null ? d.cost : (d.cost ?? 0) + Number(u.cost), inputTokens: d.inputTokens + Number(u.inputTokens), outputTokens: d.outputTokens + Number(u.outputTokens), unpricedCalls: d.unpricedCalls + Number(u.unpricedCalls) });
    }
    return page([...days.entries()].map(([day, d]) => ({ id: day, day, cost: d.cost === null ? null : d.cost.toFixed(4), currency: 'GBP', inputTokens: d.inputTokens, outputTokens: d.outputTokens, unpricedCalls: d.unpricedCalls })), url);
  },
  'GET /api/v1/workspaces/{workspace}/usage/sums': (_r, p, url) => {
    const by = (url.searchParams.get('by') ?? 'model') as 'model' | 'app' | 'design' | 'person';
    const rows = new Map<string, { cost: number; priced: boolean; inputTokens: number; outputTokens: number; calls: number; unpricedCalls: number }>();
    const total = { cost: 0, priced: true, inputTokens: 0, outputTokens: 0, calls: 0, unpricedCalls: 0 };
    for (const u of db.list('usage', p.workspace)) {
      const k = String(u[by]);
      const r = rows.get(k) ?? { cost: 0, priced: true, inputTokens: 0, outputTokens: 0, calls: 0, unpricedCalls: 0 };
      for (const acc of [r, total]) {
        if (u.cost === null) acc.priced = acc === r ? false : acc.priced; else acc.cost += Number(u.cost);
        acc.inputTokens += Number(u.inputTokens); acc.outputTokens += Number(u.outputTokens); acc.calls += Number(u.calls); acc.unpricedCalls += Number(u.unpricedCalls);
      }
      rows.set(k, r);
    }
    const view = (key: string, r: typeof total) => ({ key, label: key, cost: r.priced || r.cost > 0 ? r.cost.toFixed(4) : null, inputTokens: r.inputTokens, outputTokens: r.outputTokens, calls: r.calls, unpricedCalls: r.unpricedCalls });
    return HttpResponse.json({ currency: 'GBP', rows: [...rows.entries()].map(([k, r]) => view(k, r)), total: view('total', total) });
  },
  'GET /api/v1/workspaces/{workspace}/audit': (_r, p, url) => {
    const action = url.searchParams.get('action');
    const actor = url.searchParams.get('actor');
    return page(db.list('audit', p.workspace).filter((a) => (!action || String(a.action).includes(action)) && (!actor || a.actor === actor)).map(({ workspace: _w, ...a }) => a), url);
  },
  'POST /api/v1/workspaces/{workspace}/audit:export': (_r, p) => {
    const operation = db.insert('operations', { workspace: p.workspace, kind: 'audit-export', done: 0, createdAt: new Date().toISOString() });
    return HttpResponse.json({ id: operation.id, state: 'queued', progress: 0 }, { status: 202 });
  },
  'GET /api/v1/workspaces/{workspace}/operations/{id}': (_r, p) => {
    const operation = db.find('operations', p.id!, p.workspace);
    if (!operation) return problem('studio.not_found', 'No such operation.');
    const done = Math.min(3, Number(operation.done ?? 0) + 1);
    db.update('operations', operation.id, { done });
    return HttpResponse.json(done >= 3
      ? { id: operation.id, state: 'succeeded', progress: 1, result: { link: `/api/v1/workspaces/${String(p.workspace)}/exports/${operation.id}.jsonl` } }
      : { id: operation.id, state: 'running', progress: done / 3 });
  },
  'POST /api/v1/workspaces/{workspace}/audit:verify': (_r, p) => HttpResponse.json({ valid: true, checked: db.list('audit', p.workspace).length }),
  'GET /api/v1/workspaces/{workspace}/evaluation-sets': (_r, p, url) => page(db.list('evaluationSets', p.workspace).map(({ workspace: _w, ...x }) => x), url),
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs': (_r, p, url) => {
    const set = db.list('evaluationSets', p.workspace).find((x) => x.slug === p.set);
    return page(db.list('evaluationRuns').filter((r) => r.set === set?.id).map(({ set: _s, reads: _r2, cases: _c, ...r }) => r), url);
  },
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs': async (request, p) => {
    const set = db.list('evaluationSets', p.workspace).find((x) => x.slug === p.set);
    if (!set) return problem('studio.not_found', 'No such set.');
    const { version } = await body(request) as { version?: number };
    const { set: _s, reads: _r, ...run } = db.insert('evaluationRuns', { set: set.id, version: version ?? 8, state: 'running', progress: 0, passed: 0, failed: 0, total: Number(set.cases), startedAt: new Date().toISOString(), reads: 0 });
    return HttpResponse.json(run, { status: 202 });
  },
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}': (_r, p) => {
    const run = db.find('evaluationRuns', p.run!);
    if (!run) return problem('studio.not_found', 'No such run.');
    if (run.state === 'running') {
      const reads = Number(run.reads) + 1;
      const total = Number(run.total);
      const doneCases = Math.min(total, reads);
      const finished = doneCases === total;
      db.update('evaluationRuns', run.id, { reads, progress: doneCases / total, passed: doneCases, failed: 0, state: finished ? 'passed' : 'running',
        ...(finished ? { cases: Array.from({ length: total }, (_, i) => ({ id: `c${i + 1}`, input: `Case ${i + 1}`, outcome: 'passed', passed: true, score: 4.5 })) } : {}) });
    }
    const { set: _s, reads: _r2, ...view } = db.find('evaluationRuns', p.run!)!;
    return HttpResponse.json(view);
  },
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/comparison': (_r, _p, url) => {
    const a = db.find('evaluationRuns', url.searchParams.get('from') ?? '');
    const b = db.find('evaluationRuns', url.searchParams.get('to') ?? '');
    const rows = ((b?.cases ?? []) as { id: string; input: string; passed: boolean }[]).map((c) => {
      const from = ((a?.cases ?? []) as { id: string; passed: boolean }[]).find((x) => x.id === c.id)?.passed;
      const change = from === undefined ? 'added' : from && !c.passed ? 'regressed' : !from && c.passed ? 'fixed' : 'unchanged';
      return { key: c.id, input: c.input, change, from, to: c.passed };
    });
    const rank = { regressed: 0, fixed: 1, added: 2, removed: 3, unchanged: 4 } as Record<string, number>;
    return HttpResponse.json({ from: a?.id, to: b?.id, cases: rows.sort((x, y) => rank[x.change]! - rank[y.change]!) });
  },
  // Admin (design 12, section 6.13)
  'GET /api/v1/admin/workspaces': (_r, _p, url) => page(db.list('adminWorkspaces'), url),
  'POST /api/v1/admin/workspaces/{workspace}:suspend': (_r, p) => HttpResponse.json(db.update('adminWorkspaces', p.workspace!, { state: 'suspended' })),
  'POST /api/v1/admin/workspaces/{workspace}:resume': (_r, p) => HttpResponse.json(db.update('adminWorkspaces', p.workspace!, { state: 'active' })),
  'DELETE /api/v1/admin/workspaces/{workspace}': (_r, p) => {
    db.update('adminWorkspaces', p.workspace!, { state: 'deleting' });
    return HttpResponse.json({ id: `op_${p.workspace}`, state: 'running' }, { status: 202 });
  },
  'GET /api/v1/admin/policy': () => HttpResponse.json({ tools: { maxRisk: 'Destructive' }, limitCeiling: { maxSteps: 50, maxCost: 5 }, sandbox: { allowed: true, minimumIsolation: 'process' }, captureContent: true }),
  'GET /api/v1/admin/usage': (_r, _p, url) => page(db.list('adminWorkspaces').map((w) => ({ id: w.id, key: w.slug, label: w.name, cost: (w.usage as { cost?: string } | undefined)?.cost ?? null, inputTokens: 0, outputTokens: 0, calls: 0, unpricedCalls: w.usage ? 0 : 12 })), url),
  'GET /api/v1/workspaces/{workspace}/retention': (_r, p) => {
    const { id: _i, workspace: _w, ...r } = db.find('retention', p.workspace!) ?? { id: '', workspace: '', runsDays: null, sessionsDays: null, transcriptsDays: null };
    return HttpResponse.json(r);
  },
  'PUT /api/v1/workspaces/{workspace}/retention': async (request, p) => {
    const sent = await body(request);
    const { id: _i, workspace: _w, ...r } = db.update('retention', p.workspace!, sent)!;
    return HttpResponse.json(r);
  },
  'POST /api/v1/workspaces/{workspace}/policy:preview': async (request) => {
    const sent = await body(request) as { tools?: { maxRisk?: string } };
    // Lowering the tools' risk affects the live apps whose agents call state-changing tools.
    return HttpResponse.json({ affected: sent.tools?.maxRisk === 'ReadOnly' ? [{ app: 'triage-api', version: 7, rule: 'tools.maxRisk' }] : [] });
  },
  // The catalogue (design 12, section 6.9)
  'GET /api/v1/workspaces/{workspace}/models/settings': (_r, p) => {
    const { id: _i, workspace: _w, ...settings } = db.find('modelSettings', p.workspace!)!;
    return HttpResponse.json(settings);
  },
  'PUT /api/v1/workspaces/{workspace}/models/settings': async (request, p) => {
    const row = db.find('modelSettings', p.workspace!)!;
    const sent = await body(request) as { version?: number; connections?: { name: string; provider: string; endpoint: string; credential?: string }[]; defaults?: Record<string, string>; routes?: unknown[] };
    if (sent.version !== row.version) return problem('studio.plane.version_conflict', 'The settings changed since you read them.', 409);
    const known = (row.connections as { name: string; credentialSet: boolean }[]);
    const connections = sent.connections?.map(({ credential, ...c }) => ({ ...c, credentialSet: Boolean(credential) || known.some((k) => k.name === c.name && k.credentialSet) }));
    const { id: _i, workspace: _w, ...updated } = db.update('modelSettings', row.id, {
      version: Number(row.version) + 1, ...(connections ? { connections } : {}), ...(sent.defaults ? { defaults: sent.defaults } : {}), ...(sent.routes ? { routes: sent.routes } : {}),
    })!;
    return HttpResponse.json(updated);
  },
  'POST /api/v1/workspaces/{workspace}/models/connections/{name}:check': (_r, p) =>
    HttpResponse.json(p.name === 'local' ? { ok: false, message: 'The endpoint did not answer.' } : { ok: true, latencyMs: 182 }),
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:test': async (request, p) => {
    const { arguments: args } = await body(request) as { arguments?: Record<string, unknown> };
    return HttpResponse.json({ outcome: 'succeeded', status: 200, result: JSON.stringify({ tool: p.slug, received: args ?? {} }, null, 2), durationMs: 84 });
  },
  'POST /api/v1/workspaces/{workspace}/tools:from-openapi': () => HttpResponse.json({ document: 'a'.repeat(64), title: 'Orders', servers: ['https://api.example.com'], items: [
    { id: 'getOrder', method: 'GET', path: '/orders/{id}', summary: 'Get an order', risk: 'ReadOnly' },
    { id: 'cancelOrder', method: 'POST', path: '/orders/{id}/cancel', summary: 'Cancel an order', risk: 'StateChanging' },
  ] }),
  'POST /api/v1/workspaces/{workspace}/tools': async (request, p) => {
    const sent = await body(request) as { name?: string; request?: unknown; risk?: string; operation?: string };
    const name = String(sent.name ?? sent.operation ?? 'tool');
    const { workspace: _w, ...tool } = db.insert('tools', {
      workspace: p.workspace, slug: name.toLowerCase().replace(/[^a-z0-9]+/g, '-'), name, risk: sent.risk ?? 'StateChanging', source: sent.request ? 'http' : 'openapi',
      waitsForApproval: (sent.risk ?? 'StateChanging') !== 'ReadOnly', ...(sent.request ? { request: sent.request } : {}),
    });
    return HttpResponse.json(tool, { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh': (_r, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    if (!server) return problem('studio.not_found', 'No such server.');
    const pending = { added: [{ name: 'merge-customers', risk: 'Destructive' }], removed: ['update-address'], changed: [{ name: 'find-customer', risk: 'StateChanging' }] };
    const { workspace: _w, ...view } = db.update('mcp-servers', server.id, { pending })!;
    return HttpResponse.json(view);
  },
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools': async (request, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    if (!server) return problem('studio.not_found', 'No such server.');
    const { tools } = await body(request) as { tools?: string[] };
    const pending = server.pending as { added: { name: string; risk: string }[]; removed: string[]; changed: { name: string; risk: string }[] } | undefined;
    let list = (server.tools as { name: string; risk: string }[]).filter((x) => !pending?.removed.includes(x.name));
    list = list.map((x) => pending?.changed.find((c) => c.name === x.name) ?? x);
    list = [...list, ...(pending?.added ?? [])].filter((x) => !tools || tools.includes(x.name) || (server.tools as { name: string }[]).some((o) => o.name === x.name));
    const { workspace: _w, pending: _p, ...view } = db.update('mcp-servers', server.id, { tools: list, pending: undefined })!;
    return HttpResponse.json(view);
  },
  'POST /api/v1/workspaces/{workspace}/skills:import': async (request, p) => {
    const form = await request.formData().catch(() => null);
    const file = form?.get('file');
    const name = file instanceof Blob ? ((file as File).name || 'skill').replace(/\.(zip|tar|gz)$/i, '') : 'skill';
    const { workspace: _w, ...skill } = db.insert('skills', { workspace: p.workspace, slug: name.toLowerCase().replace(/[^a-z0-9]+/g, '-'), name, latestVersion: 1, files: ['SKILL.md'] });
    return HttpResponse.json(skill, { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/versions': (_r, p, url) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    return page(db.list('skillVersions').filter((v) => v.skill === skill?.id).map(({ skill: _s, id: _i, ...v }) => ({ ...v, id: String(v.number) })), url);
  },
  'GET /api/v1/workspaces/{workspace}/runs/{run}/trace': (_r, p) => {
    const trace = db.list('traces').find((tr) => tr.runId === p.run);
    return HttpResponse.json(trace ? (({ id: _i, ...rest }) => rest)(trace) : { runId: p.run, nodes: [] });
  },
  'POST /api/v1/workspaces/{workspace}/runs/{run}/rerun': async (request, p) => {
    const run = db.find('runs', p.run!, p.workspace);
    if (!run) return problem('studio.not_found', 'No such run.');
    const { version } = await body(request) as { version?: number };
    const { workspace: _w, usage: _u, finishedAt: _f, id: _id, ...copy } = run;
    const { workspace: _w2, ...fresh } = db.insert('runs', { ...copy, workspace: p.workspace, status: 'running', version: version ?? run.version, startedAt: new Date().toISOString(), trigger: 'rerun' });
    return HttpResponse.json(fresh, { status: 202 });
  },
  'GET /api/v1/workspaces/{workspace}/apps/{app}/live/history': (_r, p, url) => {
    const app = db.find('apps', p.app!, p.workspace);
    return page(db.list('liveHistory').filter((h) => h.app === app?.id).map(({ app: _a, ...h }) => h), url);
  },
  'GET /api/v1/workspaces/{workspace}/runs': (_r, p, url) => {
    const app = url.searchParams.get('app');
    const found = app ? db.find('apps', app, p.workspace) : undefined;
    return page(db.list('runs', p.workspace).filter((r) => !app || (r.app as { id?: string } | undefined)?.id === found?.id).map(({ workspace: _w, ...r }) => r), url);
  },
  'POST /api/v1/workspaces/{workspace}/apps': async (request, p) => {
    const sent = await body(request) as { name?: string; kind?: string; design?: string; slug?: string };
    const design = db.list('designs', p.workspace).find((d) => d.slug === sent.design || d.id === sent.design);
    if (!design) return problem('studio.validation', 'Choose a design.', 422, { errors: [{ field: 'design', code: 'required', message: 'Choose a design.' }] });
    const solution = db.find('solutions', String(design.solution));
    const now = new Date().toISOString();
    const slug = String(sent.slug ?? sent.name ?? 'app').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
    const { workspace: _w, ...app } = db.insert('apps', {
      workspace: p.workspace, slug, name: sent.name, kind: sent.kind ?? 'chat', enabled: true, updatedAt: now,
      design: { id: design.id, slug: design.slug, kind: design.kind, solution: solution?.slug ?? '' },
      ...(design.latestVersion ? { liveVersion: design.latestVersion } : {}),
    });
    return HttpResponse.json(app, { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/playground/completions': async (request) => {
    const { model } = await body(request) as { model?: string };
    return playgroundStream(String(model ?? ''));
  },
  'POST /api/v1/public/apps/{token}/messages': () => runStream('Hello from the embedded chat.'),
  'GET /api/v1/workspaces/{workspace}/system/health': () => HttpResponse.json({
    status: 'healthy',
    components: [
      { name: 'Prism-Agents', status: 'healthy', reachable: true, version: '3.4.1', supported: true },
      { name: 'Prism AI Workflow', status: 'healthy', reachable: true, version: '2.1.0', supported: true },
      { name: 'Prism Gateway', status: 'healthy', reachable: true, version: '1.9.2', supported: true },
      { name: 'Prism-RAG', status: 'healthy', reachable: true, version: '5.0.3', supported: true },
    ],
  }),
};

/**
 * Test doubles for routes Studio serves (L10, section 10): what a pending route's mock becomes once its package serves it. They answer in
 * tests and in dev:mock, where there is no host, and never in `npm run dev`, where the host answers.
 */
const doubles: { method: Method; pattern: RegExp; names: string[]; resolve: (params: Record<string, string>, url: URL, request: Request) => Response | Promise<Response> }[] = [
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/keys'), resolve: (params) => HttpResponse.json(db.list('keys', params.workspace).map(({ workspace: _w, ...k }) => k)) },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/keys'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { name?: string; apps?: string[]; permissions?: string[] };
      const prefix = `psk_${Math.random().toString(36).slice(2, 6)}`;
      const { workspace: _w, ...credential } = db.insert('keys', { workspace: params.workspace, name: sent.name ?? 'Key', prefix, apps: sent.apps ?? [], permissions: sent.permissions ?? [], createdAt: new Date().toISOString(), createdBy: 'Dana Ilić' });
      return HttpResponse.json({ value: `${prefix}_${Math.random().toString(36).slice(2, 18)}`, credential }, { status: 201 });
    },
  },
  { method: 'DELETE', ...compile('/api/v1/workspaces/{workspace}/keys/{id}'), resolve: (params) => (db.remove('keys', params.id!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'No such key.')) },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/embed-tokens'), resolve: (params) => HttpResponse.json(db.list('embedTokens', params.workspace).map(({ workspace: _w, value: _v, ...e }) => e)) },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/embed-tokens'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { name?: string; app?: string; origins?: string[] };
      const prefix = `pet_${Math.random().toString(36).slice(2, 6)}`;
      const value = `${prefix}_${Math.random().toString(36).slice(2, 18)}`;
      const { workspace: _w, value: _v, ...credential } = db.insert('embedTokens', { workspace: params.workspace, app: sent.app, name: sent.name ?? 'Embed token', prefix, origins: sent.origins ?? [], createdAt: new Date().toISOString(), createdBy: 'Dana Ilić', value });
      return HttpResponse.json({ value, credential }, { status: 201 });
    },
  },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/policy'), resolve: (params) => {
    const row = db.find('policies', params.workspace!);
    if (!row) return problem('studio.not_found', 'No such workspace.');
    return HttpResponse.json(policyView(row), { headers: { ETag: `"${String(row.version)}"` } });
  } },
  {
    method: 'PUT', ...compile('/api/v1/workspaces/{workspace}/policy'),
    resolve: async (params, _url, request) => {
      const row = db.find('policies', params.workspace!)!;
      const match = request.headers.get('If-Match')?.replace(/"/g, '');
      if (match !== undefined && match !== String(row.version)) return problem('studio.policy.version_changed', 'The policy changed since you read it.', 412);
      const sent = await body(request) as { limitCeiling?: Record<string, number>; tools?: { maxRisk?: string } };
      const bound = (row.deployment as { limitCeiling: Record<string, number> }).limitCeiling;
      const beyond = Object.entries(sent.limitCeiling ?? {}).filter(([k, v]) => typeof v === 'number' && bound[k] !== undefined && v > bound[k]!);
      if (beyond.length > 0) {
        return problem('studio.policy.exceeds_deployment', 'The policy is wider than the deployment allows.', 400, {
          errors: beyond.map(([k]) => ({ field: `limitCeiling.${k}`, code: 'exceeds_deployment', message: `The deployment allows at most ${bound[k]}.` })), details: { rule: `limitCeiling.${beyond[0]![0]}` },
        });
      }
      const version = Number(row.version) + 1;
      const updated = db.update('policies', row.id, { policy: sent, version })!;
      db.insert('policyHistory', { workspace: params.workspace, version, policy: sent, changedBy: 'Dana Ilić', changedAt: new Date().toISOString() });
      return HttpResponse.json(policyView(updated), { headers: { ETag: `"${version}"` } });
    },
  },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/policy/history'), resolve: (params) => HttpResponse.json(db.list('policyHistory', params.workspace).sort((a, b) => Number(b.version) - Number(a.version)).map(({ id: _i, workspace: _w, ...h }) => h)) },
  {
    method: 'DELETE', ...compile('/api/v1/workspaces/{workspace}'),
    resolve: (params) => {
      const ws = db.find('workspaces', params.workspace!);
      if (!ws) return problem('studio.not_found', 'There is no such workspace.');
      db.update('workspaces', ws.id, { state: 'deleting' });
      const operation = db.insert('operations', { workspace: params.workspace, kind: 'delete', done: 0, createdAt: new Date().toISOString() });
      return HttpResponse.json({ id: operation.id, workspace: params.workspace, kind: 'delete', state: 'running', steps: [], createdAt: operation.createdAt }, { status: 202 });
    },
  },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/secrets'), resolve: (params) => HttpResponse.json(db.list('secrets', params.workspace).map(({ workspace: _w, id: _i, ...x }) => x)) },
  {
    method: 'PUT', ...compile('/api/v1/workspaces/{workspace}/secrets/{name}'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { value?: string; kind?: string; description?: string };
      const now = new Date().toISOString();
      const found = db.find('secrets', params.name!, params.workspace);
      // The value is not kept by the mock: a secret is never read back.
      const row = found
        ? db.update('secrets', found.id, { version: Number(found.version) + 1, updatedAt: now, ...(sent.kind ? { kind: sent.kind } : {}) })!
        : db.insert('secrets', { id: params.name!, workspace: params.workspace, name: params.name, kind: sent.kind ?? 'api-key', version: 1, createdAt: now, createdBy: 'Dana Ilić', usedBy: [] });
      const { workspace: _w, id: _i, ...view } = row;
      return HttpResponse.json(view);
    },
  },
  {
    method: 'DELETE', ...compile('/api/v1/workspaces/{workspace}/secrets/{name}'),
    resolve: (params) => {
      const found = db.find('secrets', params.name!, params.workspace);
      if (!found) return problem('studio.not_found', 'No such secret.');
      const users = (found.usedBy as string[] | undefined) ?? [];
      if (users.length > 0) return problem('studio.catalogue.in_use', `${users.join(', ')} uses this secret.`, 409, { details: { users: users.join(', ') } });
      db.remove('secrets', found.id);
      return new Response(null, { status: 204 });
    },
  },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/guardrails/types'), resolve: () => HttpResponse.json(db.list('guardrailTypes')) },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/guardrails'), resolve: (params) => HttpResponse.json(db.list('guardrails', params.workspace).map(({ workspace: _w, ...x }) => x)) },
  {
    method: 'PUT', ...compile('/api/v1/workspaces/{workspace}/guardrails/{slug}'),
    resolve: async (params, _url, request) => {
      const sent = await body(request);
      const found = db.list('guardrails', params.workspace).find((g) => g.slug === params.slug);
      const row = found ? db.update('guardrails', found.id, sent)! : db.insert('guardrails', { workspace: params.workspace, slug: params.slug, escalateTo: [], required: false, registrationHash: 'h', ...sent });
      const { workspace: _w, ...view } = row;
      return HttpResponse.json(view);
    },
  },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/sandboxes'), resolve: (params) => HttpResponse.json(db.list('sandboxes', params.workspace).map(({ workspace: _w, ...x }) => x)) },
  {
    method: 'PUT', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { allowedDestinations?: string[] };
      const found = db.list('sandboxes', params.workspace).find((x) => x.slug === params.slug);
      const outside = (sent.allowedDestinations ?? []).length > 0;
      const changes = { ...sent, withinPolicy: !outside, outsideRules: outside ? ['No outbound network from sandboxes'] : [] };
      const row = found ? db.update('sandboxes', found.id, changes)! : db.insert('sandboxes', { workspace: params.workspace, slug: params.slug, isolation: 'container', limits: {}, allowedDestinations: [], idleLimitSeconds: 300, registrationHash: 'h', ...changes });
      const { workspace: _w, ...view } = row;
      return HttpResponse.json(view);
    },
  },
  { method: 'POST', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}:probe'), resolve: () => HttpResponse.json({ isolation: 'container', healthy: true }) },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}:run'),
    resolve: async (_params, _url, request) => {
      const { code } = await body(request) as { code?: string };
      return HttpResponse.json({ exitCode: 0, standardOutput: `ran ${String(code ?? '').length} characters\n`, standardError: '', duration: 'PT0.21S', timedOut: false });
    },
  },
  {
    method: 'GET', ...compile('/api/v1/workspaces/{workspace}/prompts'),
    resolve: (params) => HttpResponse.json(db.list('prompts', params.workspace).map(({ workspace: _w, ...x }) => {
      const latest = db.list('promptVersions').find((v) => v.prompt === x.id && v.number === x.latestVersion);
      return { ...x, ...(latest ? { latest: (({ id: _i, prompt: _p, ...v }) => v)(latest) } : {}) };
    })),
  },
  {
    method: 'GET', ...compile('/api/v1/workspaces/{workspace}/prompts/{slug}/versions/{number}'),
    resolve: (params) => {
      const prompt = db.list('prompts', params.workspace).find((x) => x.slug === params.slug);
      const version = db.list('promptVersions').find((v) => v.prompt === prompt?.id && String(v.number) === params.number);
      return version ? HttpResponse.json((({ id: _i, prompt: _p, ...v }) => v)(version)) : problem('studio.not_found', 'No such version.');
    },
  },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/prompts/{slug}/versions'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { text?: string; variables?: string[]; name?: string };
      let prompt = db.list('prompts', params.workspace).find((x) => x.slug === params.slug);
      prompt ??= db.insert('prompts', { workspace: params.workspace, slug: params.slug, name: sent.name ?? params.slug, latestVersion: 0 });
      const number = Number(prompt.latestVersion) + 1;
      db.update('prompts', prompt.id, { latestVersion: number });
      const { id: _i, prompt: _p, ...version } = db.insert('promptVersions', { prompt: prompt.id, number, text: sent.text ?? '', variables: sent.variables ?? [], createdBy: 'Dana Ilić', createdAt: new Date().toISOString() });
      return HttpResponse.json(version, { status: 201 });
    },
  },
  {
    method: 'GET', ...compile('/api/v1/workspaces/{workspace}/prompts/{slug}/diff'),
    resolve: (params, url) => {
      const prompt = db.list('prompts', params.workspace).find((x) => x.slug === params.slug);
      const textOf = (n: string | null) => String(db.list('promptVersions').find((v) => v.prompt === prompt?.id && String(v.number) === n)?.text ?? '');
      const a = textOf(url.searchParams.get('from')).split('\n');
      const b = textOf(url.searchParams.get('to')).split('\n');
      return HttpResponse.json([...a.filter((l) => !b.includes(l)).map((text) => ({ kind: 'removed', text })), ...b.map((text) => ({ kind: a.includes(text) ? 'same' : 'added', text }))]);
    },
  },
  { method: 'POST', ...compile('/api/v1/workspaces/{workspace}/prompts:draft'), resolve: async (_p, _u, request) => HttpResponse.json({ text: `You help customers. Goal: ${String((await body(request)).goal ?? '')}` }) },
  { method: 'POST', ...compile('/api/v1/workspaces/{workspace}/prompts:improve'), resolve: async (_p, _u, request) => HttpResponse.json({ text: `${String((await body(request)).text ?? '')} Be brief and kind.` }) },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/runs/{run}'), resolve: (params) => {
    const run = db.find('runs', params.run!, params.workspace);
    return run ? HttpResponse.json(runView(run)) : problem('studio.not_found', 'No such run.');
  } },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/runs/{run}/events'), resolve: (params) => {
    const run = db.find('runs', params.run!, params.workspace);
    return run ? runEvents(run) : problem('studio.not_found', 'No such run.');
  } },
  ...(['cancel', 'suspend', 'resume'] as const).map((action) => ({
    method: 'POST' as Method, ...compile(`/api/v1/workspaces/{workspace}/runs/{run}/${action}`),
    resolve: (params: Record<string, string>) => {
      const run = db.find('runs', params.run!, params.workspace);
      if (!run) return problem('studio.not_found', 'No such run.');
      const status = { cancel: 'cancelled', suspend: 'suspended', resume: 'running' }[action];
      return HttpResponse.json(runView(db.update('runs', run.id, { status, ...(action === 'cancel' ? { finishedAt: new Date().toISOString() } : {}) })!));
    },
  })),
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/inbox/{id}/answer'),
    resolve: (params) => {
      const item = db.find('inbox', params.id!, params.workspace);
      if (!item) return problem('studio.inbox.already_decided', 'Someone already answered this.', 409, { details: { person: 'Someone' } });
      db.remove('inbox', item.id);
      return new Response(null, { status: 204 });
    },
  },
  { method: 'DELETE', ...compile('/api/v1/workspaces/{workspace}/embed-tokens/{id}'), resolve: (params) => (db.remove('embedTokens', params.id!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'No such token.')) },
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/provisioning'), resolve: (params) => provisioning(params.workspace!) },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/inbox/{id}/decision'),
    resolve: (params) => {
      const item = db.find('inbox', params.id!, params.workspace);
      if (!item) return problem('studio.inbox.already_decided', 'Someone already decided this.', 409, { details: { person: 'Someone' } });
      db.remove('inbox', item.id);
      const { workspace: _w, ...view } = item;
      return HttpResponse.json(view);
    },
  },
  {
    method: 'GET', ...compile('/api/v1/workspaces/{workspace}/inbox'),
    resolve: (params) => HttpResponse.json({ items: db.list('inbox', params.workspace).map(({ workspace: _w, ...rest }) => rest) }),
  },
];

/** Routes T11.4 serves whose screens the mock still answers, as doubles for the tests and dev:mock (never against a host): their behaviours stay in
 *  `special`, with the route they had while pending. */
const servedByT11_4 = [
  'GET /api/v1/workspaces/{workspace}/audit', 'POST /api/v1/workspaces/{workspace}/audit:export', 'POST /api/v1/workspaces/{workspace}/audit:verify',
  'GET /api/v1/workspaces/{workspace}/operations/{id}', 'GET /api/v1/workspaces/{workspace}/system/health',
] as const;
for (const served of servedByT11_4) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served]!;
  const route = { method, path, servedBy: 'T11.4' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

/** Routes T11.1 serves (the run list, a run's trace, a rerun): their behaviours stay in `special` as doubles for the tests and dev:mock, with the
 *  route they had while pending. */
const servedByT11_1 = [
  'GET /api/v1/workspaces/{workspace}/runs', 'GET /api/v1/workspaces/{workspace}/runs/{run}/trace', 'POST /api/v1/workspaces/{workspace}/runs/{run}/rerun',
] as const;
for (const served of servedByT11_1) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served]!;
  const route = { method, path, servedBy: 'T11.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

/** Routes T4.2 serves (workspaces, members, invitations, the operator's): their behaviours stay as they were while pending, as doubles for the
 *  tests and dev:mock; a route without a behaviour of its own keeps the answer by its path's shape. */
const servedByT4_2 = [
  'GET /api/v1/workspaces', 'POST /api/v1/workspaces', 'GET /api/v1/workspaces/{workspace}', 'PATCH /api/v1/workspaces/{workspace}',
  'GET /api/v1/workspaces/{workspace}/members', 'PATCH /api/v1/workspaces/{workspace}/members/{member}', 'DELETE /api/v1/workspaces/{workspace}/members/{member}',
  'GET /api/v1/workspaces/{workspace}/invitations', 'POST /api/v1/workspaces/{workspace}/invitations', 'DELETE /api/v1/workspaces/{workspace}/invitations/{invitation}',
  'POST /api/v1/workspaces/{workspace}/provisioning:retry', 'GET /api/v1/admin/workspaces', 'DELETE /api/v1/admin/workspaces/{workspace}',
  'POST /api/v1/admin/workspaces/{workspace}:suspend', 'POST /api/v1/admin/workspaces/{workspace}:resume', 'GET /api/v1/admin/policy',
] as const;
for (const served of servedByT4_2) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T4.2' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

/** Routes T4.3 serves (a workspace's groups, grants on resources): doubles for the tests and dev:mock, as T4.2's are. */
const servedByT4_3 = [
  'GET /api/v1/workspaces/{workspace}/groups', 'POST /api/v1/workspaces/{workspace}/groups', 'PATCH /api/v1/workspaces/{workspace}/groups/{group}',
  'DELETE /api/v1/workspaces/{workspace}/groups/{group}', 'GET /api/v1/workspaces/{workspace}/grants', 'POST /api/v1/workspaces/{workspace}/grants',
  'DELETE /api/v1/workspaces/{workspace}/grants/{grant}',
] as const;
for (const served of servedByT4_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T4.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T5.6 serves solutions, designs and drafts; the mock keeps answering them in mock mode.
const servedByT5_6 = [
  'GET /api/v1/workspaces/{workspace}/solutions',
  'POST /api/v1/workspaces/{workspace}/solutions',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}',
  'PATCH /api/v1/workspaces/{workspace}/solutions/{solution}',
  'DELETE /api/v1/workspaces/{workspace}/solutions/{solution}',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}',
  'PATCH /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}',
  'DELETE /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft',
  'PUT /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history',
] as const;
for (const served of servedByT5_6) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T5.6' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T6.5 serves the publication and the version panel; the mock keeps answering them in mock mode.
const servedByT6_5 = [
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}:restore',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}/diff',
] as const;
for (const served of servedByT6_5) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T6.5' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T6.6 serves releases (and T13.4 their list) and test runs from the canvas; the mock keeps answering them in mock mode.
const servedByT6_6 = [
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/releases',
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/releases',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/nodes/{node}:run',
] as const;
for (const served of servedByT6_6) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T6.6' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T8.2 serves tools, the OpenAPI import, a tool's test and the tool credentials; the mock keeps answering them in mock mode.
const servedByT8_2 = [
  'GET /api/v1/workspaces/{workspace}/tools',
  'POST /api/v1/workspaces/{workspace}/tools',
  'POST /api/v1/workspaces/{workspace}/tools:from-openapi',
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:test',
  'GET /api/v1/workspaces/{workspace}/tool-credentials',
] as const;
for (const served of servedByT8_2) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T8.2' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T8.4 serves skills; the mock keeps answering the routes the catalogue's screens call in mock mode.
const servedByT8_4 = [
  'GET /api/v1/workspaces/{workspace}/skills',
  'POST /api/v1/workspaces/{workspace}/skills:import',
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/versions',
] as const;
for (const served of servedByT8_4) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T8.4' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T8.3 serves the MCP servers, their refresh and the acceptance of their tools; the mock keeps answering them in mock mode.
const servedByT8_3 = [
  'GET /api/v1/workspaces/{workspace}/mcp-servers',
  'POST /api/v1/workspaces/{workspace}/mcp-servers',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools',
] as const;
for (const served of servedByT8_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T8.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T9.3 serves apps and their live versions; the mock keeps answering them in mock mode.
const servedByT9_3 = [
  'GET /api/v1/workspaces/{workspace}/apps',
  'POST /api/v1/workspaces/{workspace}/apps',
  'GET /api/v1/workspaces/{workspace}/apps/{app}',
  'PATCH /api/v1/workspaces/{workspace}/apps/{app}',
  'DELETE /api/v1/workspaces/{workspace}/apps/{app}',
  'PUT /api/v1/workspaces/{workspace}/apps/{app}/live',
  'GET /api/v1/workspaces/{workspace}/apps/{app}/live/history',
  'POST /api/v1/workspaces/{workspace}/policy:preview',
] as const;
for (const served of servedByT9_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T9.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T9.4 serves schedules, webhooks and outbound webhooks; the mock keeps answering them in mock mode, as it did while they were pending.
const servedByT9_4 = [
  'GET /api/v1/workspaces/{workspace}/apps/{app}/schedules',
  'POST /api/v1/workspaces/{workspace}/apps/{app}/schedules',
  'GET /api/v1/workspaces/{workspace}/apps/{app}/webhook',
  'GET /api/v1/workspaces/{workspace}/webhook-subscriptions',
  'POST /api/v1/workspaces/{workspace}/webhook-subscriptions',
] as const;
for (const served of servedByT9_4) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T9.4' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T9.1 serves the chat routes; the mock keeps answering them in mock mode, as it did while they were pending.
const servedByT9_1 = [
  'GET /api/v1/workspaces/{workspace}/apps/{app}/sessions',
  'GET /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages',
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages',
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}:cancel',
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/feedback',
  'POST /api/v1/workspaces/{workspace}/apps/{app}/attachments',
] as const;
for (const served of servedByT9_1) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T9.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T9.2 serves the public routes of shared and embedded apps; the mock keeps answering the ones the embedded page calls in mock mode.
const servedByT9_2 = [
  'GET /api/v1/public/apps/{token}',
  'POST /api/v1/public/apps/{token}/messages',
  'POST /api/v1/public/apps/{token}/attachments',
] as const;
for (const served of servedByT9_2) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T9.2' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T9.6 serves the channels; the mock keeps answering their list in mock mode, by its path's shape, as it did while it was pending.
const servedByT9_6 = ['GET /api/v1/workspaces/{workspace}/channels'] as const;
for (const served of servedByT9_6) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T9.6' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T11.6 serves the retention; the mock keeps answering it in mock mode, from its seeded row.
const servedByT11_6 = ['GET /api/v1/workspaces/{workspace}/retention', 'PUT /api/v1/workspaces/{workspace}/retention'] as const;
for (const served of servedByT11_6) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T11.6' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T10.3 serves a context layer's trials: a sample through its draft and a question through its retrieval templates; the mock keeps answering them in
// mock mode, as it did while the sample was pending.
const servedByT10_3 = [
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample',
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:try-retrieval',
] as const;
for (const served of servedByT10_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T10.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T10.4 serves a context layer's activation; the mock keeps answering it in mock mode, as the server does: a preview of every document unless
// confirmed, else the version made current.
const servedByT10_4 = ['POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate'] as const;
for (const served of servedByT10_4) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T10.4' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T10.1 serves the context bindings and their check; the mock keeps answering them in mock mode, from its seeded row.
const servedByT10_1 = [
  'GET /api/v1/workspaces/{workspace}/context-bindings', 'POST /api/v1/workspaces/{workspace}/context-bindings',
  'POST /api/v1/workspaces/{workspace}/context-bindings/{binding}:check',
] as const;
for (const served of servedByT10_1) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T10.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T12.1 serves a solution's export and import; the mock keeps answering them in mock mode with its own small package, as it did while they were
// pending.
const servedByT12_1 = ['POST /api/v1/workspaces/{workspace}/solutions/{solution}:export', 'POST /api/v1/workspaces/{workspace}/solutions:import'] as const;
for (const served of servedByT12_1) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T12.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T12.2 serves the gallery and a solution's creation from a template; the mock keeps answering them in mock mode from its seed, as it did while
// they were pending.
const servedByT12_2 = ['GET /api/v1/workspaces/{workspace}/gallery', 'POST /api/v1/workspaces/{workspace}/solutions:from-template'] as const;
for (const served of servedByT12_2) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T12.2' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T11.2 serves the inbox's stream; the mock keeps answering it in mock mode with an open stream that sends nothing.
const servedByT11_2 = ['GET /api/v1/workspaces/{workspace}/inbox/events'] as const;
for (const served of servedByT11_2) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T11.2' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T11.5 serves evaluation; the mock keeps answering its sets, runs and comparison in mock mode, from its seeded rows.
const servedByT11_5 = [
  'GET /api/v1/workspaces/{workspace}/evaluation-sets',
  'POST /api/v1/workspaces/{workspace}/evaluation-sets',
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs',
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs',
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}',
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/comparison',
] as const;
for (const served of servedByT11_5) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T11.5' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T11.3 serves usage and cost; the mock keeps answering them in mock mode.
const servedByT11_3 = [
  'GET /api/v1/workspaces/{workspace}/usage',
  'GET /api/v1/workspaces/{workspace}/usage/sums',
  'GET /api/v1/admin/usage',
] as const;
for (const served of servedByT11_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T11.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T5.3 serves the node catalogue and the capabilities; the mock keeps answering them in mock mode, from tests/fixtures/canvas.
const servedByT5_3 = ['GET /api/v1/workspaces/{workspace}/catalog/nodes', 'GET /api/v1/workspaces/{workspace}/catalog/capabilities'] as const;
for (const served of servedByT5_3) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T5.3' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// T8.1 serves the models and the playground; the mock keeps answering them in mock mode (the routes' list by its path's shape).
const servedByT8_1 = [
  'GET /api/v1/workspaces/{workspace}/models/settings',
  'PUT /api/v1/workspaces/{workspace}/models/settings',
  'GET /api/v1/workspaces/{workspace}/models/catalogue',
  'GET /api/v1/workspaces/{workspace}/models/routes',
  'POST /api/v1/workspaces/{workspace}/models/connections/{name}:check',
  'POST /api/v1/workspaces/{workspace}/playground/completions',
] as const;
for (const served of servedByT8_1) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T8.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

/** The identity routes T4.1 serves: their behaviours stay in `identity` as doubles for the tests and dev:mock, for every key that is no
 *  longer a pending route. */
const pendingKeys = new Set(pendingRoutes.map((r) => `${r.method} ${r.path}`));
for (const [key, resolver] of Object.entries(identity)) {
  if (pendingKeys.has(key) || resolver === undefined) continue;
  const [method, path] = key.split(' ') as [Method, string];
  const route = { method, path, servedBy: 'T4.1' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

function double(method: string, url: URL, request: Request): Response | Promise<Response> | undefined {
  for (const d of doubles) {
    if (d.method !== method) continue;
    const m = d.pattern.exec(url.pathname);
    if (m) return d.resolve(Object.fromEntries(d.names.map((n, i) => [n, decodeURIComponent(m[i + 1]!)])), url, request);
  }
  return undefined;
}

/** A pending route the mock server has no behaviour for: refused, naming the package that will serve it. */
export function noBehaviour(route: PendingRoute): Response {
  return problem('studio.plane.unsupported', `The mock server does not answer ${route.method} ${route.path} yet; ${route.servedBy} serves it.`, 501);
}

/** The answer by the path's shape: a list, an item, a create, a change, a delete. */
async function generic(request: Request, params: Record<string, string>, url: URL, route: PendingRoute): Promise<Response> {
  const collection = collectionOf(route.path);
  const last = route.path.split('/').pop() ?? '';
  const workspace = params.workspace;
  const where = Object.fromEntries(Object.entries(parents).filter(([p]) => params[p] !== undefined).map(([p, field]) => {
    const parent = db.find(`${p}s`, params[p]!, workspace);
    return [field, parent?.id ?? params[p]!];
  }));
  const isItem = last.startsWith('{') && !last.includes(':');
  if (last.includes(':')) {
    return noBehaviour(route);
  }
  if (!isItem) {
    if (route.method === 'GET') return page(db.list(collection, workspace, where), url);
    if (route.method === 'POST') {
      const sent = await body(request);
      const now = new Date().toISOString();
      const created = db.insert(collection, { ...sent, ...where, workspace, slug: String(sent.slug ?? sent.name ?? '').toLowerCase().replace(/[^a-z0-9]+/g, '-'), createdAt: now, updatedAt: now });
      return HttpResponse.json(created, { status: 201, headers: { Location: `${url.pathname}/${created.id}` } });
    }
  } else {
    const id = params[last.slice(1, -1)]!;
    const row = db.find(collection, id, workspace);
    if (!row) return problem('studio.not_found', 'It does not exist, or you may not see it.');
    if (route.method === 'GET') return HttpResponse.json(row);
    if (route.method === 'PATCH') return HttpResponse.json(db.update(collection, row.id, { ...(await body(request)), updatedAt: new Date().toISOString() }));
    if (route.method === 'DELETE') {
      db.remove(collection, row.id);
      return new Response(null, { status: 204 });
    }
  }
  return noBehaviour(route);
}

/** In dev:mock, the routes Studio serves get an empty answer of the right kind, until their screens' packages give them a mock. */
function described(request: Request): Response | undefined {
  const { pathname } = new URL(request.url);
  if (!pathname.startsWith('/api/v1/')) return undefined;
  if (request.method === 'GET') return HttpResponse.json({ items: [] });
  return problem('studio.plane.unsupported', 'The mock server does not answer this route yet.', 501);
}

function failure(url: URL, options: MockOptions): Response | undefined {
  const page = options.pageQuery ? new URLSearchParams(options.pageQuery()) : undefined;
  const code = url.searchParams.get('mock-fail') ?? page?.get('mock-fail');
  return code ? problem(code, `A failure asked for by mock-fail: ${code}.`) : undefined;
}

/** The context component's own API as Studio forwards it (L06, section 7.2): the paths the Context area uses, over the seeded rows. */
async function forwarded(request: Request, binding: string, path: string, url: URL): Promise<Response | undefined> {
  const b = db.find('context-bindings', binding);
  if (!b) return problem('studio.not_found', 'No such binding.');
  if (b.state === 'unreachable') return problem('studio.context.unavailable', 'The context component did not answer.', 503, { retryable: true });
  const m = (pattern: RegExp) => pattern.exec(path);
  const strip = ({ workspace: _w, ...r }: Row) => r;
  let g: RegExpExecArray | null;
  if (request.method === 'GET' && path === '/rag/v1/datasets') return HttpResponse.json({ items: db.list('ragDatasets').map(strip), nextCursor: null, total: db.list('ragDatasets').length });
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/documents$/))) {
    const items = db.list('ragDocuments').filter((d) => d.datasetId === g![1]);
    return HttpResponse.json({ items, nextCursor: null, total: items.length });
  }
  if (request.method === 'POST' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/documents$/))) {
    const form = await request.formData().catch(() => null);
    const file = form?.get('file');
    const name = file instanceof Blob ? ((file as File).name || 'file') : 'file';
    const doc = db.insert('ragDocuments', { datasetId: g[1], name, mediaType: (file as Blob | null)?.type ?? 'application/octet-stream', sizeBytes: (file as Blob | null)?.size ?? 0, status: 'queued', enabled: true, activeGeneration: 0, stats: { pages: 0, chunks: 0, tokens: 0 }, uploadedBy: 'Dana Ilić', createdAt: new Date().toISOString(), updatedAt: new Date().toISOString() });
    return HttpResponse.json([doc], { status: 201 });
  }
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/events$/))) return openStreamResponse();
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/documents\/([^/]+)$/))) {
    const doc = db.find('ragDocuments', g[2]!);
    return doc ? HttpResponse.json(doc) : problem('studio.not_found', 'No such document.');
  }
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/documents\/([^/]+)\/chunks$/))) {
    const items = db.list('ragChunks').filter((c) => c.document === g![2]).map(({ document: _d, ...c }) => c);
    return HttpResponse.json({ items, nextCursor: null, total: items.length });
  }
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/datasets\/([^/]+)\/artifacts$/))) {
    const items = db.list('ragArtifacts').filter((a) => a.datasetId === g![1]).map(({ datasetId: _d, ...a }) => a);
    return HttpResponse.json({ items, nextCursor: null, total: items.length });
  }
  if (request.method === 'GET' && m(/^\/rag\/v1\/datasets\/([^/]+)\/artifacts\/graph$/)) {
    return HttpResponse.json({ nodes: [{ id: 'n1', name: 'Refund', type: 'concept', description: '', sources: 2 }, { id: 'n2', name: 'Damage', type: 'concept', description: '', sources: 1 }, { id: 'n3', name: 'Delivery', type: 'concept', description: '', sources: 1 }], edges: [{ from: 'n2', to: 'n1', relation: 'leads to', weight: 1 }] });
  }
  if (request.method === 'GET' && path === '/rag/v1/memories') return HttpResponse.json(db.list('ragMemories'));
  if (request.method === 'GET' && (g = m(/^\/rag\/v1\/memories\/([^/]+)\/items$/))) {
    const items = db.list('ragMemoryItems').filter((i) => i.memory === g![1]).map(({ memory: _m, ...i }) => i);
    return HttpResponse.json({ items, nextCursor: null, total: items.length });
  }
  if (request.method === 'GET' && path === '/rag/v1/data-sources') return HttpResponse.json(db.list('ragSources'));
  if (request.method === 'POST' && path === '/rag/v1/retrieval') {
    const sent = await body(request) as { question?: string };
    const chunks = db.list('ragChunks').map((c, i) => ({ id: c.id, kind: 'text', text: c.text, highlightedText: null, document: c.document, documentName: db.find('ragDocuments', String(c.document))?.name ?? '', dataset: 'ds_policies', pages: c.pages, positions: [], imageRef: null, headingPath: c.headingPath, metadata: {}, sourceUrl: null, relevance: 0.9 - i * 0.2, keywordSimilarity: 0.5, semanticSimilarity: 0.8 - i * 0.1, featureBoost: 0 }));
    return HttpResponse.json({ chunks, documents: [], total: chunks.length, trace: { query: String(sent.question ?? ''), steps: [{ id: 'keyword', order: 1, durationMs: 4, candidates: 2, notes: [] }, { id: 'semantic', order: 2, durationMs: 11, candidates: 2, notes: [] }, { id: 'fusion', order: 3, durationMs: 1, candidates: 2, notes: ['weighted, keyword 0.3'] }] }, embeddingModel: 'text-embedding-3-small' });
  }
  if (request.method === 'POST' && path === '/rag/v1/retrieval/comparison') {
    return HttpResponse.json({ chunks: [{ chunk: 'ch_1', text: 'Refunds are issued within 14 days of the return arriving.', documentName: 'Refund policy.pdf', firstRank: 1, secondRank: 2, delta: -1 }, { chunk: 'ch_2', text: 'Damaged items are refunded in full, including delivery.', documentName: 'Refund policy.pdf', firstRank: 2, secondRank: 1, delta: 1 }] });
  }
  void url;
  return problem('studio.not_found', 'The forwarded route is not on the allow-list.');
}

export function createHandlers(options: MockOptions = {}): HttpHandler[] {
  return [
    http.all('*', async ({ request }) => {
      const url = new URL(request.url);
      const context = /^\/api\/v1\/workspaces\/[^/]+\/context\/([^/]+)(\/rag\/v1\/.*)$/.exec(url.pathname);
      if (context) return forwarded(request, decodeURIComponent(context[1]!), context[2]!, url);
      const found = match(request.method, url.pathname);
      const doubled = !found && options.doubles ? double(request.method, url, request) : undefined;
      if (!found && !doubled && !(options.described && url.pathname.startsWith('/api/'))) return undefined;
      if (options.latency) {
        const [min, max] = options.latency;
        await new Promise((r) => setTimeout(r, min + Math.random() * (max - min)));
      }
      const failed = failure(url, options);
      if (failed) return failed;
      if (doubled) return doubled;
      if (!found) return described(request);
      const { route, params } = found;
      const resolve = special[`${route.method} ${route.path}`] ?? generic;
      return resolve(request, params, url, route);
    }),
  ];
}
