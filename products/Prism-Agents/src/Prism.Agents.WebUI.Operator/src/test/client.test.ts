import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { DOCUMENT_PREFIX, routes, url, type RouteSpec } from '../api/agents';
import { AgentsError, createClient, errorFrom } from '../api/client';
import type { DecisionBody } from '../api/types';
import { apiBase } from '../config';

// The committed OpenAPI document of the server package, which schema.gen.ts is generated from (npm run typegen:check keeps them equal).
// Vitest runs in the console's folder.
const document = JSON.parse(readFileSync(path.resolve(process.cwd(), '../../docs/reference/server-openapi.json'), 'utf8')) as {
  paths: Record<string, Record<string, { operationId?: string }>>;
};

describe('the typed client and the committed OpenAPI document', () => {
  it('calls only routes the document has, each with its method', () => {
    const missing = Object.entries(routes).filter(([, [method, path]]) => !document.paths[path]?.[method]);
    expect(missing).toEqual([]);
    expect(Object.keys(routes).length).toBeGreaterThanOrEqual(29);
  });

  it('covers every route of the document an operator console needs', () => {
    // The routes the console has no page for: starting a run, and deleting a run, a session or a user's data.
    const notUsed = new Set(['StartRun', 'DeleteRun', 'DeleteSession', 'DeleteUserData', 'DeleteUserMemory']);
    const used = new Set(Object.values(routes).map(([method, path]) => `${method} ${path}`));
    const uncovered = Object.entries(document.paths).flatMap(([path, operations]) =>
      Object.entries(operations)
        .filter(([method, op]) => ['get', 'post', 'put', 'delete'].includes(method) && !notUsed.has(op.operationId ?? '') && !used.has(`${method} ${path}`))
        .map(([method]) => `${method} ${path}`),
    );
    expect(uncovered).toEqual([]);
  });

  it('refuses at compile time a route or a method the document does not have', () => {
    // @ts-expect-error: the document has no such path
    const unknown: RouteSpec = ['get', '/agents-api/no/such/route'];
    // @ts-expect-error: the document has no DELETE on the approval route
    const wrongMethod: RouteSpec = ['delete', '/agents-api/runs/{runId}/approvals/{requestId}'];
    const body: DecisionBody = { decision: 'approve', reason: null, arguments: null };
    expect([unknown, wrongMethod, body]).toHaveLength(3);
  });

  it("writes a route under the host's prefix with its parameters escaped, a request id's slashes included", () => {
    expect(DOCUMENT_PREFIX).toBe('/agents-api');
    expect(url('/ops/api', 'getApproval', { runId: 'run_1', requestId: 'run_1/2/call 1' })).toBe('/ops/api/runs/run_1/approvals/run_1%2F2%2Fcall%201');
    expect(url('/agents-api', 'listRuns', {}, { status: 'running', agent: '', cursor: undefined })).toBe('/agents-api/runs?status=running');
    expect(() => url('/agents-api', 'getRun')).toThrow(/runId/);
  });

  it('reads the prefix the host wrote into the page, and the default without one', () => {
    const doc = new DOMParser().parseFromString('<html><head><meta name="prism-agents-api" content="/api/agents/"></head></html>', 'text/html');
    expect(apiBase(doc)).toBe('/api/agents');
    expect(apiBase(new DOMParser().parseFromString('<html></html>', 'text/html'))).toBe('/agents-api');
  });
});

describe('the client', () => {
  it('turns problem details into an error with the code, whether it can be retried and the trace', async () => {
    const response = new Response(JSON.stringify({ status: 403, detail: 'No.', code: 'auth.forbidden', retryable: false, traceId: 't-1' }), { status: 403 });
    const error = await errorFrom(response);
    expect(error).toMatchObject({ status: 403, message: 'No.', code: 'auth.forbidden', retryable: false, traceId: 't-1' });
    expect((await errorFrom(new Response('', { status: 503 }))).message).toMatch(/unavailable/);
  });

  it("sends a token only in the Authorization header and no cookie, or the host's cookie and no header", async () => {
    const seen: RequestInit[] = [];
    const fetchImpl = (async (_: RequestInfo | URL, init?: RequestInit) => {
      seen.push(init ?? {});
      return new Response('{}');
    }) as typeof fetch;
    await createClient({ getCredential: () => ({ kind: 'token', token: 'abc' }), fetchImpl })('/agents-api/runs');
    await createClient({ getCredential: () => ({ kind: 'host' }), fetchImpl })('/agents-api/runs');
    expect(new Headers(seen[0]!.headers).get('Authorization')).toBe('Bearer abc');
    expect(seen[0]!.credentials).toBe('omit');
    expect(new Headers(seen[1]!.headers).get('Authorization')).toBeNull();
    expect(seen[1]!.credentials).toBe('same-origin');
    expect(new Headers(seen[1]!.headers).get('X-Requested-With')).toBe('prism-agents-console');
  });

  it('calls back on 401 and says when the host cannot be reached', async () => {
    let signedOut = false;
    const refused = createClient({ getCredential: () => null, onUnauthorized: () => (signedOut = true), fetchImpl: (async () => new Response('', { status: 401 })) as typeof fetch });
    await expect(refused('/x')).rejects.toBeInstanceOf(AgentsError);
    expect(signedOut).toBe(true);
    const down = createClient({ getCredential: () => null, fetchImpl: (async () => { throw new TypeError('network'); }) as typeof fetch });
    await expect(down('/x')).rejects.toMatchObject({ status: 0 });
  });
});
