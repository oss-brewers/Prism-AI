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
/** The one-time code that sets up the first administrator; unconfirmed@ has not confirmed its address; a token "expired" is refused. */
export const mockBootstrapCode = 'ABCD-1234';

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
  'GET /api/v1/auth/options': () => HttpResponse.json({
    tenancy: 'multi', password: true, passkeys: true, providers: [{ id: 'entra', name: 'Contoso Entra ID' }], registration: 'open',
  }),
  'POST /api/v1/auth/sign-in': async (request) => {
    const { email, password } = await body(request) as { email?: string; password?: string };
    if (email === 'throttled@example.test') return problem('studio.rate_limited', 'Too many attempts.', 429);
    if (password !== mockPassword) return problem('studio.auth.sign_in_failed', 'The email or password is not right.');
    if (email === 'mfa@example.test') return HttpResponse.json({ mfaRequired: true, methods: ['totp', 'passkey', 'recovery'] });
    if (email === 'unconfirmed@example.test') return problem('studio.auth.email_unconfirmed', 'Confirm your email address first.', 403);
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
  'POST /api/v1/auth/bootstrap': async (request) => {
    const sent = await body(request) as { code?: string; email?: string; password?: string; displayName?: string };
    if (sent.code !== mockBootstrapCode) return problem('studio.auth.bootstrap_code_invalid', 'The bootstrap code is wrong.', 401);
    if ((sent.password ?? '').length < 12) {
      return problem('studio.validation', 'Use at least 12 characters.', 422, { errors: [{ field: 'password', code: 'invalid', message: 'Use at least 12 characters.' }] });
    }
    return new Response(null, { status: 201, headers: { Location: '/api/v1/me' } });
  },
  'POST /api/v1/auth/register': async (request) => {
    const sent = await body(request) as { email?: string; password?: string; displayName?: string };
    if (!(sent.displayName ?? '').trim()) {
      return problem('studio.validation', 'Enter a name.', 422, { errors: [{ field: 'displayName', code: 'invalid', message: 'Enter a name of 1 to 200 characters.' }] });
    }
    return new Response(null, { status: 202 });
  },
  'POST /api/v1/auth/email/confirm': async (request) => {
    const { token } = await body(request) as { token?: string };
    return token && token !== 'expired' ? new Response(null, { status: 204 }) : problem('studio.auth.token_invalid', 'The link is not valid any more.', 422);
  },
  'POST /api/v1/auth/email/resend': () => new Response(null, { status: 202 }),
  'POST /api/v1/auth/password/reset': async (request) => {
    const { token, newPassword } = await body(request) as { token?: string; newPassword?: string };
    if (!token || token === 'expired') return problem('studio.auth.token_invalid', 'The link is not valid any more.', 422);
    if ((newPassword ?? '').length < 12) {
      return problem('studio.validation', 'Use at least 12 characters.', 422, { errors: [{ field: 'newPassword', code: 'invalid', message: 'Use at least 12 characters.' }] });
    }
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/invitations:accept': async (request) => {
    const { token } = await body(request) as { token?: string };
    if (!token || token === 'expired') return problem('studio.invitation.invalid', 'This invitation has expired, was revoked or was already used.', 422);
    if (token === 'elsewhere') return problem('studio.auth.forbidden', 'This invitation was sent to another address.', 403);
    const row = db.list('me')[0]!;
    const joined = { id: 'wsp_research', slug: 'research', name: 'Research', role: 'builder' };
    if (!(row.workspaces as { slug: string }[]).some((w) => w.slug === joined.slug)) {
      db.update('me', row.id, { workspaces: [...(row.workspaces as unknown[]), joined] });
      db.insert('workspaces', { id: joined.id, slug: joined.slug, name: joined.name, state: 'active', role: joined.role });
    }
    return HttpResponse.json({ ...joined, state: 'active' });
  },
  'POST /api/v1/me/password': async (request) => {
    const { currentPassword, newPassword } = await body(request) as { currentPassword?: string; newPassword?: string };
    if (currentPassword !== mockPassword) {
      return problem('studio.user.password_mismatch', 'The current password is wrong.', 422, { errors: [{ field: 'currentPassword', code: 'invalid', message: 'The current password is wrong.' }] });
    }
    if ((newPassword ?? '').length < 12) {
      return problem('studio.validation', 'Use at least 12 characters.', 422, { errors: [{ field: 'newPassword', code: 'invalid', message: 'Use at least 12 characters.' }] });
    }
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/me/mfa/recovery-codes': () => (mfaOf().enrolled
    ? HttpResponse.json({ codes: ['zyxw-vuts', 'rqpo-nmlk', 'jihg-fedc', 'baz9-y8x7', 'w6v5-u4t3', 's2r1-q0po', 'nmlk-jihg', 'fedc-baz9', 'y8x7-w6v5', 'u4t3-s2r1'] })
    : problem('studio.mfa.not_enrolled', 'There is no second factor.', 409)),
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
  const policy = row.policy as { tools?: { maxRisk?: string }; limitCeiling?: Record<string, number>; access?: { requireSecondFactor?: boolean } };
  const deployment = row.deployment as { maxRisk: string; limitCeiling: Record<string, number>; requireSecondFactor?: boolean } & Record<string, unknown>;
  const order = ['ReadOnly', 'StateChanging', 'Destructive'];
  const lower = (a?: string, b?: string) => (a && b ? order[Math.min(order.indexOf(a), order.indexOf(b))] : a ?? b);
  const ceiling = Object.fromEntries(Object.keys({ ...deployment.limitCeiling, ...policy.limitCeiling }).map((k) => [k, Math.min(deployment.limitCeiling[k] ?? Infinity, policy.limitCeiling?.[k] ?? Infinity)]));
  return {
    version: row.version, policy, deployment,
    // A second factor is asked where the deployment or the workspace asks it (PolicyCombiner).
    effective: {
      ...deployment, version: row.version, maxRisk: lower(deployment.maxRisk, policy.tools?.maxRisk), limitCeiling: ceiling,
      requireSecondFactor: deployment.requireSecondFactor === true || policy.access?.requireSecondFactor === true,
    },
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
    const { draftHash, notes, setLive } = await body(request) as { draftHash?: string; notes?: string; setLive?: string[] };
    if (draftHash !== row.documentHash) return problem('studio.design.draft_changed', 'Someone saved this draft since you opened it.', 409);
    // The apps to set live on the version (setLive), each checked before anything is published: the version and every app's switch are one
    // change, or nothing is.
    const named = [...new Set((Array.isArray(setLive) ? setLive : []).map((n) => String(n).trim()))];
    const setLiveField = (message: string, code: string) => problem('studio.validation', message, 400, { errors: [{ field: 'setLive', code, message }] });
    if (named.length > 50 || named.some((n) => n === '' || n.length > 100)) return setLiveField('setLive names at most 50 apps of the design, each by its identifier or slug.', 'invalid');
    const apps: Row[] = [];
    for (const name of named) {
      const app = db.find('apps', name, p.workspace);
      if (!app) return problem('studio.not_found', 'There is no such app.', 404, { details: { app: name } });
      if ((app.design as { id?: string } | undefined)?.id !== row.id) return setLiveField(`The app '${String(app.slug)}' serves another design than the one published.`, 'other_design');
      if (!apps.includes(app)) apps.push(app);
    }
    const now = new Date().toISOString();
    // A draft that equals the latest version makes no new one: the apps named are set live on that version.
    const latest = db.list('versions').find((v) => v.design === row.id && Number(v.number) === Number(row.latestVersion));
    const unchanged = latest !== undefined && latest.documentHash === draftHash;
    const number = unchanged ? Number(latest.number) : Number(row.latestVersion ?? 0) + 1;
    // An app whose live version evaluation sets gate takes no version that none of their runs has passed; the mock keeps no run by version.
    const gated = apps.find((a) => Array.isArray(a.evaluationGates) && a.evaluationGates.length > 0);
    if (gated) {
      const set = String((gated.evaluationGates as unknown[])[0]);
      return problem('studio.app.gate_failed', `The evaluation set ${set} has no run against version ${number}.`, 409, { details: { app: String(gated.slug), set, version: String(number), result: 'missing' } });
    }
    // A workspace that asks a second person (policy.publishing.secondApprover): the publication waits, and its apps travel with it.
    const publishing = (db.find('policies', String(p.workspace))?.policy as { publishing?: { secondApprover?: boolean } } | undefined)?.publishing;
    if (publishing?.secondApprover === true) {
      return HttpResponse.json({
        id: crypto.randomUUID(), kind: 'publication', solution: p.solution, design: p.design, requestedBy: person().id, requestedAt: now,
        request: { draftHash, ...(notes ? { notes } : {}), ...(apps.length > 0 ? { setLive: apps.map((a) => a.slug) } : {}) }, canDecide: false,
      }, { status: 202 });
    }
    const version = unchanged ? latest : db.insert('versions', { design: row.id, number, documentHash: draftHash, publishedAt: now, publishedBy: person(), document: row.document, ...(notes ? { notes } : {}) });
    if (!unchanged) db.update('designs', row.id, { latestVersion: number, updatedAt: now });
    const live = [...apps].sort((a, b) => String(a.slug).localeCompare(String(b.slug))).map((a) => {
      const from = a.liveVersion;
      db.update('apps', a.id, { liveVersion: number, updatedAt: now });
      db.insert('liveHistory', { app: a.id, version: number, ...(from !== undefined && from !== null ? { from } : {}), at: now, by: person(), ...(notes ? { reason: notes } : {}) });
      return { id: a.id, app: a.slug, version: number, ...(from !== undefined && from !== null ? { from } : {}) };
    });
    const { document: _d, design: _g, workspace: _w, ...view } = version;
    return HttpResponse.json({
      version: view, unchanged, entry: { kind: String(row.kind), name: String(row.slug), version: String(number) }, artefacts: [], pins: {}, warnings: [], liveIn: [],
      ...(apps.length > 0 ? { live } : {}),
    }, { status: unchanged ? 200 : 201 });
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
  ...designManagementRoutes(),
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

/** A design's management beyond its draft (design 12, sections 6.3, 6.4, 6.10 and 6.12): the difference of two versions, the draft's history
 *  and its events, a flow's export as a Prism AI Workflow document, the workspace's own templates of the gallery, and a new context binding. */
function designManagementRoutes(): Partial<Record<`${Method} ${string}`, Resolver>> {
  type Doc = { nodes?: { id: string; type?: string; name?: string; config?: Record<string, unknown> }[]; edges?: { from: string; to: string; port?: string }[] };
  const versionDoc = (design: Row, number: string) => db.list('versions').find((v) => v.design === design.id && String(v.number) === number)?.document as Doc | undefined;
  const edgeId = (e: { from: string; to: string; port?: string }) => `${e.from}:${e.port ?? 'default'}->${e.to}`;
  return {
    'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}/diff': (_r, p, url) => {
      const row = db.find('designs', p.design!, p.workspace);
      const against = url.searchParams.get('against') ?? 'draft';
      const from = row ? versionDoc(row, p.number!) : undefined;
      const to = !row ? undefined : against === 'draft' ? row.document as Doc : versionDoc(row, against);
      if (!from || !to) return problem('studio.not_found', 'The design has no such version.');
      const before = new Map((from.nodes ?? []).map((n) => [n.id, n]));
      const after = new Map((to.nodes ?? []).map((n) => [n.id, n]));
      const nodes = [
        ...[...after.keys()].filter((id) => !before.has(id)).map((id) => ({ id, change: 'added', within: '', patch: [] })),
        ...[...before.keys()].filter((id) => !after.has(id)).map((id) => ({ id, change: 'removed', within: '', patch: [] })),
        ...[...after.entries()].filter(([id]) => before.has(id)).flatMap(([id, n]) => {
          const old = before.get(id)!;
          const keys = [...new Set([...Object.keys(old.config ?? {}), ...Object.keys(n.config ?? {})])].filter((k) => JSON.stringify(old.config?.[k]) !== JSON.stringify(n.config?.[k]));
          if (keys.length === 0 && old.name === n.name && old.type === n.type) return [];
          return [{ id, change: 'changed', within: '', ...(old.name !== n.name ? { renamedFrom: old.name ?? null } : {}), ...(old.type !== n.type ? { typeFrom: old.type ?? null } : {}),
            patch: keys.map((k) => ({ op: 'replace', path: `/${k}`, value: n.config?.[k] })) }];
        }),
      ];
      const fromEdges = new Set((from.edges ?? []).map(edgeId));
      const toEdges = new Set((to.edges ?? []).map(edgeId));
      const edges = [...[...toEdges].filter((e) => !fromEdges.has(e)).map((id) => ({ id, change: 'added', within: '', patch: [] })),
        ...[...fromEdges].filter((e) => !toEdges.has(e)).map((id) => ({ id, change: 'removed', within: '', patch: [] }))];
      return HttpResponse.json({ nodes, edges });
    },
    'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history': (_r, p) => {
      const row = db.find('designs', p.design!, p.workspace);
      if (!row) return problem('studio.not_found', 'No such design.');
      const items = db.list('draftHistory').filter((h) => h.design === row.id).sort((a, b) => Number(b.revision) - Number(a.revision))
        .map((h) => ({ revision: h.revision, documentHash: h.documentHash, updatedAt: h.savedAt, updatedBy: h.savedBy }));
      return HttpResponse.json({ items });
    },
    // One save with its document, as the canvas opens it to compare and restore; a save the history does not keep is not found.
    'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history/{revision}': (_r, p) => {
      const row = db.find('designs', p.design!, p.workspace);
      const save = row ? db.list('draftHistory').find((h) => h.design === row.id && String(h.revision) === p.revision) : undefined;
      if (!row || !save) return problem('studio.not_found', row ? "The draft's history has no such save." : 'No such design.');
      return HttpResponse.json({
        revision: save.revision, documentHash: save.documentHash, updatedAt: save.savedAt, updatedBy: save.savedBy, kind: row.kind,
        document: save.document ?? emptyDocument(String(row.kind)),
      });
    },
    'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/events': () => openStreamResponse(),
    'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:export-workflow': async (request, p) => {
      const row = db.find('designs', p.design!, p.workspace);
      if (!row) return problem('studio.not_found', 'No such design.');
      const { version } = await body(request) as { version?: number };
      const document = version === undefined ? row.document as Doc : versionDoc(row, String(version));
      if (!document) return problem('studio.not_found', 'The design has no such version.');
      const written = version === undefined ? `0.0.0-draft.${String(row.documentHash)}` : `${version}.0.0`;
      // The mock's rule: a code step is what the format lacks, and only a flow is a workflow.
      const blockers = row.kind !== 'flow' ? [{ node: null, reason: 'Only a flow is written as a Prism AI Workflow document.' }]
        : (document.nodes ?? []).filter((n) => n.type === 'code').map((n) => ({ node: n.id, reason: 'Prism AI Workflow has no step that runs code.' }));
      if (blockers.length > 0) return HttpResponse.json({ exportable: false, version: written, blockers });
      return HttpResponse.json({ exportable: true, version: written, blockers: [], fileName: `${String(row.slug)}.workflow.json`,
        document: { format: 'prism.workflow/1.0', name: row.slug, version: written, steps: (document.nodes ?? []).map((n) => ({ id: n.id, type: n.type })) } });
    },
    'POST /api/v1/workspaces/{workspace}/gallery': async (request) => {
      const { blob, category } = await body(request) as { blob?: string; category?: string };
      let parsed: { solution?: { name?: string; description?: string }; designs?: Row[] } = {};
      try {
        parsed = JSON.parse(decodeURIComponent(escape(atob(blob ?? '')))) as typeof parsed;
      } catch {
        return problem('studio.design.unreadable', 'A template is the package of one solution with at least one design.', 422);
      }
      const entry = parsed.designs?.[0];
      if (!parsed.solution?.name || !entry) return problem('studio.design.unreadable', 'A template is the package of one solution with at least one design.', 422);
      const id = slugOf(parsed.solution.name);
      if (db.find('gallery', id)) return invalid('id', `The gallery has a template '${id}' already.`);
      const template = db.insert('gallery', { id, name: parsed.solution.name, kind: entry.kind, description: parsed.solution.description ?? '', document: entry.document ?? emptyDocument(String(entry.kind)), category: category ?? 'general', source: 'workspace' });
      return HttpResponse.json(template, { status: 201 });
    },
    'DELETE /api/v1/workspaces/{workspace}/gallery/{template}': (_r, p) => {
      const template = db.find('gallery', p.template!);
      if (!template) return problem('studio.not_found', `There is no template '${p.template}'.`);
      if (template.source !== 'workspace') return problem('studio.auth.forbidden', `The template '${p.template}' is the deployment's: only the workspace's own templates are removed here.`);
      db.remove('gallery', template.id);
      return new Response(null, { status: 204 });
    },
    'POST /api/v1/workspaces/{workspace}/context-bindings': async (request, p) => {
      const sent = await body(request) as { id?: string; name?: string; mode?: string; url?: string; credentialSecret?: string };
      if (!sent.id || !/^[a-z][a-z0-9-]{0,62}$/.test(sent.id)) return invalid('id', "A binding's id is a lower-case letter, then lower-case letters, digits and hyphens, at most 63 characters.");
      if (!sent.name || sent.name.length > 100) return invalid('name', 'A binding has a name of 1 to 100 characters.');
      if (sent.mode !== 'http' && sent.mode !== 'inprocess') return invalid('mode', "A binding's mode is http or inprocess.");
      if (sent.mode === 'http') {
        if (!/^https?:\/\/[^/?#@]+(\/[^?#]*)?$/.test(sent.url ?? '')) return invalid('url', 'A binding over HTTP has an absolute http or https address, with no user, query or fragment.');
        // The mock operator's list: addresses under .internal.
        if (!new URL(sent.url!).hostname.endsWith('.internal')) {
          return problem('studio.auth.forbidden', "The address is not on the operator's list of Prism-RAG addresses.", 403, { errors: [{ field: 'url', code: 'not_allowed', message: "The address is not on the operator's list of Prism-RAG addresses." }] });
        }
      }
      if (db.find('context-bindings', sent.id, p.workspace)) return problem('studio.catalogue.in_use', `The workspace has a context binding '${sent.id}' already.`, 409);
      const { workspace: _w, ...view } = db.insert('context-bindings', {
        id: sent.id, workspace: p.workspace, name: sent.name, mode: sent.mode, state: 'unknown',
        ...(sent.mode === 'http' ? { url: sent.url, ...(sent.credentialSecret ? { credentialSecret: sent.credentialSecret } : {}) } : {}),
      });
      return HttpResponse.json(view, { status: 201 });
    },
    // A binding changed as ContextBindingService.UpdateAsync changes it: what is left out stays, an empty credential takes it away, an
    // in-process binding takes a name only, and a new address or credential forgets what the last check found.
    'PATCH /api/v1/workspaces/{workspace}/context-bindings/{binding}': async (request, p) => {
      const sent = await body(request) as { name?: string | null; url?: string | null; credentialSecret?: string | null };
      if (sent.name == null && sent.url == null && sent.credentialSecret == null) return invalid('name', 'Send a name, url or credentialSecret.');
      if (sent.name != null && (sent.name.length === 0 || sent.name.length > 100)) return invalid('name', 'A binding has a name of 1 to 100 characters.');
      const row = db.find('context-bindings', p.binding!, p.workspace);
      if (!row) return problem('studio.not_found', `The workspace has no context binding '${p.binding}'.`);
      const changes: Record<string, unknown> = { ...(sent.name != null ? { name: sent.name } : {}) };
      if (row.mode === 'inprocess') {
        if (sent.url != null || sent.credentialSecret) return invalid(sent.url != null ? 'url' : 'credentialSecret', 'An in-process binding has no address and no credential.');
      } else {
        if (sent.url != null) {
          if (!/^https?:\/\/[^/?#@]+(\/[^?#]*)?$/.test(sent.url)) return invalid('url', 'A binding over HTTP has an absolute http or https address, with no user, query or fragment.');
          if (!new URL(sent.url).hostname.endsWith('.internal')) {
            return problem('studio.auth.forbidden', "The address is not on the operator's list of Prism-RAG addresses.", 403, { errors: [{ field: 'url', code: 'not_allowed', message: "The address is not on the operator's list of Prism-RAG addresses." }] });
          }
          changes.url = sent.url;
        }
        if (sent.credentialSecret != null) {
          if (sent.credentialSecret !== '' && !/^[a-z][a-z0-9-]{0,62}$/.test(sent.credentialSecret)) return invalid('credentialSecret', 'A credential is named by a secret of the workspace, not given as a value.');
          changes.credentialSecret = sent.credentialSecret === '' ? undefined : sent.credentialSecret;
        }
      }
      const reaches = ('url' in changes && changes.url !== row.url) || ('credentialSecret' in changes && changes.credentialSecret !== row.credentialSecret);
      // The mock's policy: the bindings the workspace's policy allows, when it names any.
      const allowed = (db.find('policies', p.workspace!)?.policy as { context?: { allowed?: boolean | null; allowedBindings?: string[] | null } } | undefined)?.context;
      if (reaches && (allowed?.allowed === false || (allowed?.allowedBindings != null && !allowed.allowedBindings.includes(String(row.id))))) {
        return problem('studio.catalogue.outside_policy', allowed.allowed === false
          ? "The workspace's policy does not allow context layers (context.allowed is false)."
          : `The workspace's policy does not allow the binding '${row.id}' (context.allowedBindings).`, 422);
      }
      const { workspace: _w, ...view } = db.update('context-bindings', row.id, { ...changes, ...(reaches ? { state: 'unknown', version: undefined, message: undefined, checkedAt: undefined } : {}) })!;
      return HttpResponse.json(view);
    },
    // Removed unless something uses it (the mock's `contextBindingUsers` rows): the refusal names the drafts, the versions and the apps, each
    // only when there is one, as ContextBindingService.DeleteAsync does. What the context component holds is not the mock's to erase.
    'DELETE /api/v1/workspaces/{workspace}/context-bindings/{binding}': (_r, p) => {
      const row = db.find('context-bindings', p.binding!, p.workspace);
      if (!row) return problem('studio.not_found', `The workspace has no context binding '${p.binding}'.`);
      const users = db.find('contextBindingUsers', row.id, p.workspace) as { drafts?: string[]; versions?: string[]; apps?: string[] } | undefined;
      const lists = ([['drafts', 'the drafts of'], ['versions', 'the versions'], ['apps', 'the apps']] as const).filter(([name]) => (users?.[name] ?? []).length > 0);
      if (lists.length > 0) {
        return problem('studio.catalogue.in_use', `The context binding '${row.id}' is in use: ${lists.map(([name, words]) => `${words} ${users![name]!.join(', ')}`).join('; ')}.`, 409, {
          details: { binding: row.id, ...Object.fromEntries(lists.map(([name]) => [name, users![name]!.join(',')])) },
        });
      }
      db.remove('context-bindings', row.id);
      return new Response(null, { status: 204 });
    },
  };
}

/** A tool's page, the tool credentials and an MCP server's registration (design 12, section 6.9): the rows' own fields stay out of the answers,
 *  a credential's value and a header's value are never kept, and a live version (the rows' `liveVersions`) keeps a tool or a server. */
const toolView = ({ workspace: _w, liveVersions: _l, ...view }: Row) => view;
const invalid = (field: string, message: string) => problem('studio.validation', message, 400, { errors: [{ field, code: 'invalid', message }] });
const credentialView = (row: Row, workspace?: string) => {
  const { workspace: _w, id: _i, ...view } = row;
  return { ...view, usedBy: db.list('tools', workspace).filter((t) => t.credential === row.name).map((t) => String(t.slug)).sort() };
};
const hasSecret = (name: string, workspace?: string) => db.find('tool-credentials', name, workspace) !== undefined || db.find('secrets', name, workspace) !== undefined;

function mcpHeaders(slug: string, sent: { headers?: Record<string, string> | null; headerValues?: Record<string, string> | null }, workspace?: string): Record<string, string> | Response {
  const headers: Record<string, string> = {};
  for (const [header, secret] of Object.entries(sent.headers ?? {})) {
    if (!hasSecret(secret, workspace) && !secret.startsWith(`mcp-${slug.replace(/_/g, '-')}-`)) return invalid(`headers.${header}`, `A header names a secret or tool credential of the workspace, never a value: there is none called '${secret}'.`);
    headers[header] = secret;
  }
  for (const header of Object.keys(sent.headerValues ?? {})) headers[header] = `mcp-${slug.replace(/_/g, '-')}-${header.toLowerCase().replace(/[^a-z0-9]+/g, '-')}`;
  return headers;
}

const catalogueToolRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'PUT /api/v1/workspaces/{workspace}/tools/{slug}': async (request, p) => {
    const tool = db.find('tools', p.slug!, p.workspace);
    if (!tool) return problem('studio.not_found', 'There is no such tool.');
    if (tool.builtin) return invalid('source', 'A built-in tool is not edited: switch it off instead.');
    const sent = await body(request) as { name?: string; description?: string; risk?: string; credential?: string | null; inputSchema?: unknown; sharing?: string; timeoutSeconds?: number; server?: string | null; request?: { method?: string; url?: string; credentialPlacement?: string } };
    if (sent.credential && !hasSecret(sent.credential, p.workspace)) return invalid('credential', `The workspace has no credential or secret called '${sent.credential}'.`);
    // An imported tool's server: the one the body names, else the one it was registered with (ToolService's RegisteredServer).
    const origin = tool.origin as { kind?: string; server?: string } | undefined;
    if (origin?.kind === 'openapi' && sent.server && !/^https?:\/\/[^\s/]+/.test(sent.server)) return invalid('server', "The description names no absolute http or https server: give the server's address.");
    const server = origin?.kind === 'openapi' ? (sent.server || origin.server) : undefined;
    const risk = sent.risk ?? String(tool.risk);
    const settings = { ...(tool.settings as Record<string, unknown> | undefined), ...(sent.request?.url ? { method: sent.request.method, url: sent.request.url } : {}), ...(sent.request?.credentialPlacement ? { credentialPlacement: sent.request.credentialPlacement } : {}) };
    const updated = db.update('tools', tool.id, {
      name: sent.name ?? tool.name, description: sent.description ?? tool.description, risk, waitsForApproval: risk !== 'ReadOnly', credential: sent.credential ?? undefined,
      inputSchema: sent.inputSchema ?? tool.inputSchema, sharing: sent.sharing ?? 'workspace', settings, registrationHash: `th-${Date.now().toString(36)}`, updatedAt: new Date().toISOString(),
      descriptor: { name: String(tool.slug).replace(/-/g, '_'), description: sent.description ?? tool.description, risk, timeoutSeconds: sent.timeoutSeconds ?? 60, maxResultBytes: 65536 },
      ...(sent.request?.url ? { request: { method: sent.request.method ?? 'GET', url: sent.request.url } } : {}),
      ...(server ? { origin: { ...origin, server } } : {}),
    })!;
    return HttpResponse.json(toolView(updated));
  },
  'DELETE /api/v1/workspaces/{workspace}/tools/{slug}': (_r, p) => {
    const tool = db.find('tools', p.slug!, p.workspace);
    if (!tool) return problem('studio.not_found', 'There is no such tool.');
    if (tool.builtin) return invalid('slug', 'A built-in tool is not deleted: switch it off instead.');
    const live = (tool.liveVersions as string[] | undefined) ?? [];
    if (live.length > 0) return problem('studio.catalogue.in_use', `Live versions use the tool '${p.slug}': ${live.join(', ')}.`, 409, { details: { tool: p.slug, versions: live.join(',') } });
    db.remove('tools', tool.id);
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:enable': (_r, p) => {
    const tool = db.find('tools', p.slug!, p.workspace);
    return tool ? HttpResponse.json(toolView(db.update('tools', tool.id, { enabled: true })!)) : problem('studio.not_found', 'There is no such tool.');
  },
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:disable': (_r, p) => {
    const tool = db.find('tools', p.slug!, p.workspace);
    return tool ? HttpResponse.json(toolView(db.update('tools', tool.id, { enabled: false })!)) : problem('studio.not_found', 'There is no such tool.');
  },
  'GET /api/v1/workspaces/{workspace}/tool-credentials': (_r, p) => HttpResponse.json({ items: db.list('tool-credentials', p.workspace).map((c) => credentialView(c, p.workspace)) }),
  'PUT /api/v1/workspaces/{workspace}/tool-credentials/{name}': async (request, p) => {
    const sent = await body(request) as { kind?: string; value?: string; publicFields?: Record<string, string> };
    if (!/^[a-z][a-z0-9-]{0,62}$/.test(p.name!)) return invalid('name', 'A credential\'s name is lower-case letters, digits and hyphens, starting with a letter, at most 63 characters.');
    if (!['bearer', 'header', 'query', 'basic', 'oauth2'].includes(sent.kind ?? '')) return invalid('kind', 'A credential\'s kind is one of bearer, header, query, basic, oauth2.');
    const found = db.find('tool-credentials', p.name!, p.workspace);
    if (!found && !sent.value && !db.find('secrets', p.name!, p.workspace)) return invalid('value', `A new credential has a value, unless a secret called '${p.name}' holds it already.`);
    const now = new Date().toISOString();
    // The value is not kept by the mock: a credential is never read back.
    const row = found
      ? db.update('tool-credentials', found.id, { kind: sent.kind, publicFields: sent.publicFields ?? {}, updatedAt: now })!
      : db.insert('tool-credentials', { id: p.name!, workspace: p.workspace, name: p.name, kind: sent.kind, publicFields: sent.publicFields ?? {}, createdBy: 'Dana Ilić', createdAt: now });
    return HttpResponse.json(credentialView(row, p.workspace));
  },
  'DELETE /api/v1/workspaces/{workspace}/tool-credentials/{name}': (_r, p) => {
    const found = db.find('tool-credentials', p.name!, p.workspace);
    if (!found) return problem('studio.not_found', 'There is no such credential.');
    const { usedBy } = credentialView(found, p.workspace);
    if (usedBy.length > 0) return problem('studio.catalogue.in_use', `Tools read the credential '${p.name}': ${usedBy.join(', ')}.`, 409, { details: { credential: p.name, tools: usedBy.join(',') } });
    db.remove('tool-credentials', found.id);
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/tool-credentials/{name}:test': async (request, p) => {
    const found = db.find('tool-credentials', p.name!, p.workspace);
    if (!found) return problem('studio.not_found', 'There is no such credential.');
    const { tool } = await body(request) as { tool?: string };
    const chosen = tool ?? credentialView(found, p.workspace).usedBy[0];
    if (!chosen) return invalid('tool', `No tool reads the credential '${p.name}': name a tool to try it with.`);
    return found.kind === 'basic'
      ? HttpResponse.json({ outcome: 'failed', status: 401, result: 'The service answered 401 Unauthorized.', durationMs: 61 })
      : HttpResponse.json({ outcome: 'succeeded', status: 200, result: JSON.stringify({ tool: chosen }), durationMs: 92 });
  },
  'POST /api/v1/workspaces/{workspace}/mcp-servers': async (request, p) => {
    const sent = await body(request) as { slug?: string; name?: string; url?: string; headers?: Record<string, string>; headerValues?: Record<string, string>; defaultRisk?: string; toolRisks?: Record<string, string>; allowedTools?: string[] | null };
    const slug = sent.slug ?? String(sent.name ?? '').trim().toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '');
    if (!/^[a-z][a-z0-9_]{0,31}$/.test(slug)) return invalid('slug', 'A slug is a lower-case letter, then lower-case letters, digits and single underscores, at most 32 characters, not ending with an underscore.');
    if (!/^https?:\/\//.test(sent.url ?? '')) return invalid('url', 'An MCP server is reached over Streamable HTTP at an absolute http or https address without credentials in it, at most 2,000 characters.');
    if (db.find('mcp-servers', slug, p.workspace)) return problem('studio.validation', `The workspace has an MCP server called '${slug}'.`, 409, { errors: [{ field: 'slug', code: 'taken', message: `The workspace has an MCP server called '${slug}'.` }] });
    const headers = mcpHeaders(slug, sent, p.workspace);
    if (headers instanceof Response) return headers;
    const now = new Date().toISOString();
    const row = db.insert('mcp-servers', {
      workspace: p.workspace, slug, name: sent.name?.trim() || slug, url: sent.url, enabled: true, defaultRisk: sent.defaultRisk ?? 'StateChanging', headers,
      toolRisks: sent.toolRisks ?? {}, allowedTools: sent.allowedTools ?? null, tools: [], createdBy: 'Dana Ilić', createdAt: now, updatedAt: now, liveVersions: [],
    });
    return HttpResponse.json(toolView(row), { status: 201 });
  },
  'PUT /api/v1/workspaces/{workspace}/mcp-servers/{server}': async (request, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    if (!server) return problem('studio.not_found', 'There is no such MCP server.');
    const sent = await body(request) as { name?: string; url?: string; headers?: Record<string, string>; headerValues?: Record<string, string>; defaultRisk?: string; toolRisks?: Record<string, string>; allowedTools?: string[] | null };
    if (!/^https?:\/\//.test(sent.url ?? '')) return invalid('url', 'An MCP server is reached over Streamable HTTP at an absolute http or https address without credentials in it, at most 2,000 characters.');
    const headers = mcpHeaders(String(server.slug), sent, p.workspace);
    if (headers instanceof Response) return headers;
    const updated = db.update('mcp-servers', server.id, {
      name: sent.name?.trim() || server.slug, url: sent.url, headers, defaultRisk: sent.defaultRisk ?? 'StateChanging', toolRisks: sent.toolRisks ?? {},
      allowedTools: sent.allowedTools ?? null, updatedAt: new Date().toISOString(),
    })!;
    return HttpResponse.json(toolView(updated));
  },
  'DELETE /api/v1/workspaces/{workspace}/mcp-servers/{server}': (_r, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    if (!server) return problem('studio.not_found', 'There is no such MCP server.');
    const live = (server.liveVersions as string[] | undefined) ?? [];
    if (live.length > 0) return problem('studio.catalogue.in_use', `Live versions use the MCP server '${p.server}': ${live.join(', ')}.`, 409, { details: { mcpServer: p.server, versions: live.join(',') } });
    db.remove('mcp-servers', server.id);
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:enable': (_r, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    return server ? HttpResponse.json(toolView(db.update('mcp-servers', server.id, { enabled: true })!)) : problem('studio.not_found', 'There is no such MCP server.');
  },
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:disable': (_r, p) => {
    const server = db.find('mcp-servers', p.server!, p.workspace);
    return server ? HttpResponse.json(toolView(db.update('mcp-servers', server.id, { enabled: false })!)) : problem('studio.not_found', 'There is no such MCP server.');
  },
};

// Skills (a skill's page: a version, a file, a difference, a saved edit, the deletes) and the workspace's own quota cap (design 12, section 6.9).
type SkillContents = Record<string, string>;
const skillMediaTypes: Readonly<Record<string, string>> = { md: 'text/markdown', txt: 'text/plain', py: 'text/x-python', js: 'text/javascript', json: 'application/json', yaml: 'application/yaml', yml: 'application/yaml', sh: 'text/x-shellscript' };
const skillMediaType = (path: string) => skillMediaTypes[path.split('.').pop()?.toLowerCase() ?? ''] ?? 'application/octet-stream';
const skillRole = (path: string) => (path === 'SKILL.md' ? 'skill' : path.startsWith('scripts/') ? 'script' : 'resource');
const skillVersionsOf = (skill: string) => db.list('skillVersions').filter((v) => v.skill === skill).sort((a, b) => Number(b.number) - Number(a.number));
const skillContentsOf = (row: Row | undefined): SkillContents => ({ ...((row?.contents as SkillContents | undefined) ?? {}) });
function skillVersionView(row: Row): Record<string, unknown> {
  const { skill: _s, id: _i, contents: _c, pinnedBy: _p, ...view } = row;
  const entries = Object.entries(skillContentsOf(row)).map(([path, text]) => ({ path, role: skillRole(path), sizeBytes: text.length, mediaType: skillMediaType(path), blobHash: `b${text.length}-${path}` }));
  return { ...view, frontMatter: view.frontMatter ?? { name: 'skill', description: '' }, entries, sizeBytes: entries.reduce((n, e) => n + e.sizeBytes, 0) };
}
function skillDiff(before: SkillContents, after: SkillContents) {
  return {
    added: Object.keys(after).filter((p) => !(p in before)).sort(), removed: Object.keys(before).filter((p) => !(p in after)).sort(),
    changed: Object.keys(after).filter((p) => p in before && before[p] !== after[p]).sort(),
  };
}
const skillView = ({ workspace: _w, ...view }: Row) => view;
const skillPins = (versions: Row[]) => versions.flatMap((v) => (v.pinnedBy as string[] | undefined) ?? []);
const skillInUse = (slug: string, pins: string[]) =>
  problem('studio.catalogue.in_use', `The skill '${slug}' is pinned by ${pins.join(', ')}.`, 409, { details: { kind: 'skill', name: slug, versions: pins.join(',') } });

const quotaKinds = ['tokensPerDay', 'tokensPerMonth', 'costPerDay', 'costPerMonth'] as const;
function quotasView(row: Row): Record<string, unknown> {
  const operator = row.operator as Record<string, number | null>;
  const cap = (row.cap as Record<string, number | null> | null) ?? null;
  const used: Record<string, number> = { tokensPerDay: 640_000, tokensPerMonth: 9_200_000, costPerDay: 6.1, costPerMonth: 182.4 };
  const lines = quotaKinds.flatMap((k) => {
    const given = operator[k] ?? null;
    const own = cap?.[k] ?? null;
    const limit = given === null ? own : own === null ? given : Math.min(given, own);
    return limit === null ? [] : [{ name: k[0]!.toUpperCase() + k.slice(1), limit, used: used[k], unit: k.startsWith('cost') ? String(row.currency) : 'tokens', operator: given, workspace: own }];
  });
  return { operator, workspace: cap, lines, currency: row.currency, version: row.version };
}

const catalogueLibraryRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/workspaces/{workspace}/skills/{skill}': (_r, p) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    return skill ? HttpResponse.json(skillView(skill)) : problem('studio.not_found', 'There is no such skill.');
  },
  'DELETE /api/v1/workspaces/{workspace}/skills/{skill}': (_r, p) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    if (!skill) return problem('studio.not_found', 'There is no such skill.');
    const versions = skillVersionsOf(skill.id);
    const pins = skillPins(versions);
    if (pins.length > 0) return skillInUse(p.skill!, pins);
    for (const v of versions) db.remove('skillVersions', v.id);
    db.remove('skills', skill.id);
    return new Response(null, { status: 204 });
  },
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}': (_r, p) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    const version = skill ? skillVersionsOf(skill.id).find((v) => String(v.number) === p.number) : undefined;
    return version ? HttpResponse.json(skillVersionView(version)) : problem('studio.not_found', 'There is no such version.');
  },
  'DELETE /api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}': (_r, p) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    if (!skill) return problem('studio.not_found', 'There is no such skill.');
    const version = skillVersionsOf(skill.id).find((v) => String(v.number) === p.number);
    if (!version) return problem('studio.not_found', 'There is no such version.');
    const pins = skillPins([version]);
    if (pins.length > 0) return skillInUse(p.skill!, pins);
    db.remove('skillVersions', version.id);
    const [latest] = skillVersionsOf(skill.id);
    if (latest) db.update('skills', skill.id, { latestVersion: latest.number, files: latest.files, version: latest.version });
    else db.remove('skills', skill.id);
    return new Response(null, { status: 204 });
  },
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/diff': (_r, p, url) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    const versions = skill ? skillVersionsOf(skill.id) : [];
    const from = versions.find((v) => String(v.number) === url.searchParams.get('from'));
    const to = versions.find((v) => String(v.number) === url.searchParams.get('to'));
    return from && to ? HttpResponse.json(skillDiff(skillContentsOf(from), skillContentsOf(to))) : problem('studio.not_found', 'There is no such version.');
  },
  'POST /api/v1/workspaces/{workspace}/skills/{skill}/versions': async (request, p) => {
    const skill = db.find('skills', p.skill!, p.workspace);
    if (!skill) return problem('studio.not_found', 'There is no such skill.');
    const sent = await body(request) as { basedOn?: number; files?: { path?: string; text?: string; remove?: boolean }[] };
    if (sent.basedOn === undefined || !sent.files?.length) return invalid('files', 'Give the version the edit started from and the files it changed.');
    const versions = skillVersionsOf(skill.id);
    const base = versions.find((v) => Number(v.number) === Number(sent.basedOn));
    if (!base) return problem('studio.not_found', 'There is no such version.');
    const contents = skillContentsOf(base);
    for (const f of sent.files) {
      if (!f.path) return invalid('files', 'Each file has a path.');
      if (f.remove) delete contents[f.path];
      else contents[f.path] = f.text ?? '';
    }
    if (!('SKILL.md' in contents)) return invalid('files', 'A skill has a SKILL.md at its root.');
    const same = versions.find((v) => JSON.stringify(Object.entries(skillContentsOf(v)).sort()) === JSON.stringify(Object.entries(contents).sort()));
    if (same) return HttpResponse.json(skillView(skill));
    const latest = versions[0]!;
    const number = Number(latest.number) + 1;
    const files = Object.keys(contents).sort();
    db.insert('skillVersions', {
      skill: skill.id, number, version: `sk-${String(skill.slug)}-${number}`, createdAt: new Date().toISOString(), createdBy: 'Dana Ilić', files,
      changes: skillDiff(skillContentsOf(latest), contents), frontMatter: base.frontMatter, contents,
    });
    const updated = db.update('skills', skill.id, { latestVersion: number, files, version: `sk-${String(skill.slug)}-${number}`, updatedAt: new Date().toISOString() })!;
    return HttpResponse.json(skillView(updated), { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/models/quotas': (_r, p) => {
    const row = db.find('modelQuotas', p.workspace!);
    return row ? HttpResponse.json(quotasView(row)) : problem('studio.not_found', 'There are no quotas.');
  },
  'PUT /api/v1/workspaces/{workspace}/models/quotas': async (request, p) => {
    const row = db.find('modelQuotas', p.workspace!);
    if (!row) return problem('studio.not_found', 'There are no quotas.');
    const sent = await body(request) as Record<string, number | null | undefined>;
    const negative = quotaKinds.filter((k) => typeof sent[k] === 'number' && sent[k]! < 0);
    if (negative.length > 0) return problem('studio.validation', 'A quota is 0 or more; 0 refuses every call.', 400, { errors: negative.map((k) => ({ field: k, code: 'invalid', message: 'A quota is 0 or more.' })) });
    const operator = row.operator as Record<string, number | null>;
    const above = quotaKinds.filter((k) => typeof sent[k] === 'number' && operator[k] != null && sent[k]! > operator[k]!);
    if (above.length > 0) {
      return problem('studio.policy.exceeds_deployment', `The workspace's quotas cannot be above the operator's: ${above.map((k) => `${k} allows ${operator[k]}, not ${sent[k]}`).join('; ')}.`, 400, {
        errors: above.map((k) => ({ field: k, code: 'exceeds_deployment', message: `The operator allows ${operator[k]}.` })),
        details: { rule: `quotas.${above[0]!}`, allowed: String(operator[above[0]!]), asked: String(sent[above[0]!]) },
      });
    }
    const cap = Object.fromEntries(quotaKinds.filter((k) => typeof sent[k] === 'number').map((k) => [k, sent[k]]));
    const updated = db.update('modelQuotas', row.id, { cap: Object.keys(cap).length > 0 ? cap : null, version: Number(row.version) + 1 })!;
    return HttpResponse.json(quotasView(updated));
  },
};

/** Routes whose answers have their own form. */
const special: Partial<Record<`${Method} ${string}`, Resolver>> = {
  ...identity,
  ...workspaceRoutes,
  ...solutionRoutes,
  ...catalogueToolRoutes,
  ...catalogueLibraryRoutes,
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
    // The history keeps the save that crosses a minute, with its document.
    if (!db.list('draftHistory').some((h) => h.design === design.id && Date.parse(String(h.savedAt)) > Date.now() - 60_000)) {
      db.insert('draftHistory', { design: design.id, revision, documentHash, savedAt: updatedAt, savedBy: person(), document });
    }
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
      ? { id: operation.id, state: 'succeeded', progress: 1, result: { link: `/api/v1/workspaces/${String(p.workspace)}/exports/${operation.id}.jsonl`, sizeBytes: 2048, expiresAt: new Date(Date.now() + 86_400_000).toISOString() } }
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
  'GET /api/v1/admin/policy': () => HttpResponse.json({ tools: { maxRisk: 'Destructive' }, limitCeiling: { maxSteps: 50, maxCost: 5 }, sandbox: { allowed: true, minimumIsolation: 'SharedKernel' }, captureContent: true }),
  'GET /api/v1/admin/usage': (_r, _p, url) => page(db.list('adminWorkspaces').map((w) => ({ id: w.id, key: w.slug, label: w.name, currency: 'GBP', cost: (w.usage as { cost?: string } | undefined)?.cost ?? null, inputTokens: w.usage ? 1_200_000 : 30_000, outputTokens: w.usage ? 240_000 : 6_000, calls: w.usage ? 3_400 : 12, unpricedCalls: w.usage ? 0 : 12 })), url),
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
      waitsForApproval: (sent.risk ?? 'StateChanging') !== 'ReadOnly', enabled: true, builtin: false, ...(sent.request ? { request: sent.request } : {}),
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
    return page(skillVersionsOf(String(skill?.id)).map(({ skill: _s, id: _i, contents: _c, pinnedBy: _p, ...v }) => ({ ...v, id: String(v.number) })), url);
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
    checkedAt: new Date().toISOString(),
    components: [
      { name: 'prism-agents', status: 'healthy', reachable: true, version: '3.4.1', supported: true, required: true, affects: [] },
      { name: 'prism-workflow', status: 'healthy', reachable: true, version: '2.1.0', supported: true, required: true, affects: [] },
      { name: 'prism-gateway', status: 'healthy', reachable: true, version: '1.9.2', supported: true, required: true, affects: [] },
      { name: 'prism-rag', status: 'healthy', reachable: true, version: '5.0.3', supported: true, required: false, affects: [] },
    ],
    checks: [
      { name: 'provisioning', status: 'healthy', summary: 'Every workspace is provisioned in every component.' },
      { name: 'audit-outbox', status: 'healthy', summary: 'No audit records are waiting to be written.', value: 0 },
    ],
  }),
};

/**
 * Test doubles for routes Studio serves (L10, section 10): what a pending route's mock becomes once its package serves it. They answer in
 * tests and in dev:mock, where there is no host, and never in `npm run dev`, where the host answers.
 */
/** The refusal of a secret that an app's webhook, an outbound webhook or a channel keeps for itself (CredentialService.Managed). */
function managedSecret(row: Row, where: string): Response {
  const manager = row.managedBy as { kind: string; id: string; name?: string };
  const owner = manager.kind === 'webhook' ? `the webhook of the app '${manager.name ?? manager.id}'` : manager.kind === 'webhook_subscription' ? `the outbound webhook ${manager.id}` : `the channel '${manager.name ?? manager.id}'`;
  return problem('studio.catalogue.in_use', `The secret '${String(row.name)}' belongs to ${owner}: ${where}.`, 409, { details: { managedBy: manager.kind, id: manager.id } });
}
/** The permissions of a key's scope (KeyScopes.Names) and the roles that hold each; a key's maker gives no more than their own role holds. */
const keyPermissionRoles: Readonly<Record<string, readonly string[]>> = {
  read: ['viewer', 'builder', 'admin', 'owner'], useApps: ['viewer', 'builder', 'admin', 'owner'], readRuns: ['builder', 'admin', 'owner'], readRunContent: ['builder', 'admin', 'owner'],
  manageKeys: ['admin', 'owner'], manageCatalogue: ['admin', 'owner'], manageMembers: ['admin', 'owner'], deleteWorkspace: ['owner'],
};
const doubles: { method: Method; pattern: RegExp; names: string[]; resolve: (params: Record<string, string>, url: URL, request: Request) => Response | Promise<Response> }[] = [
  { method: 'GET', ...compile('/api/v1/workspaces/{workspace}/keys'), resolve: (params) => HttpResponse.json(db.list('keys', params.workspace).map(({ workspace: _w, ...k }) => k)) },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/keys'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { name?: string; apps?: string[]; permissions?: string[] };
      // The scope's permissions as CredentialService.CreateKeyAsync reads them: by name, whatever the case, each once, and none the maker's
      // role does not hold; none named leaves the scope empty, which is the default scope.
      const role = (db.list('me')[0]!.workspaces as { slug: string; role: string }[]).find((w) => w.slug === params.workspace)?.role ?? '';
      const permissions: string[] = [];
      for (const named of sent.permissions ?? []) {
        const known = Object.keys(keyPermissionRoles).find((k) => k.toLowerCase() === String(named).toLowerCase());
        if (!known) {
          const message = `'${named}' is not a permission of a key's scope. The permissions are ${Object.keys(keyPermissionRoles).join(', ')}.`;
          return problem('studio.validation', message, 400, { errors: [{ field: 'permissions', code: 'invalid', message }] });
        }
        if (!keyPermissionRoles[known]!.includes(role)) {
          return problem('studio.auth.forbidden', `A key's scope holds no more than its maker may do, and the maker's role does not hold ${known}.`, 403, { details: { permission: known } });
        }
        if (!permissions.includes(known)) permissions.push(known);
      }
      const prefix = `psk_${Math.random().toString(36).slice(2, 6)}`;
      const { workspace: _w, ...credential } = db.insert('keys', { workspace: params.workspace, name: sent.name ?? 'Key', prefix, apps: sent.apps ?? [], permissions, createdAt: new Date().toISOString(), createdBy: 'Dana Ilić' });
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
      if (found?.managedBy) return managedSecret(found, 'its value changes there');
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
      // As CredentialService.DeleteSecretAsync: a secret a webhook, an outbound webhook or a channel keeps for itself is deleted with it
      // (the refusal names its kind and identifier); one a tool credential names is refused in a sentence, with no details.
      if (found.managedBy) return managedSecret(found, 'it is deleted with it');
      const users = (found.usedBy as string[] | undefined) ?? [];
      if (users.length > 0) return problem('studio.catalogue.in_use', 'A tool credential names the secret: remove it first.', 409);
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
    // Saved within the policy in force, as SandboxProfileService.PutAsync: a profile outside it is refused, each rule on its field.
    method: 'PUT', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}'),
    resolve: async (params, _url, request) => {
      const sent = await body(request) as { isolation?: string; limits?: Record<string, number | string | null>; allowedDestinations?: string[]; idleLimitSeconds?: number };
      const levels = ['SharedKernel', 'UserSpaceKernel', 'VirtualMachine'];
      if (!levels.includes(sent.isolation ?? '')) return invalid('isolation', `A profile's isolation is one of ${levels.join(', ')}.`);
      const effective = policyView(db.find('policies', params.workspace!)!).effective as { sandboxAllowed?: boolean; minimumIsolation?: string; widestLimits?: Record<string, number | string | null> };
      const seconds = (v: unknown) => (typeof v === 'string' ? v.split(':').reduce((n, part) => n * 60 + Number(part), 0) : typeof v === 'number' ? v : null);
      const outside: string[] = [];
      if (effective.sandboxAllowed === false) outside.push('sandbox.allowed is false: the workspace uses no sandbox');
      if (levels.indexOf(sent.isolation!) < levels.indexOf(effective.minimumIsolation ?? '')) outside.push(`sandbox.minimumIsolation is ${effective.minimumIsolation}, above ${sent.isolation}`);
      for (const name of ['processors', 'memoryBytes', 'wallClock', 'outputBytes']) {
        const allowed = name === 'wallClock' ? seconds(effective.widestLimits?.[name]) : (effective.widestLimits?.[name] as number | null | undefined) ?? null;
        const asked = name === 'wallClock' ? seconds(sent.limits?.[name]) : (sent.limits?.[name] as number | null | undefined) ?? null;
        if (allowed !== null && (asked === null || asked > allowed)) outside.push(`sandbox.widestLimits.${name} is ${allowed}, below ${asked ?? 'no limit'}`);
      }
      if (outside.length > 0) {
        return problem('studio.catalogue.outside_policy', `The profile is outside the workspace's policy: ${outside.join('; ')}.`, 422, { errors: outside.map((o) => ({ field: o.split(' ')[0], code: 'outside_policy', message: o })) });
      }
      const found = db.list('sandboxes', params.workspace).find((x) => x.slug === params.slug);
      const changes = { isolation: sent.isolation, limits: sent.limits ?? {}, allowedDestinations: sent.allowedDestinations ?? [], idleLimitSeconds: sent.idleLimitSeconds ?? 300, registrationHash: `h-${Date.now().toString(36)}`, withinPolicy: true, outsideRules: [] };
      const row = found ? db.update('sandboxes', found.id, changes)! : db.insert('sandboxes', { workspace: params.workspace, slug: params.slug, usedBy: [], ...changes });
      const { workspace: _w, ...view } = row;
      return HttpResponse.json(view);
    },
  },
  {
    method: 'DELETE', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}'),
    resolve: (params) => {
      const found = db.list('sandboxes', params.workspace).find((x) => x.slug === params.slug);
      if (!found) return problem('studio.not_found', 'There is no such profile.');
      // A live version that pins the profile (the row's `usedBy`) keeps it, as SandboxProfileService.DeleteAsync.
      const live = (found.usedBy as string[] | undefined) ?? [];
      if (live.length > 0) {
        return problem('studio.catalogue.in_use', `Live versions use the sandbox profile '${params.slug}': ${live.join(', ')}.`, 409, { details: { sandbox: params.slug, versions: live.join(',') } });
      }
      db.remove('sandboxes', found.id);
      return new Response(null, { status: 204 });
    },
  },
  {
    method: 'POST', ...compile('/api/v1/workspaces/{workspace}/sandboxes/{slug}:probe'),
    resolve: (params) => {
      const found = db.list('sandboxes', params.workspace).find((x) => x.slug === params.slug);
      return found ? HttpResponse.json({ isolation: found.isolation, healthy: true }) : problem('studio.not_found', 'There is no such profile.');
    },
  },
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
  'GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/history/{revision}',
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

// T8.2 serves tools, a tool's page (read, change, switch, delete), the OpenAPI import, a tool's test and the tool credentials; the mock keeps
// answering them in mock mode.
const servedByT8_2 = [
  'GET /api/v1/workspaces/{workspace}/tools',
  'POST /api/v1/workspaces/{workspace}/tools',
  'POST /api/v1/workspaces/{workspace}/tools:from-openapi',
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:test',
  'GET /api/v1/workspaces/{workspace}/tools/{slug}',
  'PUT /api/v1/workspaces/{workspace}/tools/{slug}',
  'DELETE /api/v1/workspaces/{workspace}/tools/{slug}',
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:enable',
  'POST /api/v1/workspaces/{workspace}/tools/{slug}:disable',
  'GET /api/v1/workspaces/{workspace}/tool-credentials',
  'PUT /api/v1/workspaces/{workspace}/tool-credentials/{name}',
  'DELETE /api/v1/workspaces/{workspace}/tool-credentials/{name}',
  'POST /api/v1/workspaces/{workspace}/tool-credentials/{name}:test',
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
  'GET /api/v1/workspaces/{workspace}/skills/{skill}',
  'DELETE /api/v1/workspaces/{workspace}/skills/{skill}',
  'POST /api/v1/workspaces/{workspace}/skills/{skill}/versions',
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}',
  'DELETE /api/v1/workspaces/{workspace}/skills/{skill}/versions/{number}',
  'GET /api/v1/workspaces/{workspace}/skills/{skill}/diff',
] as const;
for (const served of servedByT8_4) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy: 'T8.4' } as unknown as PendingRoute;
  doubles.push({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}
// A file of a skill's version: its path is a catch-all ({**path}), slashes and all, answered with its media type.
doubles.push({
  method: 'GET', pattern: /^\/api\/v1\/workspaces\/([^/]+)\/skills\/([^/]+)\/versions\/(\d+)\/files\/(.+)$/, names: ['workspace', 'skill', 'number', 'path'],
  resolve: (params) => {
    const skill = db.find('skills', params.skill!, params.workspace);
    const version = skill ? skillVersionsOf(skill.id).find((v) => String(v.number) === params.number) : undefined;
    const text = version ? skillContentsOf(version)[params.path!] : undefined;
    return text === undefined ? problem('studio.not_found', 'The version has no such file.') : new Response(text, { headers: { 'Content-Type': skillMediaType(params.path!) } });
  },
});

// T8.3 serves the MCP servers, their registration (read, change, switch, delete), their refresh and the acceptance of their tools; the mock keeps
// answering them in mock mode.
const servedByT8_3 = [
  'GET /api/v1/workspaces/{workspace}/mcp-servers',
  'POST /api/v1/workspaces/{workspace}/mcp-servers',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:refresh',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:accept-tools',
  'GET /api/v1/workspaces/{workspace}/mcp-servers/{server}',
  'PUT /api/v1/workspaces/{workspace}/mcp-servers/{server}',
  'DELETE /api/v1/workspaces/{workspace}/mcp-servers/{server}',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:enable',
  'POST /api/v1/workspaces/{workspace}/mcp-servers/{server}:disable',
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

// An app's triggers and channels, a run started from its page, and a chat session renamed, pinned or deleted (T9.1, T9.4, T9.6): served by
// Studio; the mock answers them in mock mode with the server's rules of kind and its field errors. Put first, so that they answer before the
// shapes of the lists above.
const withoutOwner = ({ workspace: _w, app: _a, ...rest }: Row) => rest;
const fieldError = (field: string, message: string, status = 400) => problem('studio.validation', message, status, { errors: [{ field, code: 'invalid', message }] });
const appOf = (p: Record<string, string>) => db.find('apps', p.app!, p.workspace);
const nextDue = () => new Date(Date.now() + 3_600_000).toISOString();
const appRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/workspaces/{workspace}/apps/{app}/schedules': (_r, p, url) => {
    const app = appOf(p);
    return app ? page(db.list('schedules').filter((s) => s.app === app.id).map(withoutOwner), url) : problem('studio.not_found', 'No such app.');
  },
  'POST /api/v1/workspaces/{workspace}/apps/{app}/schedules': async (request, p) => {
    const app = appOf(p);
    if (!app) return problem('studio.not_found', 'No such app.');
    if (app.kind !== 'schedule') return fieldError('app', 'Only an app of kind schedule has schedules.');
    const sent = await body(request) as { cron?: string; timeZone?: string; input?: { text?: string; fields?: unknown }; onMissed?: string; enabled?: boolean };
    if ((sent.cron ?? '').trim().split(/\s+/).length !== 5) return fieldError('cron', 'Give five cron fields, such as 0 9 * * 1-5.');
    const now = new Date().toISOString();
    const enabled = sent.enabled ?? true;
    const row = db.insert('schedules', {
      app: app.id, workspace: p.workspace, cron: sent.cron!.trim(), timeZone: sent.timeZone?.trim() || 'UTC', input: { text: sent.input?.text ?? '', fields: sent.input?.fields ?? {} },
      onMissed: sent.onMissed ?? 'run_once', enabled, nextDueAt: enabled ? nextDue() : null, consecutiveFailures: 0, createdAt: now, updatedAt: now,
    });
    return HttpResponse.json(withoutOwner(row), { status: 201 });
  },
  'PATCH /api/v1/workspaces/{workspace}/apps/{app}/schedules/{schedule}': async (request, p) => {
    const row = db.find('schedules', p.schedule!);
    if (!row) return problem('studio.not_found', 'The app has no such schedule.');
    const sent = await body(request) as { cron?: string; timeZone?: string; input?: { text?: string; fields?: unknown }; onMissed?: string; enabled?: boolean };
    if (sent.cron !== undefined && sent.cron.trim().split(/\s+/).length !== 5) return fieldError('cron', 'Give five cron fields, such as 0 9 * * 1-5.');
    const enabled = sent.enabled ?? Boolean(row.enabled);
    const changed = db.update('schedules', row.id, {
      ...(sent.cron !== undefined ? { cron: sent.cron.trim() } : {}), ...(sent.timeZone !== undefined ? { timeZone: sent.timeZone.trim() || 'UTC' } : {}),
      ...(sent.input ? { input: { text: sent.input.text ?? '', fields: sent.input.fields ?? {} } } : {}), ...(sent.onMissed ? { onMissed: sent.onMissed } : {}),
      enabled, nextDueAt: enabled ? nextDue() : null, ...(enabled && !row.enabled ? { consecutiveFailures: 0 } : {}), updatedAt: new Date().toISOString(),
    })!;
    return HttpResponse.json(withoutOwner(changed));
  },
  'DELETE /api/v1/workspaces/{workspace}/apps/{app}/schedules/{schedule}': (_r, p) =>
    (db.remove('schedules', p.schedule!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'The app has no such schedule.')),
  'GET /api/v1/workspaces/{workspace}/apps/{app}/webhook': (_r, p) => {
    const app = appOf(p);
    const hook = app ? db.find('webhooks', app.id) : undefined;
    return hook ? HttpResponse.json(withoutOwner(hook)) : problem('studio.not_found', 'The app has no webhook.');
  },
  'PUT /api/v1/workspaces/{workspace}/apps/{app}/webhook': async (request, p) => {
    const app = appOf(p);
    if (!app) return problem('studio.not_found', 'No such app.');
    if (app.kind !== 'webhook') return fieldError('app', 'Only an app of kind webhook has a webhook.');
    const sent = await body(request) as Record<string, unknown>;
    const current = db.find('webhooks', app.id);
    const security = String(sent.security ?? current?.security ?? 'hmac');
    if (current && sent.security !== undefined && sent.security !== current.security) return fieldError('security', 'A webhook\'s kind of security is fixed when it is made.');
    const addresses = (sent.allowedAddresses as string[] | undefined) ?? (current?.allowedAddresses as string[] | undefined) ?? [];
    if (security === 'none' && addresses.length === 0) return fieldError('allowedAddresses', 'A webhook of the kind none takes calls only from the addresses it names.');
    if (security === 'basic' && !String(sent.username ?? current?.username ?? '').trim()) return fieldError('username', 'The kind basic needs a user name.');
    const now = new Date().toISOString();
    const settings = {
      methods: sent.methods ?? current?.methods ?? ['POST'], allowedAddresses: addresses, enabled: sent.enabled ?? current?.enabled ?? true,
      respond: sent.respond ?? current?.respond ?? 'accepted', replayWindowSeconds: sent.replayWindowSeconds ?? current?.replayWindowSeconds ?? 300,
      resultTimeoutSeconds: sent.resultTimeoutSeconds ?? current?.resultTimeoutSeconds ?? 30,
      ...(sent.header !== undefined ? { header: sent.header } : {}), ...(sent.username !== undefined ? { username: sent.username } : {}),
      ...(sent.issuer !== undefined ? { issuer: sent.issuer } : {}), ...(sent.audience !== undefined ? { audience: sent.audience } : {}), updatedAt: now,
    };
    if (current) return HttpResponse.json({ webhook: withoutOwner(db.update('webhooks', current.id, settings)!) });
    const prefix = Math.random().toString(36).slice(2, 14).padEnd(12, '0');
    const made = db.insert('webhooks', { id: app.id, workspace: p.workspace, url: `/api/v1/hooks/apps/${prefix}…`, tokenPrefix: prefix, security, ...settings, createdAt: now, rotatedAt: now });
    return HttpResponse.json({ webhook: withoutOwner(made), url: `/api/v1/hooks/apps/${prefix}${Math.random().toString(36).slice(2)}`, ...(security === 'none' ? {} : { secret: `whs_${Math.random().toString(36).slice(2)}` }) }, { status: 201 });
  },
  'DELETE /api/v1/workspaces/{workspace}/apps/{app}/webhook': (_r, p) => {
    const app = appOf(p);
    return app && db.remove('webhooks', app.id) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'The app has no webhook.');
  },
  'POST /api/v1/workspaces/{workspace}/apps/{app}/webhook:rotate': async (request, p) => {
    const app = appOf(p);
    const hook = app ? db.find('webhooks', app.id) : undefined;
    if (!hook) return problem('studio.not_found', 'The app has no webhook.');
    if (hook.security === 'none') return fieldError('security', 'A webhook of the kind none has no secret to rotate.');
    const { overlapSeconds = 86_400 } = await body(request) as { overlapSeconds?: number };
    const now = Date.now();
    const rotated = db.update('webhooks', hook.id, { rotatedAt: new Date(now).toISOString(), previousSecretExpiresAt: overlapSeconds > 0 ? new Date(now + overlapSeconds * 1000).toISOString() : null })!;
    return HttpResponse.json({ webhook: withoutOwner(rotated), secret: `whs_${Math.random().toString(36).slice(2)}` });
  },
  'GET /api/v1/workspaces/{workspace}/apps/{app}/webhook/calls': (_r, p, url) => {
    const app = appOf(p);
    return app ? page(db.list('webhookCalls').filter((c) => c.app === app.id).map(withoutOwner), url) : problem('studio.not_found', 'No such app.');
  },
  'GET /api/v1/workspaces/{workspace}/apps/{app}/event': (_r, p) => {
    const app = appOf(p);
    return app ? HttpResponse.json({ topic: (app.eventTopic as string | undefined) ?? null }) : problem('studio.not_found', 'No such app.');
  },
  'PUT /api/v1/workspaces/{workspace}/apps/{app}/event': async (request, p) => {
    const app = appOf(p);
    if (!app) return problem('studio.not_found', 'No such app.');
    const topic = String((await body(request) as { topic?: string }).topic ?? '').trim();
    if (topic && !/^(\*|#|[A-Za-z0-9_-]+)(\.(\*|#|[A-Za-z0-9_-]+))*$/.test(topic)) return fieldError('topic', 'A topic is dot-separated segments of letters, digits, hyphens and underscores, or * and #.');
    if (topic && (app.design as { kind?: string }).kind !== 'flow') return fieldError('topic', 'Only an app of a flow starts on an event.');
    db.update('apps', app.id, { eventTopic: topic || undefined });
    return HttpResponse.json({ topic: topic || null });
  },
  'GET /api/v1/workspaces/{workspace}/channel-platforms': () => HttpResponse.json(db.list('channelPlatforms')),
  'GET /api/v1/workspaces/{workspace}/channels': (_r, p, url) => page(db.list('channels', p.workspace), url),
  'POST /api/v1/workspaces/{workspace}/channels': async (request, p) => {
    const sent = await body(request) as { name?: string; platform?: string; app?: string; settings?: Record<string, unknown>; groupMode?: string; identity?: string };
    const platform = db.find('channelPlatforms', String(sent.platform ?? ''));
    if (!platform) return problem('studio.channel.platform_unknown', `No platform '${String(sent.platform)}' is installed.`, 422);
    if (!sent.name?.trim()) return fieldError('name', 'A channel is named in 1 to 100 characters.');
    if (db.list('channels', p.workspace).some((c) => c.name === sent.name!.trim())) return problem('studio.channel.name_taken', `The workspace has a channel called '${sent.name}'.`, 409, { errors: [{ field: 'name', code: 'taken', message: 'The name is taken.' }] });
    const secrets = Object.entries((platform.configSchema as { properties?: Record<string, { format?: string }> }).properties ?? {}).filter(([, s]) => s.format === 'secret').map(([n]) => n);
    const settings = Object.fromEntries(Object.entries(sent.settings ?? {}).filter(([k]) => !secrets.includes(k)));
    const now = new Date().toISOString();
    const id = crypto.randomUUID();
    const row = db.insert('channels', {
      id, workspace: p.workspace, name: sent.name.trim(), platform: platform.id, app: sent.app, settings, enabled: false, groupMode: sent.groupMode ?? 'mention', identity: sent.identity ?? 'visitor',
      secretSettings: secrets.filter((s) => typeof sent.settings?.[s] === 'string' && sent.settings[s] !== ''), webhookPath: `/api/v1/hooks/channels/${id}`,
      runtime: { state: 'idle', updatedAt: now }, createdAt: now, updatedAt: now,
    });
    const { workspace: _w, ...view } = row;
    return HttpResponse.json(view, { status: 201 });
  },
  'PUT /api/v1/workspaces/{workspace}/channels/{channel}': async (request, p) => {
    const row = db.find('channels', p.channel!, p.workspace);
    if (!row) return problem('studio.not_found', 'There is no such channel.');
    const sent = await body(request) as { name?: string; settings?: Record<string, unknown>; groupMode?: string; identity?: string };
    if (!sent.name?.trim()) return fieldError('name', 'A channel is named in 1 to 100 characters.');
    const platform = db.find('channelPlatforms', String(row.platform))!;
    const secrets = Object.entries((platform.configSchema as { properties?: Record<string, { format?: string }> }).properties ?? {}).filter(([, s]) => s.format === 'secret').map(([n]) => n);
    const given = secrets.filter((s) => typeof sent.settings?.[s] === 'string' && sent.settings[s] !== '');
    const { workspace: _w, ...view } = db.update('channels', row.id, {
      name: sent.name.trim(), settings: Object.fromEntries(Object.entries(sent.settings ?? {}).filter(([k]) => !secrets.includes(k))), groupMode: sent.groupMode ?? row.groupMode,
      identity: sent.identity ?? row.identity, secretSettings: [...new Set([...(row.secretSettings as string[]), ...given])].sort(), updatedAt: new Date().toISOString(),
    })!;
    return HttpResponse.json(view);
  },
  'GET /api/v1/workspaces/{workspace}/channels/{channel}': (_r, p) => {
    const row = db.find('channels', p.channel!, p.workspace);
    if (!row) return problem('studio.not_found', 'There is no such channel.');
    const { workspace: _w, ...view } = row;
    return HttpResponse.json(view);
  },
  'DELETE /api/v1/workspaces/{workspace}/channels/{channel}': (_r, p) =>
    (db.remove('channels', p.channel!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'There is no such channel.')),
  'POST /api/v1/workspaces/{workspace}/channels/{channel}:enable': (_r, p) => {
    const row = db.find('channels', p.channel!, p.workspace);
    if (!row) return problem('studio.not_found', 'There is no such channel.');
    const platform = db.find('channelPlatforms', String(row.platform));
    const required = ((platform?.configSchema as { required?: string[] } | undefined)?.required ?? []);
    const missing = required.filter((r) => !(row.secretSettings as string[]).includes(r) && !(r in (row.settings as Record<string, unknown>)));
    if (missing.length > 0) {
      return problem('studio.channel.refused', 'The platform refused the channel\'s settings.', 422, { errors: missing.map((m) => ({ field: `settings.${m}`, code: 'refused', message: `${m} is missing.` })) });
    }
    const now = new Date().toISOString();
    const { workspace: _w, ...view } = db.update('channels', row.id, { enabled: true, runtime: { state: 'connected', updatedAt: now, connectedAt: now }, updatedAt: now })!;
    return HttpResponse.json(view);
  },
  'POST /api/v1/workspaces/{workspace}/channels/{channel}:disable': (_r, p) => {
    const row = db.find('channels', p.channel!, p.workspace);
    if (!row) return problem('studio.not_found', 'There is no such channel.');
    const now = new Date().toISOString();
    const { workspace: _w, ...view } = db.update('channels', row.id, { enabled: false, runtime: { state: 'idle', updatedAt: now }, updatedAt: now })!;
    return HttpResponse.json(view);
  },
  // An app by itself carries the form its live version declares on its Start node (`input`), which the list and the changes do not: the
  // node of type begin, its `inputs`, read as the server reads them (a field without a name left out, a type not said taken as text).
  'GET /api/v1/workspaces/{workspace}/apps/{app}': (_r, p) => {
    const app = appOf(p);
    if (!app) return problem('studio.not_found', 'It does not exist, or you may not see it.');
    const live = app.liveVersion === undefined || app.liveVersion === null ? undefined
      : db.list('versions').find((v) => v.design === (app.design as { id?: string } | undefined)?.id && Number(v.number) === Number(app.liveVersion));
    const begin = ((live?.document as { nodes?: { type?: string; config?: Record<string, unknown> }[] } | undefined)?.nodes ?? []).find((n) => n.type === 'begin');
    const declared = Array.isArray(begin?.config?.inputs) ? begin.config.inputs as Record<string, unknown>[] : [];
    const fields = declared.filter((f) => typeof f?.name === 'string' && f.name !== '').map((f) => ({
      name: f.name, type: typeof f.type === 'string' ? f.type : 'text', required: f.required === true,
      ...(typeof f.label === 'string' ? { label: f.label } : {}), ...(typeof f.description === 'string' ? { description: f.description } : {}),
      options: Array.isArray(f.options) ? f.options.filter((o) => typeof o === 'string') : [],
    }));
    return HttpResponse.json(fields.length === 0 ? app : { ...app, input: { version: Number(app.liveVersion), mode: typeof begin?.config?.mode === 'string' ? begin.config.mode : 'conversational', fields } });
  },
  'POST /api/v1/workspaces/{workspace}/apps/{app}/runs': async (request, p) => {
    const app = appOf(p);
    if (!app) return problem('studio.not_found', 'No such app.');
    if (!app.enabled) return problem('studio.app.disabled', `The app '${String(app.slug)}' is disabled.`, 409);
    const sent = await body(request) as { input?: { text?: string } };
    if (!sent.input?.text) return fieldError('input.text', 'The run needs input.text.');
    return runStream(`Done: ${sent.input.text}`, 0, { design: (app.design as { slug?: string }).slug, version: app.liveVersion, mode: 'live' });
  },
  'PATCH /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}': async (request, p) => {
    const row = db.find('sessions', p.session!, p.workspace);
    if (!row) return problem('studio.not_found', 'No such session.');
    const sent = await body(request) as { title?: string; pinned?: boolean };
    const { workspace: _w, app: _a, ...view } = db.update('sessions', row.id, {
      ...(typeof sent.title === 'string' ? { title: sent.title } : {}), ...(typeof sent.pinned === 'boolean' ? { pinned: sent.pinned } : {}),
    })!;
    return HttpResponse.json(view);
  },
  'DELETE /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}': (_r, p) =>
    (db.remove('sessions', p.session!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'No such session.')),
  'GET /api/v1/workspaces/{workspace}/webhook-subscriptions': (_r, p, url) => page(db.list('webhookSubscriptions', p.workspace), url),
  'POST /api/v1/workspaces/{workspace}/webhook-subscriptions': async (request, p) => {
    const sent = await body(request) as { url?: string; events?: string[]; description?: string; enabled?: boolean };
    if (!/^https:\/\//.test(sent.url ?? '')) return fieldError('url', 'The address is an https address.');
    if (!sent.events?.length) return fieldError('events', 'Choose at least one event.');
    const now = new Date().toISOString();
    const { workspace: _w, ...view } = db.insert('webhookSubscriptions', { id: crypto.randomUUID(), workspace: p.workspace, url: sent.url, events: sent.events, description: sent.description || null, enabled: sent.enabled ?? true, createdAt: now, updatedAt: now });
    return HttpResponse.json({ ...view, secret: `whsec_${Math.random().toString(36).slice(2)}` }, { status: 201 });
  },
  'PATCH /api/v1/workspaces/{workspace}/webhook-subscriptions/{id}': async (request, p) => {
    const row = db.find('webhookSubscriptions', p.id!, p.workspace);
    if (!row) return problem('studio.not_found', 'No such outbound webhook.');
    const sent = await body(request) as Record<string, unknown>;
    if (sent.url !== undefined && !/^https:\/\//.test(String(sent.url))) return fieldError('url', 'The address is an https address.');
    const { workspace: _w, ...view } = db.update('webhookSubscriptions', row.id, { ...sent, updatedAt: new Date().toISOString() })!;
    return HttpResponse.json(view);
  },
  'DELETE /api/v1/workspaces/{workspace}/webhook-subscriptions/{id}': (_r, p) =>
    (db.remove('webhookSubscriptions', p.id!) ? new Response(null, { status: 204 }) : problem('studio.not_found', 'No such outbound webhook.')),
  'POST /api/v1/workspaces/{workspace}/webhook-subscriptions/{id}:rotate': async (request, p) => {
    const row = db.find('webhookSubscriptions', p.id!, p.workspace);
    if (!row) return problem('studio.not_found', 'No such outbound webhook.');
    const { overlapSeconds = 86_400 } = await body(request) as { overlapSeconds?: number };
    const { workspace: _w, ...view } = db.update('webhookSubscriptions', row.id, { previousSecretExpiresAt: overlapSeconds > 0 ? new Date(Date.now() + overlapSeconds * 1000).toISOString() : null })!;
    return HttpResponse.json({ ...view, secret: `whsec_${Math.random().toString(36).slice(2)}` });
  },
  'GET /api/v1/workspaces/{workspace}/webhook-subscriptions/{id}/deliveries': (_r, p, url) =>
    page(db.list('webhookDeliveries').filter((d) => d.subscription === p.id).map(({ subscription: _s, ...d }) => d), url),
};
// The search of a workspace (L10, section 8; the command palette): the workspace's objects by name, slug or description, exact and prefix
// matches first, and a run by its whole identifier; refused as the server refuses a text, a kind or a limit it does not take.
const searchKinds = ['solution', 'design', 'app', 'tool', 'mcp_server', 'skill', 'prompt', 'run'];
function searchWorkspace(workspace: string, url: URL): Response {
  const invalid = (field: string, message: string) => problem('studio.validation', message, 400, { errors: [{ field, code: 'invalid', message }] });
  const text = (url.searchParams.get('q') ?? '').trim().toLowerCase();
  if (text.length === 0 || text.length > 200) return invalid('q', 'q is the text to search for, of 1 to 200 characters.');
  const wanted = (url.searchParams.get('kinds') ?? '').split(',').map((k) => k.trim()).filter(Boolean);
  const unknown = wanted.find((k) => !searchKinds.includes(k));
  if (unknown) return invalid('kinds', `'${unknown}' is not a kind. The kinds are ${searchKinds.join(', ')}.`);
  const limit = Number(url.searchParams.get('limit') ?? 20);
  if (!Number.isInteger(limit) || limit < 1 || limit > 50) return invalid('limit', 'limit is from 1 to 50.');
  const offset = Number(url.searchParams.get('cursor') ?? 0);
  if (!Number.isInteger(offset) || offset < 0) return invalid('cursor', 'cursor is the nextCursor of a page of this search.');
  // Exact, then a prefix, then a word's prefix, then anywhere: the best of the name, the slug and the description.
  const rank = (...values: unknown[]) => values.filter((v): v is string => typeof v === 'string' && v !== '').map((v) => v.toLowerCase())
    .reduce<number | null>((best, v) => {
      const r = v === text ? 0 : v.startsWith(text) ? 1 : v.split(/[\s\-_./]+/).some((w) => w.startsWith(text)) ? 2 : v.includes(text) ? 3 : null;
      return r !== null && (best === null || r < best) ? r : best;
    }, null);
  const found: { hit: Record<string, unknown>; rank: number; order: number }[] = [];
  const add = (kind: string, collection: string, view: (row: Row) => Record<string, unknown>) => {
    if (wanted.length > 0 && !wanted.includes(kind)) return;
    for (const row of db.list(collection, workspace)) {
      const r = rank(row.name, row.slug, row.description);
      if (r === null) continue;
      found.push({
        rank: r, order: searchKinds.indexOf(kind),
        hit: { kind, id: row.id, name: String(row.name ?? row.slug ?? row.id), ...(row.slug ? { slug: row.slug } : {}), ...(row.description ? { description: row.description } : {}), ...(row.updatedAt ? { updatedAt: row.updatedAt } : {}), ...view(row) },
      });
    }
  };
  const reference = (row: Row | undefined) => (row ? { id: row.id, slug: row.slug, name: row.name } : undefined);
  add('solution', 'solutions', () => ({}));
  add('design', 'designs', (d) => ({ type: d.kind, ...(reference(db.find('solutions', String(d.solution), workspace)) ? { solution: reference(db.find('solutions', String(d.solution), workspace)) } : {}) }));
  add('app', 'apps', (a) => {
    const design = a.design as { id?: string; slug?: string; solution?: string } | undefined;
    const solution = design?.solution ? db.find('solutions', design.solution, workspace) : undefined;
    return { type: a.kind, ...(design ? { design: { id: design.id, slug: design.slug } } : {}), ...(solution ? { solution: reference(solution) } : {}) };
  });
  add('tool', 'tools', (t) => ({ ...(t.source ? { type: t.source } : {}) }));
  add('mcp_server', 'mcp-servers', () => ({}));
  add('skill', 'skills', () => ({}));
  add('prompt', 'prompts', () => ({}));
  if (wanted.length === 0 || wanted.includes('run')) {
    const run = db.list('runs', workspace).find((r) => r.id.toLowerCase() === text);
    const app = run?.app as { id?: string; slug?: string } | undefined;
    if (run) {
      found.push({
        rank: 0, order: searchKinds.indexOf('run'),
        hit: { kind: 'run', id: run.id, name: run.id, type: run.status, ...(app ? { app: { id: app.id, slug: app.slug, name: db.find('apps', String(app.slug ?? app.id), workspace)?.name } } : {}), ...(run.startedAt ? { updatedAt: run.startedAt } : {}) },
      });
    }
  }
  const ordered = found.sort((a, b) => a.rank - b.rank || a.order - b.order || String(a.hit.name).localeCompare(String(b.hit.name)) || String(a.hit.id).localeCompare(String(b.hit.id))).map((f) => f.hit);
  const items = ordered.slice(offset, offset + limit);
  return HttpResponse.json({ items, ...(offset + items.length < ordered.length ? { nextCursor: String(offset + items.length) } : {}) });
}
doubles.unshift({ method: 'GET', ...compile('/api/v1/workspaces/{workspace}/search'), resolve: (params, url) => searchWorkspace(params.workspace!, url) });

for (const [served, resolver] of Object.entries(appRoutes).reverse()) {
  if (resolver === undefined) continue;
  const [method, path] = served.split(' ') as [Method, string];
  const route = { method, path, servedBy: 'T9.4' } as unknown as PendingRoute;
  doubles.unshift({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// Evaluation sets set up, their cases, a run saved as a case and an evaluation run cancelled (T11.5); the deployment's components and an audit
// export's file (T11.4): served by Studio; the mock answers them in mock mode with the server's rules and field errors. Put first, so that they
// answer before the shapes of the evaluation routes above.
const evaluationFieldError = (field: string, message: string) => problem('studio.validation', message, 400, { errors: [{ field, code: 'invalid', message }] });
const evaluationInvalid = (message: string) => problem('studio.evaluation.invalid', message, 400, { errors: [{ field: 'cases', code: 'invalid', message }] });
const evaluationGraders = ['coherence', 'fluency', 'relevance'];
const evaluationExpectKeys = ['status', 'endReason', 'tools', 'output', 'citations', 'maxCost', 'maxSteps', 'maxTokens'];
const evaluationSetOf = (p: Record<string, string>) => db.list('evaluationSets', p.workspace).find((s) => s.slug === p.set || s.id === p.set);
const evaluationCasesOf = (set: Row) => db.list('evaluationCases').filter((c) => c.set === set.id);
const evaluationSetView = ({ workspace: _w, ...s }: Row) => ({ graders: [], minPassRate: 1, createdAt: new Date().toISOString(), ...s, cases: evaluationCasesOf(s as Row).length });
const evaluationCaseView = ({ set: _s, ...c }: Row) => c;
/** A case in the component's form checked as the server checks it: what is wrong, in its words, or nothing. */
function evaluationCaseProblem(c: unknown, where: string): string | undefined {
  if (c === null || typeof c !== 'object' || Array.isArray(c)) return `${where}: a case is a JSON object.`;
  const given = c as Record<string, unknown>;
  const unknown = Object.keys(given).find((k) => !['id', 'input', 'history', 'tags', 'expect'].includes(k));
  if (unknown) return `${where}: '${unknown}' is not a key here; the keys are id, input, history, tags, expect.`;
  if (typeof given.id !== 'string' || given.id === '') return `${where}: a case has an 'id'.`;
  if (typeof given.input !== 'string') return `${where} ('${given.id}'): a case has an 'input', what the user says.`;
  const expect = given.expect as Record<string, unknown> | undefined;
  const wrong = expect && Object.keys(expect).find((k) => !evaluationExpectKeys.includes(k));
  if (wrong) return `${where} ('${given.id}') expect: '${wrong}' is not a key here; the keys are ${evaluationExpectKeys.join(', ')}.`;
  return undefined;
}
function addEvaluationCases(set: Row, cases: Record<string, unknown>[], replace: boolean, sourceRun?: string): Row[] | Response {
  const kept = replace ? [] : evaluationCasesOf(set);
  const taken = cases.find((c, i) => kept.some((k) => k.key === c.id) || cases.findIndex((x) => x.id === c.id) !== i);
  if (taken) return problem('studio.evaluation.case_exists', `The set has a case '${String(taken.id)}' already.`, 409);
  if (replace) for (const old of evaluationCasesOf(set)) db.remove('evaluationCases', old.id);
  const added = cases.map((c) => db.insert('evaluationCases', {
    set: set.id, key: c.id, input: c.input, history: c.history ?? [], tags: c.tags ?? [], ...(c.expect ? { expect: c.expect } : {}), enabled: true, ...(sourceRun ? { sourceRun } : {}),
  }));
  db.update('evaluationSets', set.id, { cases: evaluationCasesOf(set).length });
  return added;
}
const evaluationRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/workspaces/{workspace}/evaluation-sets': (_r, p, url) => page(db.list('evaluationSets', p.workspace).map(evaluationSetView), url),
  'POST /api/v1/workspaces/{workspace}/evaluation-sets': async (request, p) => {
    const sent = await body(request) as { name?: string; slug?: string; solution?: string; design?: string; minPassRate?: number; graders?: string[] };
    const name = sent.name?.trim() ?? '';
    if (name.length === 0 || name.length > 200) return evaluationFieldError('name', "name is the set's name, of 1 to 200 characters.");
    if (!sent.solution || !sent.design) return evaluationFieldError('design', 'design is the design the set evaluates: solution with design, or design as solution/design.');
    const slug = sent.slug?.trim() ?? name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '');
    if (!/^[a-z][a-z0-9]*(-[a-z0-9]+)*$/.test(slug) || slug.length > 60) return evaluationFieldError('slug', 'slug is lower-case letters, digits and single hyphens, beginning with a letter, of at most 60 characters.');
    if (sent.minPassRate !== undefined && (sent.minPassRate < 0 || sent.minPassRate > 1)) return evaluationFieldError('minPassRate', 'minPassRate is the share of cases a run must pass, from 0 to 1.');
    const unknown = (sent.graders ?? []).find((g) => !evaluationGraders.includes(g));
    if (unknown) return evaluationFieldError('graders', `'${unknown}' is not a grader; the graders are ${evaluationGraders.join(', ')}.`);
    const solution = db.find('solutions', sent.solution, p.workspace);
    const design = solution && db.list('designs', p.workspace).find((d) => d.slug === sent.design && d.solution === solution.id);
    if (!solution || !design) return problem('studio.not_found', 'There is no such design.');
    if (db.list('evaluationSets', p.workspace).some((s) => s.slug === slug)) return problem('studio.evaluation.set_exists', `The workspace has an evaluation set '${slug}' already.`, 409);
    const row = db.insert('evaluationSets', {
      workspace: p.workspace, slug, name, design: design.slug, designId: design.id, solution: solution.slug, cases: 0, graders: sent.graders ?? [], minPassRate: sent.minPassRate ?? 1,
      createdAt: new Date().toISOString(),
    });
    return HttpResponse.json(evaluationSetView(row), { status: 201 });
  },
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}': (_r, p) => {
    const set = evaluationSetOf(p);
    return set ? HttpResponse.json(evaluationSetView(set)) : problem('studio.not_found', 'There is no such evaluation set.');
  },
  'PATCH /api/v1/workspaces/{workspace}/evaluation-sets/{set}': async (request, p) => {
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const sent = await body(request) as { name?: string; minPassRate?: number; graders?: string[] };
    if (sent.name !== undefined && (sent.name.trim().length === 0 || sent.name.trim().length > 200)) return evaluationFieldError('name', "name is the set's name, of 1 to 200 characters.");
    if (sent.minPassRate !== undefined && (sent.minPassRate < 0 || sent.minPassRate > 1)) return evaluationFieldError('minPassRate', 'minPassRate is the share of cases a run must pass, from 0 to 1.');
    const unknown = (sent.graders ?? []).find((g) => !evaluationGraders.includes(g));
    if (unknown) return evaluationFieldError('graders', `'${unknown}' is not a grader; the graders are ${evaluationGraders.join(', ')}.`);
    const changed = db.update('evaluationSets', set.id, {
      ...(sent.name !== undefined ? { name: sent.name.trim() } : {}), ...(sent.minPassRate !== undefined ? { minPassRate: sent.minPassRate } : {}), ...(sent.graders ? { graders: sent.graders } : {}),
    })!;
    return HttpResponse.json(evaluationSetView(changed));
  },
  'DELETE /api/v1/workspaces/{workspace}/evaluation-sets/{set}': (_r, p) => {
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const gates = (set.gates as string[] | undefined) ?? [];
    if (gates.length > 0) {
      return problem('studio.evaluation.set_in_use', `The set gates the live version of ${gates.join(', ')}: take it out of their gates first.`, 409, { details: { apps: gates.join(',') } });
    }
    for (const c of evaluationCasesOf(set)) db.remove('evaluationCases', c.id);
    for (const r of db.list('evaluationRuns').filter((x) => x.set === set.id)) db.remove('evaluationRuns', r.id);
    db.remove('evaluationSets', set.id);
    return new Response(null, { status: 204 });
  },
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases': (_r, p, url) => {
    const set = evaluationSetOf(p);
    return set ? page(evaluationCasesOf(set).map(evaluationCaseView), url) : problem('studio.not_found', 'There is no such evaluation set.');
  },
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases': async (request, p) => {
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const sent = await body(request);
    const wrong = evaluationCaseProblem(sent, 'the case');
    if (wrong) return evaluationInvalid(wrong);
    const added = addEvaluationCases(set, [sent], false);
    return added instanceof Response ? added : HttpResponse.json(evaluationCaseView(added[0]!), { status: 201 });
  },
  // A case put in the place of one the set has, as EvaluationService.ReplaceCaseAsync: the body of adding one with `enabled` beside it; what
  // is left out of history, tags and expect is cleared; without `id` the case keeps its identifier, and without `enabled` whether it runs.
  'PUT /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases/{key}': async (request, p) => {
    const sent: unknown = await body(request);
    if (sent === null || typeof sent !== 'object' || Array.isArray(sent)) return evaluationFieldError('id', 'A case is a JSON object: {"id", "input", "history", "tags", "expect", "enabled"}.');
    const { enabled, ...given } = sent as Record<string, unknown>;
    if (enabled !== undefined && typeof enabled !== 'boolean') return evaluationFieldError('enabled', 'enabled is true or false: whether a run of the set runs the case.');
    const set = evaluationSetOf(p);
    const found = set && evaluationCasesOf(set).find((c) => c.key === p.key);
    if (!set || !found) return problem('studio.not_found', 'The set has no such case.');
    const form = { id: found.key, ...given };
    const wrong = evaluationCaseProblem(form, 'the case');
    if (wrong) return evaluationInvalid(wrong);
    if (evaluationCasesOf(set).some((c) => c.id !== found.id && c.key === form.id)) {
      return problem('studio.evaluation.case_exists', `The set has a case '${String(form.id)}' already.`, 409, { details: { case: String(form.id) } });
    }
    const changed = db.update('evaluationCases', found.id, {
      key: form.id, input: given.input, history: given.history ?? [], tags: given.tags ?? [], expect: given.expect ?? undefined, enabled: enabled ?? found.enabled,
    })!;
    return HttpResponse.json(evaluationCaseView(changed));
  },
  'DELETE /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases/{key}': (_r, p) => {
    const set = evaluationSetOf(p);
    const found = set && evaluationCasesOf(set).find((c) => c.key === p.key);
    if (!set || !found) return problem('studio.not_found', 'The set has no such case.');
    db.remove('evaluationCases', found.id);
    db.update('evaluationSets', set.id, { cases: evaluationCasesOf(set).length });
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:import': async (request, p) => {
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const { text, replace } = await body(request) as { text?: string; replace?: boolean };
    if (!text) return evaluationFieldError('text', 'text is the text of a .json or .jsonl file of cases, of at most 10 MB.');
    let cases: unknown[];
    try {
      const whole: unknown = JSON.parse(text);
      cases = Array.isArray(whole) ? whole : ((whole as { cases?: unknown[] }).cases ?? [whole]);
    } catch {
      try {
        cases = text.split(/\r?\n/).filter((l) => l.trim() !== '').map((l) => JSON.parse(l) as unknown);
      } catch {
        return evaluationInvalid('The file is neither a JSON set nor JSON Lines of cases.');
      }
    }
    for (const [i, c] of cases.entries()) {
      const wrong = evaluationCaseProblem(c, `line ${i + 1}`);
      if (wrong) return evaluationInvalid(wrong);
    }
    const added = addEvaluationCases(set, cases as Record<string, unknown>[], replace === true);
    return added instanceof Response ? added : HttpResponse.json({ imported: added.length, cases: evaluationCasesOf(set).length });
  },
  'GET /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:export': (_r, p, url) => {
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const cases = evaluationCasesOf(set).map(({ key, input, history, tags, expect }) => ({ id: key, input, ...(Array.isArray(history) && history.length ? { history } : {}), ...(Array.isArray(tags) && tags.length ? { tags } : {}), ...(expect ? { expect } : {}) }));
    const json = url.searchParams.get('format') === 'json';
    const text = json ? JSON.stringify({ name: set.name, graders: set.graders ?? [], cases }, null, 2) : cases.map((c) => JSON.stringify(c)).join('\n');
    return new Response(text, { headers: { 'Content-Type': json ? 'application/json' : 'application/x-ndjson', 'Content-Disposition': `attachment; filename=${String(set.slug)}.${json ? 'json' : 'jsonl'}` } });
  },
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/cases:from-run': async (request, p) => {
    const sent = await body(request) as { run?: string; key?: string; input?: string; expect?: Record<string, unknown>; tags?: string[] };
    if (!sent.run) return evaluationFieldError('run', 'run is the run to make a case of.');
    const set = evaluationSetOf(p);
    if (!set) return problem('studio.not_found', 'There is no such evaluation set.');
    const run = db.find('runs', sent.run, p.workspace);
    if (!run) return problem('studio.not_found', 'There is no such run.');
    if ((run.design as { slug?: string } | undefined)?.slug !== set.design) return evaluationFieldError('run', "The run is of another design than the set's.");
    const input = sent.input ?? (run.input as string | undefined);
    if (!input) return evaluationFieldError('input', "Studio does not keep this run's input: give it as input.");
    const expect = sent.expect ?? { status: run.status === 'failed' ? 'Failed' : 'Completed' };
    const wrong = evaluationCaseProblem({ id: sent.key ?? `run-${sent.run}`, input, expect }, 'the case');
    if (wrong) return evaluationInvalid(wrong);
    const added = addEvaluationCases(set, [{ id: sent.key?.trim() || `run-${sent.run}`, input, tags: sent.tags ?? [], expect }], false, sent.run);
    return added instanceof Response ? added : HttpResponse.json(evaluationCaseView(added[0]!), { status: 201 });
  },
  'POST /api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}:cancel': (_r, p) => {
    const run = db.find('evaluationRuns', p.run!);
    if (!run) return problem('studio.not_found', 'No such run.');
    if (run.state === 'running' || run.state === 'queued') db.update('evaluationRuns', run.id, { state: 'cancelled', result: 'Cancelled.' });
    const { set: _s, reads: _r2, ...view } = db.find('evaluationRuns', p.run!)!;
    return HttpResponse.json(view, { status: 202 });
  },
  'GET /api/v1/workspaces/{workspace}/system/components': () => HttpResponse.json({ items: [
    { id: 'prism-agents', name: 'Prism-Agents', available: true, reachable: true, supported: true, version: '3.4.1' },
    { id: 'prism-workflow', name: 'Prism AI Workflow', available: true, reachable: true, supported: true, version: '2.1.0' },
    { id: 'prism-gateway', name: 'Prism Gateway', available: true, reachable: true, supported: true, version: '1.9.2' },
    { id: 'prism-rag', name: 'Prism-RAG', available: true, reachable: true, supported: true, version: '5.0.3' },
  ] }),
  'GET /api/v1/workspaces/{workspace}/exports/{file}': (_r, p) => {
    const id = p.file!.endsWith('.jsonl') ? p.file!.slice(0, -6) : '';
    const operation = id ? db.find('operations', id, p.workspace) : undefined;
    if (!operation || Number(operation.done ?? 0) < 3) return problem('studio.not_found', 'There is no such export, or it has expired.');
    const text = db.list('audit', p.workspace).map(({ workspace: _w, ...a }) => JSON.stringify(a)).join('\n');
    return new Response(text, { headers: { 'Content-Type': 'application/x-ndjson', 'Content-Disposition': `attachment; filename=audit-${String(p.workspace)}-${id}.jsonl` } });
  },
};
for (const [served, resolver] of Object.entries(evaluationRoutes).reverse()) {
  if (resolver === undefined) continue;
  const [method, path] = served.split(' ') as [Method, string];
  const route = { method, path, servedBy: path.includes('evaluation-sets') ? 'T11.5' : 'T11.4' } as unknown as PendingRoute;
  doubles.unshift({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// A person's notifications (T11.2), grants on resources (T4.3), the workspace's own package (T12.1) and a person's data (T11.6): served by Studio;
// the mock answers them in mock mode with the server's rules of role and its field errors. Put first, so that they answer before the shapes of
// the lists above. The caller's role is the one the mock's person holds in the workspace.
const sharingRole = (workspace?: string) => (db.list('me')[0]!.workspaces as { slug: string; role: string }[]).find((w) => w.slug === workspace)?.role;
const sharingAdmin = (workspace?: string) => ['admin', 'owner'].includes(sharingRole(workspace) ?? '');
const sharingRefused = (detail: string) => problem('studio.auth.forbidden', detail);
const sharingField = (field: string, message: string, code = 'invalid', status = 400) => problem('studio.validation', message, status, { errors: [{ field, code, message }] });
const grantKinds = ['solution', 'design', 'app', 'tool', 'mcp_server', 'skill', 'prompt', 'sandbox_profile', 'context_binding'];
type MockGrant = Row & { resource: { kind: string; id: string }; subject: { kind: string; id: string; name: string }; role: string };
const grantsOf = (workspace?: string) => db.list('grants', workspace) as MockGrant[];
const grantView = ({ workspace: _w, ...g }: Row) => g;
/** An administrator or the owner grants on anything; whoever holds Owner on the resource by a grant grants on it. */
const mayGrant = (workspace: string | undefined, kind?: string, id?: string) => sharingAdmin(workspace) || (sharingRole(workspace) !== undefined && kind !== undefined
  && grantsOf(workspace).some((g) => g.resource.kind === kind && g.resource.id === id && g.subject.kind === 'user' && g.subject.id === db.list('me')[0]!.id && g.role === 'owner'));
const notificationPage = (workspace: string | undefined, limit = 50) => {
  const mine = db.list('notifications', workspace).filter((n) => n.user === db.list('me')[0]!.id).sort((a, b) => String(b.createdAt).localeCompare(String(a.createdAt)));
  return { items: mine.slice(0, Math.min(200, Math.max(1, limit))).map(({ workspace: _w, user: _u, ...n }) => n), unread: mine.filter((n) => !n.readAt && !n.done).length };
};
const decodePackage = (blob: string | undefined) => JSON.parse(decodeURIComponent(escape(atob(blob ?? '')))) as {
  format?: string; solutions?: { slug?: string; name?: string; description?: string; designs?: Row[] }[]; requires?: { models?: string[]; credentials?: string[]; capabilities?: string[] };
};
/** A person's request one step further on each read (queued, running, then ended), so that a test follows it without waiting. A subject that
 *  holds "fail" ends failed, with the part that did not do its share. An export says what it does not hold, as the components' parts do. */
function privacyView(row: Row): Record<string, unknown> {
  const reads = Number(row.reads ?? 0);
  const failing = String(row.subject).includes('fail');
  const state = reads === 0 ? 'queued' : reads === 1 ? 'running' : failing ? 'failed' : 'succeeded';
  const ended = reads >= 2;
  const deleting = row.kind === 'delete';
  const report = !ended ? [] : [
    { part: 'workspaces', count: deleting ? Number(row.removed ?? 0) : 2 },
    { part: 'apps', count: 3 },
    failing ? { part: 'prism-agents', count: 0, error: 'Prism-Agents did not answer.' } : { part: 'prism-agents', count: deleting ? 1 : 0 },
    { part: 'prism-rag', count: 0 },
  ];
  return {
    id: row.id, subject: row.subject, kind: row.kind, state, createdAt: row.createdAt, report,
    export: ended && !deleting ? {
      workspaces: [{ membership: 'builder', joinedAt: row.createdAt }, { grant: 'solution', resource: 'sol_support', role: 'editor' }], apps: [{ session: 'ses_1', messages: 3 }],
      'prism-agents': { runs: [], notIncluded: ["Prism-Agents' own sessions and memory of the person are not included: the agent plane reads none of them by person. The transcripts Studio keeps of their conversations are in the part 'apps'."] },
      'prism-rag': { bindings: [], notIncluded: ["The documents the person uploaded are not included: Prism-RAG lists a dataset's documents without saying them by who uploaded them, and has no export of a person's data."] },
    } : null,
    error: ended && failing ? 'Not every part did its share: prism-agents' : null,
    completedAt: ended ? String(row.completedAt ?? new Date().toISOString()) : null,
    requestedBy: row.requestedBy ?? `user:${db.list('me')[0]!.id}`,
  };
}
const sharingRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/workspaces/{workspace}/notifications': (_r, p, url) => HttpResponse.json(notificationPage(p.workspace, Number(url.searchParams.get('limit') ?? 50))),
  'POST /api/v1/workspaces/{workspace}/notifications:read': async (request, p) => {
    const { ids } = await body(request) as { ids?: string[] | null };
    if (Array.isArray(ids) && ids.length > 200) return sharingField('ids', 'At most 200 notifications are marked read at once.', 'too_many');
    const now = new Date().toISOString();
    for (const n of db.list('notifications', p.workspace)) {
      if (n.user === db.list('me')[0]!.id && !n.readAt && (!Array.isArray(ids) || ids.includes(n.id))) db.update('notifications', n.id, { readAt: now });
    }
    return HttpResponse.json(notificationPage(p.workspace));
  },
  'GET /api/v1/workspaces/{workspace}/notifications/settings': (_r, p) => HttpResponse.json({ email: db.find('notificationSettings', p.workspace!)?.email !== false }),
  'PUT /api/v1/workspaces/{workspace}/notifications/settings': async (request, p) => {
    const { email } = await body(request) as { email?: boolean | null };
    if (typeof email !== 'boolean') return sharingField('email', 'email is true or false.', 'required');
    if (db.find('notificationSettings', p.workspace!)) db.update('notificationSettings', p.workspace!, { email });
    else db.insert('notificationSettings', { id: p.workspace!, workspace: p.workspace, email });
    return HttpResponse.json({ email });
  },
  'GET /api/v1/workspaces/{workspace}/grants': (_r, p, url) => {
    const kind = url.searchParams.get('resourceKind') || undefined;
    const id = url.searchParams.get('resourceId') || undefined;
    const on = kind !== undefined && id !== undefined;
    if (!mayGrant(p.workspace, on ? kind : undefined, on ? id : undefined)) {
      return sharingRefused(on ? 'Only an administrator, the owner, or an owner of the resource reads its grants.' : 'Only an administrator or the owner reads every grant.');
    }
    return HttpResponse.json({ items: grantsOf(p.workspace).filter((g) => !on || (g.resource.kind === kind && g.resource.id === id)).map(grantView) });
  },
  'POST /api/v1/workspaces/{workspace}/grants': async (request, p) => {
    const sent = await body(request) as { resourceKind?: string; resourceId?: string; subjectKind?: string; subjectId?: string; role?: string };
    if (!sent.resourceKind || !grantKinds.includes(sent.resourceKind)) return sharingField('resourceKind', `A resource is one of: ${grantKinds.join(', ')}.`);
    const resourceId = sent.resourceId?.trim() ?? '';
    if (resourceId === '' || resourceId.length > 200) return sharingField('resourceId', "A resource's id has 1 to 200 characters.");
    if (!mayGrant(p.workspace, sent.resourceKind, resourceId)) return sharingRefused('Only an administrator, the owner, or an owner of the resource grants on it.');
    if (sent.subjectKind !== 'user' && sent.subjectKind !== 'group') return sharingField('subjectKind', 'A grant is to a user or a group.');
    if (!sent.subjectId) return sharingField('subjectId', 'A subject is named by its id.');
    if (!['reader', 'editor', 'owner'].includes(sent.role ?? '')) return sharingField('role', "A grant's role is reader, editor or owner.");
    const member = db.list('members', p.workspace).find((m) => (m.person as { id: string }).id === sent.subjectId);
    const group = db.list('groups', p.workspace).find((g) => g.id === sent.subjectId);
    if (sent.subjectKind === 'user' && !member) return sharingField('subjectId', 'A grant to a person needs them to be a member of the workspace.', 'not_a_member');
    if (sent.subjectKind === 'group' && !group) return sharingField('subjectId', 'There is no such directory group.', 'unknown');
    const name = sent.subjectKind === 'user' ? (member!.person as { name: string }).name : String(group!.name);
    const held = grantsOf(p.workspace).find((g) => g.resource.kind === sent.resourceKind && g.resource.id === resourceId && g.subject.kind === sent.subjectKind && g.subject.id === sent.subjectId);
    const changes = { role: sent.role, grantedBy: `user:${db.list('me')[0]!.id}`, grantedAt: new Date().toISOString() };
    const row = held ? db.update('grants', held.id, changes)! : db.insert('grants', {
      id: crypto.randomUUID(), workspace: p.workspace, resource: { kind: sent.resourceKind, id: resourceId }, subject: { kind: sent.subjectKind, id: sent.subjectId, name }, ...changes,
    });
    return HttpResponse.json(grantView(row), { status: 201 });
  },
  'DELETE /api/v1/workspaces/{workspace}/grants/{grant}': (_r, p) => {
    const row = grantsOf(p.workspace).find((g) => g.id === p.grant);
    if (!row) return problem('studio.not_found', 'There is no such grant.');
    if (!mayGrant(p.workspace, row.resource.kind, row.resource.id)) return sharingRefused('Only an administrator, the owner, or an owner of the resource removes a grant on it.');
    db.remove('grants', row.id);
    return new Response(null, { status: 204 });
  },
  'POST /api/v1/workspaces/{workspace}/package:export': (_r, p) => {
    if (!sharingAdmin(p.workspace)) return sharingRefused('Only an administrator or the owner exports or imports the whole workspace.');
    const solutions = db.list('solutions', p.workspace).map((s) => ({
      slug: s.slug, name: s.name, description: s.description,
      designs: db.list('designs', p.workspace, { solution: s.id }).map(({ workspace: _w, id: _i, solution: _s, ...d }) => d),
    }));
    const requires = { capabilities: [], models: db.list('models', p.workspace).slice(0, 1).map((m) => m.id), credentials: db.list('tool-credentials', p.workspace).map((c) => String(c.name ?? c.id)), contextBindings: [] };
    const file = JSON.stringify({ format: 'prism-workspace', version: 1, workspace: p.workspace, solutions, requires, settings: { retention: db.find('retention', p.workspace!) } });
    const blob = btoa(unescape(encodeURIComponent(file)));
    return HttpResponse.json({
      id: `op_${Date.now().toString(36)}`, kind: 'workspace-export', state: 'succeeded', progress: 1,
      result: { fileName: `${String(p.workspace)}.prism-workspace.zip`, contentType: 'application/zip', blob, sizeBytes: file.length, requires },
    }, { status: 202 });
  },
  'POST /api/v1/workspaces/{workspace}/package:import': async (request, p) => {
    if (!sharingAdmin(p.workspace)) return sharingRefused('Only an administrator or the owner exports or imports the whole workspace.');
    const sent = await body(request) as { blob?: string; mapping?: { models?: Record<string, string>; credentials?: Record<string, string> } | null };
    let parsed: ReturnType<typeof decodePackage>;
    try {
      parsed = decodePackage(sent.blob);
    } catch {
      return problem('studio.design.unreadable', 'The file is not a package this Studio reads.', 422);
    }
    if (parsed.format !== 'prism-workspace') return problem('studio.design.unreadable', 'The file is not a package this Studio reads.', 422);
    const missing = [
      ...(parsed.requires?.capabilities ?? []).filter((c) => c !== 'context' && c !== 'sandbox').map((c) => ({ field: `capability:${c}`, code: 'missing', message: `the capability '${c}', which this deployment does not offer` })),
      ...(parsed.requires?.models ?? []).filter((m) => { const to = sent.mapping?.models?.[m] ?? m; return to !== 'default' && !db.find('models', to, p.workspace); })
        .map((m) => ({ field: `model:${m}`, code: 'unmapped', message: `the model '${m}', which the workspace's models do not resolve` })),
      ...(parsed.requires?.credentials ?? []).filter((c) => !hasSecret(sent.mapping?.credentials?.[c] ?? c, p.workspace))
        .map((c) => ({ field: `credential:${c}`, code: 'unmapped', message: `the credential or secret '${c}', which the workspace does not have` })),
    ];
    if (missing.length > 0) {
      return problem('studio.import.unmapped', `The package needs what this workspace does not have: ${missing.map((m) => m.message).join('; ')}. Map each to what the workspace has, or add it, and import again.`, 422,
        { errors: missing, details: { missing: missing.map((m) => m.field).join(',') } });
    }
    const taken = (parsed.solutions ?? []).find((s) => db.find('solutions', String(s.slug), p.workspace));
    if (taken) return sharingField('solution', `The workspace has a solution '${String(taken.slug)}' already.`, 'taken');
    const now = new Date().toISOString();
    const made: string[] = [];
    const designs: string[] = [];
    for (const s of parsed.solutions ?? []) {
      const solution = db.insert('solutions', { workspace: p.workspace, slug: String(s.slug), name: s.name ?? String(s.slug), description: s.description, designs: (s.designs ?? []).length, apps: 0, updatedAt: now, updatedBy: person() });
      made.push(String(solution.slug));
      for (const d of s.designs ?? []) {
        const { id: _id, ...rest } = d;
        db.insert('designs', {
          draftRevision: 1, documentHash: `h-import-${Date.now()}`, document: { schemaVersion: '2.0', kind: rest.kind, settings: {}, variables: {}, nodes: [], edges: [], layout: {} },
          ...rest, workspace: p.workspace, solution: solution.id, updatedAt: now, updatedBy: person(),
        });
        designs.push(`${String(solution.slug)}/${String(d.slug)}`);
      }
    }
    const credentials = parsed.requires?.credentials ?? [];
    return HttpResponse.json({
      id: `op_${Date.now().toString(36)}`, kind: 'workspace-import', state: 'succeeded', progress: 1,
      result: { solution: made[0] ?? null, solutions: made, designs, catalogue: { created: [], kept: credentials.map((c) => `credential:${sent.mapping?.credentials?.[c] ?? c}`) } },
    }, { status: 202 });
  },
  'POST /api/v1/workspaces/{workspace}/privacy/requests': async (request, p) => {
    if (!sharingAdmin(p.workspace)) return sharingRefused("Only an administrator or the owner asks for a person's data.");
    const sent = await body(request) as { subject?: string | null; kind?: string | null };
    if (!sent.subject || sent.subject.length > 200 || /\s/.test(sent.subject)) return sharingField('subject', "subject is the person: user:<id>, or a visitor's identifier.");
    if (sent.kind !== 'export' && sent.kind !== 'delete') return sharingField('kind', 'kind is export or delete.');
    let removed = 0;
    if (sent.kind === 'delete' && !sent.subject.includes('fail')) {
      // The Workspaces module's part: the grants made to the person, and their membership unless they own the workspace.
      const who = sent.subject.replace(/^user:/, '');
      for (const g of grantsOf(p.workspace).filter((x) => x.subject.kind === 'user' && x.subject.id === who)) { db.remove('grants', g.id); removed += 1; }
      for (const m of db.list('members', p.workspace).filter((x) => (x.person as { id: string }).id === who && x.role !== 'owner')) { db.remove('members', m.id); removed += 1; }
    }
    const row = db.insert('privacyRequests', { id: crypto.randomUUID(), workspace: p.workspace, subject: sent.subject, kind: sent.kind, reads: 0, removed, createdAt: new Date().toISOString() });
    return HttpResponse.json(privacyView(row), { status: 202, headers: { Location: `/api/v1/workspaces/${String(p.workspace)}/operations/${row.id}` } });
  },
  // The workspace's requests, the newest first, a page at a time, each without what an export holds; reading the list moves no request on.
  'GET /api/v1/workspaces/{workspace}/privacy/requests': (_r, p, url) => {
    if (!sharingAdmin(p.workspace)) return sharingRefused("Only an administrator or the owner reads people's requests.");
    const subject = url.searchParams.get('subject');
    const cursor = url.searchParams.get('cursor');
    if (subject !== null && subject.length > 200) return sharingField('subject', "subject is the person: user:<id>, or a visitor's identifier.");
    const limit = Math.min(200, Math.max(1, Number(url.searchParams.get('limit') ?? 50) || 50));
    // Newest first; requests of the same instant in the order they were asked, the later first.
    const rows = db.list('privacyRequests', p.workspace).map((r, i) => ({ r, i })).filter(({ r }) => !subject || r.subject === subject)
      .sort((a, b) => String(b.r.createdAt).localeCompare(String(a.r.createdAt)) || b.i - a.i).map(({ r }) => r);
    const from = cursor ? rows.findIndex((r) => r.id === cursor) + 1 : 0;
    if (cursor && from === 0) return sharingField('cursor', 'The cursor is not one a page of requests gave: start again from the first page.');
    const page = rows.slice(from, from + limit);
    return HttpResponse.json({ items: page.map((r) => ({ ...privacyView(r), export: null })), nextCursor: rows.length > from + limit ? page[page.length - 1]!.id : null });
  },
  'GET /api/v1/workspaces/{workspace}/privacy/requests/{id}': (_r, p) => {
    if (!sharingAdmin(p.workspace)) return sharingRefused("Only an administrator or the owner reads a person's requests.");
    const row = db.list('privacyRequests', p.workspace).find((r) => r.id === p.id);
    if (!row) return problem('studio.not_found', 'There is no such request.');
    return HttpResponse.json(privacyView(db.update('privacyRequests', row.id, { reads: Number(row.reads ?? 0) + 1 })!));
  },
};
for (const [served, resolver] of Object.entries(sharingRoutes).reverse()) {
  if (resolver === undefined) continue;
  const [method, path] = served.split(' ') as [Method, string];
  const servedBy = path.includes('notifications') ? 'T11.2' : path.includes('grants') ? 'T4.3' : path.includes('package:') ? 'T12.1' : 'T11.6';
  const route = { method, path, servedBy } as unknown as PendingRoute;
  doubles.unshift({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
}

// The directory as the operator reads it (T4.3; L08, section 3.2): the groups the identity providers sent, each with the role it holds in a
// workspace, the provisioning (SCIM) tokens and the SCIM address; every account, and the deployment's health for the operator; and where
// the launcher script is, with its hash (T9.2). Served by Studio; the mock answers them in mock mode with the server's rules: the
// operator alone, a name of 1 to 100 characters, an expiry in the future, the secret and the SCIM address answered once, a revoked token kept
// in the list.
const directoryOperator = () => db.list('me')[0]!.isOperator === true;
const directoryRefused = () => problem('studio.auth.forbidden', "Only the deployment's operator may do this.");
const directoryField = (field: string, message: string) => problem('studio.validation', message, 400, { errors: [{ field, code: 'invalid', message }] });
const scimSecret = (length: number) => Array.from({ length }, () => 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'[Math.floor(Math.random() * 56)]).join('');
// Accounts as the operator reads and changes them (design 12, section 6.13), with the server's rules: the operator alone; an account that is
// deleted is not there to change; an operator does not disable, reset, demote or delete their own account; the deployment keeps an active
// operator; an account that alone owns a workspace is not deleted; and what stops an account signing in, or changes what it is, ends its sessions.
const directoryOwn = (user: Row) => user.id === db.list('me')[0]!.id;
const directoryOwnAccount = () => problem('studio.user.own_account', 'This is your own account: another operator makes this change.', 409);
const directoryNoUser = () => problem('studio.user.not_found', 'There is no such account.', 404);
const directoryLastOperator = (user: Row) => user.isOperator === true && user.state === 'active'
  && !db.list('adminUsers').some((other) => other.id !== user.id && other.isOperator === true && other.state === 'active');
const directoryKeepsOperator = () => problem('studio.user.last_platform_admin', 'The deployment must keep an active operator: make another user one first.', 409);
/** A change of an account that is not deleted, answered with the account as it now is. */
function directoryChange(id: string | undefined, change: (user: Row) => Response | Record<string, unknown>): Response {
  if (!directoryOperator()) return directoryRefused();
  const user = db.list('adminUsers').find((u) => u.id === id && u.state !== 'deleted');
  if (!user) return directoryNoUser();
  const changes = change(user);
  return changes instanceof Response ? changes : HttpResponse.json(db.update('adminUsers', user.id, changes));
}
const directoryComponents = [
  { id: 'prism-agents', name: 'Prism-Agents', version: '3.4.1', required: true },
  { id: 'prism-workflow', name: 'Prism AI Workflow', version: '2.1.0', required: true },
  { id: 'prism-gateway', name: 'Prism Gateway', version: '1.9.2', required: true },
  { id: 'prism-rag', name: 'Prism-RAG', version: '5.0.3', required: false },
];
const directoryRoutes: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/admin/users': (_r, _p, url) => {
    if (!directoryOperator()) return directoryRefused();
    const state = url.searchParams.get('state') ?? '';
    if (!['', 'active', 'disabled', 'deleted'].includes(state)) return directoryField('state', 'A state is active, disabled or deleted.');
    const start = Number(url.searchParams.get('cursor') ?? 0);
    if (!Number.isInteger(start) || start < 0) return directoryField('cursor', 'cursor is the nextCursor of a page of this list.');
    const search = (url.searchParams.get('search') ?? '').trim().toLowerCase();
    const found = db.list('adminUsers')
      .filter((u) => (state === '' ? u.state !== 'deleted' : u.state === state))
      .filter((u) => search === '' || String(u.name).toLowerCase().includes(search) || String(u.email).toLowerCase().includes(search))
      .sort((a, b) => String(a.name).localeCompare(String(b.name)) || String(a.email).localeCompare(String(b.email)));
    const limit = Math.min(200, Math.max(1, Number(url.searchParams.get('limit') ?? 50)));
    const hasMore = start + limit < found.length;
    return HttpResponse.json({ items: found.slice(start, start + limit), nextCursor: hasMore ? String(start + limit) : null, total: found.length, hasMore });
  },
  'GET /api/v1/admin/users/{user}': (_r, p) => {
    if (!directoryOperator()) return directoryRefused();
    const user = db.list('adminUsers').find((u) => u.id === p.user);
    return user ? HttpResponse.json(user) : directoryNoUser();
  },
  'POST /api/v1/admin/users/{user}:disable': (_r, p) => directoryChange(p.user, (user) => {
    if (directoryOwn(user)) return directoryOwnAccount();
    if (user.state === 'disabled') return {};
    return directoryLastOperator(user) ? directoryKeepsOperator() : { state: 'disabled', sessions: 0 };
  }),
  'POST /api/v1/admin/users/{user}:enable': (_r, p) => directoryChange(p.user, () => ({ state: 'active' })),
  'POST /api/v1/admin/users/{user}:reset-mfa': (_r, p) => directoryChange(p.user, (user) => (directoryOwn(user)
    ? directoryOwnAccount()
    : { mfa: { enrolled: false, methods: [] }, sessions: 0 })),
  'POST /api/v1/admin/users/{user}:end-sessions': (_r, p) => directoryChange(p.user, () => ({ sessions: 0 })),
  'PUT /api/v1/admin/users/{user}/operator': (_r, p) => directoryChange(p.user, (user) => (user.isOperator === true ? {} : { isOperator: true, sessions: 0 })),
  'DELETE /api/v1/admin/users/{user}/operator': (_r, p) => directoryChange(p.user, (user) => {
    if (directoryOwn(user)) return directoryOwnAccount();
    if (user.isOperator !== true) return {};
    return directoryLastOperator(user) ? directoryKeepsOperator() : { isOperator: false, sessions: 0 };
  }),
  'DELETE /api/v1/admin/users/{user}': (_r, p) => {
    const answer = directoryChange(p.user, (user) => {
      if (directoryOwn(user)) return directoryOwnAccount();
      const owned = db.list('adminWorkspaces').filter((w) => (w.owners as string[]).length === 1 && (w.owners as string[])[0] === user.name).map((w) => `"${String(w.name)}"`);
      if (owned.length > 0) return problem('studio.account.owns_workspaces', `The account is the only owner of ${owned.join(', ')}. Make another member the owner of each, or delete them, first.`, 409);
      return directoryLastOperator(user) ? directoryKeepsOperator() : { state: 'deleted', sessions: 0 };
    });
    return answer.ok ? new Response(null, { status: 204 }) : answer;
  },
  // Health for the operator (L10, section 3.3): the components, and the checks of the deployment as a whole; no workspace's own checks.
  'GET /api/v1/admin/health': () => (directoryOperator()
    ? HttpResponse.json({
      status: 'healthy',
      checkedAt: new Date().toISOString(),
      components: directoryComponents.map((c) => ({ name: c.id, status: 'healthy', reachable: true, version: c.version, supported: true, required: c.required, affects: [] })),
      checks: [
        { name: 'audit-outbox', status: 'healthy', summary: 'No audit records are waiting to be written.', value: 0 },
        { name: 'artefact-reader', status: 'healthy', summary: 'Published versions can be read.' },
      ],
    })
    : directoryRefused()),
  'GET /api/v1/admin/components': () => (directoryOperator()
    ? HttpResponse.json({ items: directoryComponents.map((c) => ({ id: c.id, name: c.name, available: true, reachable: true, supported: true, version: c.version })) })
    : directoryRefused()),
  'GET /api/v1/admin/scim': (_r, _p, url) => (directoryOperator() ? HttpResponse.json({ scimBaseUrl: `${url.origin}/api/v1/scim/v2` }) : directoryRefused()),
  'GET /api/v1/admin/groups': () => (directoryOperator()
    ? HttpResponse.json([...db.list('directoryGroups')].sort((a, b) => String(a.displayName).localeCompare(String(b.displayName))))
    : directoryRefused()),
  'GET /api/v1/admin/scim/tokens': () => (directoryOperator()
    ? HttpResponse.json([...db.list('scimTokens')].sort((a, b) => String(b.createdAt).localeCompare(String(a.createdAt))))
    : directoryRefused()),
  'POST /api/v1/admin/scim/tokens': async (request, _p, url) => {
    if (!directoryOperator()) return directoryRefused();
    const sent = await body(request) as { name?: string | null; expiresAt?: string | null };
    const name = (sent.name ?? '').trim();
    if (name.length === 0 || name.length > 100) return directoryField('name', 'Enter a name of 1 to 100 characters.');
    if (sent.expiresAt && !(Date.parse(sent.expiresAt) > Date.now())) return directoryField('expiresAt', 'Choose a time in the future.');
    const prefix = scimSecret(12);
    const token = db.insert('scimTokens', { id: crypto.randomUUID(), name, prefix, createdAt: new Date().toISOString(), expiresAt: sent.expiresAt ?? null, lastUsedAt: null, revokedAt: null });
    return HttpResponse.json({ token, secret: `pst_${prefix}_${scimSecret(43)}`, scimBaseUrl: `${url.origin}/api/v1/scim/v2` }, { status: 201, headers: { Location: `/api/v1/admin/scim/tokens/${token.id}` } });
  },
  'DELETE /api/v1/admin/scim/tokens/{tokenId}': (_r, p) => {
    if (!directoryOperator()) return directoryRefused();
    const token = db.list('scimTokens').find((t) => t.id === p.tokenId);
    if (!token) return problem('studio.scim_token.not_found', 'There is no provisioning token with this id.', 404);
    if (!token.revokedAt) db.update('scimTokens', token.id, { revokedAt: new Date().toISOString() });
    return new Response(null, { status: 204 });
  },
  'GET /api/v1/public/launcher': () => HttpResponse.json({ src: '/api/v1/public/launcher.js', integrity: 'sha384-mockLauncherHashMockLauncherHashMockLauncherHashMockLauncherHash' }),
};
for (const [served, resolver] of Object.entries(directoryRoutes).reverse()) {
  if (resolver === undefined) continue;
  const [method, path] = served.split(' ') as [Method, string];
  const route = { method, path, servedBy: path.includes('launcher') ? 'T9.2' : 'T4.3' } as unknown as PendingRoute;
  doubles.unshift({ method, ...compile(path), resolve: (params, url, request) => resolver(request, params, url, route) });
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
  'PATCH /api/v1/workspaces/{workspace}/context-bindings/{binding}', 'DELETE /api/v1/workspaces/{workspace}/context-bindings/{binding}',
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

// The draft's events (T5.6), a flow's export as a workflow document (T12.1) and the workspace's own templates (T12.2); the mock keeps answering
// them in mock mode: an open stream that sends nothing, its own small document, and templates from its own small package.
const servedForDesignManagement = [
  ['GET /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/events', 'T5.6'],
  ['POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:export-workflow', 'T12.1'],
  ['POST /api/v1/workspaces/{workspace}/gallery', 'T12.2'],
  ['DELETE /api/v1/workspaces/{workspace}/gallery/{template}', 'T12.2'],
] as const;
for (const [served, servedBy] of servedForDesignManagement) {
  const [method, path] = served.split(' ') as [Method, string];
  const resolver = special[served] ?? generic;
  const route = { method, path, servedBy } as unknown as PendingRoute;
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
  'GET /api/v1/workspaces/{workspace}/models/quotas',
  'PUT /api/v1/workspaces/{workspace}/models/quotas',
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

/** The refusal of a workspace's routes to a person without a second factor, where the policy in force asks one (WorkspaceRequestMiddleware):
 *  every route under the workspace, and none of the account's, where one is set up. In the mock a person who has enrolled one has given it. */
function secondFactorRefusal(path: string): Response | undefined {
  const workspace = /^\/api\/v1\/workspaces\/([^/:]+)(?:\/|$)/.exec(path)?.[1];
  const row = workspace === undefined ? undefined : db.find('policies', decodeURIComponent(workspace));
  if (!row || mfaOf().enrolled || (policyView(row).effective as { requireSecondFactor?: boolean }).requireSecondFactor !== true) return undefined;
  return problem('studio.workspace.second_factor_required', "The workspace's policy asks for a second factor: set one up in your account, or sign in again with the one you have.", 403);
}

export function createHandlers(options: MockOptions = {}): HttpHandler[] {
  return [
    http.all('*', async ({ request }) => {
      const url = new URL(request.url);
      const refused = secondFactorRefusal(url.pathname);
      if (refused) return refused;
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
