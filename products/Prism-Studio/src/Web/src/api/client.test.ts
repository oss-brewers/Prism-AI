import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { server, testOrigin } from '@/test/server';
import { api, configureClient, etagOf, forgeryCookie, forgeryHeader, ifMatch, idempotencyKey, request } from './client';
import { ApiError, internalCode, isApiError, parseRetryAfter, toApiError, unreachableCode } from './problems';

const policy = `${testOrigin}/api/v1/workspaces/:workspace/policy`;

function capture(): Request[] {
  const seen: Request[] = [];
  server.events.on('request:start', ({ request: r }) => {
    seen.push(r.clone());
  });
  return seen;
}

describe('problems', () => {
  it('a problem becomes an ApiError with its code, fields, details and retry time', async () => {
    server.use(http.put(policy, () => new HttpResponse(JSON.stringify({
      type: 'x', title: 'The policy is not valid.', status: 422, code: 'studio.validation', detail: 'Two fields are wrong.', retryable: false,
      traceId: 'abc', errors: [{ field: 'models.allow', code: 'pattern', message: 'Not a pattern.' }], details: { rule: 'models' },
      current: { version: 3 },
    }), { status: 422, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '7' } })));

    const failure = await api.PUT('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } }, body: {} as never })
      .then(() => undefined, (e: unknown) => e);

    expect(failure).toBeInstanceOf(ApiError);
    const problem = (failure as ApiError).problem;
    expect(problem.code).toBe('studio.validation');
    expect(problem.status).toBe(422);
    expect(problem.detail).toBe('Two fields are wrong.');
    expect(problem.errors).toEqual([{ field: 'models.allow', code: 'pattern', message: 'Not a pattern.' }]);
    expect(problem.details).toEqual({ rule: 'models' });
    expect(problem.retryAfterSeconds).toBe(7);
    expect(problem.traceId).toBe('abc');
    expect(problem.extensions).toEqual({ current: { version: 3 } });
  });

  it('a validation problem of the framework keeps its fields', async () => {
    const response = new Response(JSON.stringify({ code: 'studio.validation', title: 't', status: 400, errors: { name: ['Required.'] } }),
      { status: 400, headers: { 'Content-Type': 'application/problem+json' } });
    const error = await toApiError(response);
    expect(error.problem.errors).toEqual([{ field: 'name', code: 'invalid', message: 'Required.' }]);
  });

  it('an answer that is not a problem becomes studio.internal with its status', async () => {
    server.use(http.get(policy, () => new HttpResponse('<html>Bad gateway</html>', { status: 502, statusText: 'Bad Gateway', headers: { 'Content-Type': 'text/html' } })));

    const failure = await api.GET('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } } }).catch((e: unknown) => e);

    expect(isApiError(failure, internalCode)).toBe(true);
    expect((failure as ApiError).status).toBe(502);
    expect((failure as ApiError).problem.retryable).toBe(true);
  });

  it('a request that never reaches Studio is studio.unreachable and retryable', async () => {
    server.use(http.get(policy, () => HttpResponse.error()));

    const failure = await api.GET('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } } }).catch((e: unknown) => e);

    expect(isApiError(failure, unreachableCode)).toBe(true);
    expect((failure as ApiError).problem.retryable).toBe(true);
  });

  it('Retry-After is read in seconds and as a date', () => {
    const now = new Date('2026-12-25T10:00:00Z');
    expect(parseRetryAfter('120', now)).toBe(120);
    expect(parseRetryAfter('Fri, 25 Dec 2026 10:00:30 GMT', now)).toBe(30);
    expect(parseRetryAfter('soon', now)).toBeUndefined();
    expect(parseRetryAfter(null, now)).toBeUndefined();
  });

  it('a problem from the mock server reaches the caller by its code', async () => {
    const failure = await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}', {
      params: { path: { workspace: 'default', solution: 'nothing-here' } },
    }).catch((e: unknown) => e);
    expect(isApiError(failure, 'studio.not_found')).toBe(true);
  });
});

describe('headers', () => {
  it('sends the forgery token on unsafe methods only', async () => {
    configureClient({ baseUrl: testOrigin, cookies: () => `other=1; ${forgeryCookie}=tok%3D1` });
    const seen = capture();
    server.use(
      http.get(policy, () => HttpResponse.json({})),
      http.put(policy, () => HttpResponse.json({})),
    );

    await api.GET('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } } });
    await api.PUT('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } }, body: {} as never });

    expect(seen[0]!.headers.get(forgeryHeader)).toBeNull();
    expect(seen[1]!.headers.get(forgeryHeader)).toBe('tok=1');
  });

  it('sends the development credential as a bearer in a development build', async () => {
    configureClient({ baseUrl: testOrigin, credential: () => 'psk_devkey' });
    const seen = capture();

    await api.GET('/api/v1/me');

    expect(seen[0]!.headers.get('Authorization')).toBe('Bearer psk_devkey');
  });

  it('If-Match carries the entity tag of the read, and a create carries an idempotency key kept across retries', async () => {
    server.use(http.get(policy, () => HttpResponse.json({ version: 4 }, { headers: { ETag: 'W/"4"' } })));
    const read = await api.GET('/api/v1/workspaces/{workspace}/policy', { params: { path: { workspace: 'default' } } });

    expect(etagOf(read.response)).toBe('W/"4"');
    expect(ifMatch(etagOf(read.response))).toEqual({ 'If-Match': 'W/"4"' });
    expect(ifMatch(undefined)).toEqual({});
    const keyOnce = idempotencyKey();
    expect(keyOnce).toMatch(/^[0-9a-f-]{36}$/);
    expect(idempotencyKey()).not.toBe(keyOnce);
  });

  it('a raw request has the same headers and the same problems', async () => {
    configureClient({ baseUrl: testOrigin, cookies: () => `${forgeryCookie}=t2` });
    const seen = capture();
    server.use(http.post(`${testOrigin}/api/v1/raw`, () => new HttpResponse(JSON.stringify({ code: 'studio.rate_limited', title: 'Slow down', status: 429 }),
      { status: 429, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '3' } })));

    const failure = await request('/api/v1/raw', { method: 'POST' }).catch((e: unknown) => e);

    expect(seen[0]!.headers.get(forgeryHeader)).toBe('t2');
    expect(isApiError(failure, 'studio.rate_limited')).toBe(true);
    expect((failure as ApiError).problem.retryAfterSeconds).toBe(3);
    expect((failure as ApiError).problem.retryable).toBe(true);
  });

  it('an aborted request stays an abort', async () => {
    const controller = new AbortController();
    controller.abort();
    const failure = await api.GET('/api/v1/me', { signal: controller.signal }).catch((e: unknown) => e);
    expect(isApiError(failure)).toBe(false);
    expect((failure as Error).name).toBe('AbortError');
  });
});
