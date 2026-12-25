// The mock server's handlers (L10, section 10). One router answers every route of api/pending.ts from the in-memory database: a list, an item,
// a create, a change and a delete by the shape of the path, and the few routes whose answers have their own form (the current user, the node
// catalogue, a draft, a stream). A route that has no behaviour yet answers studio.plane.unsupported naming the package that serves it, and
// each screen's package gives it one. Latency (200–800 ms in the browser) and failures on demand (?mock-fail=<code>) are simulated.
import { http, HttpResponse, type HttpHandler } from 'msw';
import { pendingRoutes, type Method, type PendingRoute } from '../api/pending';
import { db, type Row } from './db';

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

const parents: Record<string, string> = { solution: 'solution', app: 'app' };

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
export function runStream(text: string, pace = 0): Response {
  const encoder = new TextEncoder();
  const runId = `run_${Date.now().toString(36)}`;
  let seq = 0;
  const frame = (event: string, data: unknown) => {
    seq += 1;
    return encoder.encode(`id: ${seq}\nevent: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
  };
  const stream = new ReadableStream<Uint8Array>({
    async start(controller) {
      controller.enqueue(frame('run.started', { runId, design: 'intake', version: 8, mode: 'test' }));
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

type Resolver = (request: Request, params: Record<string, string>, url: URL, route: PendingRoute) => Promise<Response> | Response;

/** Routes whose answers have their own form. */
const special: Partial<Record<`${Method} ${string}`, Resolver>> = {
  'GET /api/v1/me': () => HttpResponse.json(db.list('me')[0]),
  'POST /api/v1/auth/sign-in': () => HttpResponse.json(db.list('me')[0]),
  'POST /api/v1/auth/sign-out': () => new Response(null, { status: 204 }),
  'GET /api/v1/workspaces': (_r, _p, url) => page(db.list('workspaces'), url),
  'GET /api/v1/workspaces/{workspace}': (_r, p) => {
    const row = db.find('workspaces', p.workspace!);
    return row ? HttpResponse.json(row) : problem('studio.not_found', 'No such workspace.');
  },
  'GET /api/v1/workspaces/{workspace}/catalog/nodes': (_r, p, url) => {
    const kind = url.searchParams.get('kind');
    const nodes = db.list('catalogue', p.workspace).filter((n) => kind === null || (n.kinds as string[]).includes(kind));
    return HttpResponse.json({
      etag: 'W/"cat-mock"', capabilities: { context: true, sandbox: true, bindings: ['main'] },
      categories: [{ id: 'ai', name: 'AI' }, { id: 'logic', name: 'Logic' }, { id: 'people', name: 'People' }, { id: 'context', name: 'Context' }],
      nodes: nodes.map(({ id: _id, workspace: _w, ...n }) => n),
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
  'PUT /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft': async (request, p) => {
    const design = db.find('designs', p.design!, p.workspace);
    if (!design) return problem('studio.not_found', 'No such design.');
    const { baseHash, document } = await body(request);
    if (baseHash !== design.documentHash) return problem('studio.design.draft_changed', 'Someone saved this draft since you opened it.', 409);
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
  'POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run': () => runStream('Your refund was issued on 12 December.'),
  'POST /api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages': () => runStream('Your refund was issued on 12 December.'),
  'POST /api/v1/workspaces/{workspace}/playground/completions': () => runStream('Hello from the playground.'),
  'POST /api/v1/public/apps/{token}/messages': () => runStream('Hello from the embedded chat.'),
  'GET /api/v1/workspaces/{workspace}/system/health': () => HttpResponse.json({
    status: 'healthy',
    components: [
      { id: 'agents', name: 'Prism-Agents', status: 'healthy' },
      { id: 'workflow', name: 'Prism AI Workflow', status: 'healthy' },
      { id: 'gateway', name: 'Prism Gateway', status: 'healthy' },
      { id: 'rag', name: 'Prism-RAG', status: 'healthy' },
    ],
  }),
};

/**
 * Test doubles for routes Studio serves (L10, section 10): what a pending route's mock becomes once its package serves it. They answer in
 * tests and in dev:mock, where there is no host, and never in `npm run dev`, where the host answers.
 */
const doubles: { method: Method; pattern: RegExp; names: string[]; resolve: (params: Record<string, string>, url: URL) => Response }[] = [
  {
    method: 'GET', ...compile('/api/v1/workspaces/{workspace}/inbox'),
    resolve: (params) => HttpResponse.json({ items: db.list('inbox', params.workspace).map(({ workspace: _w, ...rest }) => rest) }),
  },
];

function double(method: string, url: URL): Response | undefined {
  for (const d of doubles) {
    if (d.method !== method) continue;
    const m = d.pattern.exec(url.pathname);
    if (m) return d.resolve(Object.fromEntries(d.names.map((n, i) => [n, decodeURIComponent(m[i + 1]!)])), url);
  }
  return undefined;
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
    return problem('studio.plane.unsupported', `The mock server does not answer ${route.method} ${route.path} yet; ${route.servedBy} serves it.`, 501);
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
  return problem('studio.plane.unsupported', `The mock server does not answer ${route.method} ${route.path} yet; ${route.servedBy} serves it.`, 501);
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

export function createHandlers(options: MockOptions = {}): HttpHandler[] {
  return [
    http.all('*', async ({ request }) => {
      const url = new URL(request.url);
      const found = match(request.method, url.pathname);
      const doubled = !found && options.doubles ? double(request.method, url) : undefined;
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
