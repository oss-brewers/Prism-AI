import { execFile } from 'node:child_process';
import { mkdtemp, readFile, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';

import { describe, expect, it } from 'vitest';

import { ApiError, createPrismRagClient, streamEvents } from './index';

const packageRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

/** A fetch that records each request and answers with the response given. */
function recordingFetch(answer: () => Response | Promise<Response>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    requests.push(input instanceof Request ? input : new Request(input, init));
    return answer();
  };
  return { requests, fetch: fetch };
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('ClientTests', () => {
  it('attaches the workspace header', async () => {
    const { requests, fetch } = recordingFetch(() => json([]));
    const client = createPrismRagClient({ baseUrl: 'https://rag.example.com', workspace: () => 'ws_1', fetch });

    await client.GET('/rag/v1/datasets');

    expect(requests[0]?.headers.get('X-Workspace-Id')).toBe('ws_1');
    expect(requests[0]?.url).toBe('https://rag.example.com/rag/v1/datasets');
  });

  it('sends the language the caller reads, and none when it has none', async () => {
    const { requests, fetch } = recordingFetch(() => json([]));
    const localised = createPrismRagClient({ baseUrl: 'https://rag.example.com', language: () => 'de', fetch });
    const plain = createPrismRagClient({ baseUrl: 'https://rag.example.com', fetch });

    await localised.GET('/rag/v1/datasets');
    await plain.GET('/rag/v1/datasets');

    expect(requests[0]?.headers.get('Accept-Language')).toBe('de');
    expect(requests[1]?.headers.get('Accept-Language')).toBeNull();
  });

  it('sends the anti-forgery header on POST, PUT, PATCH and DELETE only', async () => {
    const { requests, fetch } = recordingFetch(() => new Response(null, { status: 204 }));
    const client = createPrismRagClient({ baseUrl: 'https://rag.example.com', antiforgeryToken: () => 'token', fetch });

    await client.GET('/rag/v1/whoami');
    await client.POST('/rag/v1/admin/secrets/rotate');
    await client.PATCH('/rag/v1/datasets/{datasetId}', { params: { path: { datasetId: 'ds_1' } }, body: {} });
    await client.PUT('/rag/v1/admin/settings/{name}', { params: { path: { name: 'x' } }, body: { value: 1 } });
    await client.DELETE('/rag/v1/api-keys/{keyId}', { params: { path: { keyId: '0198' } } });

    expect(requests.map((request) => [request.method, request.headers.get('X-CSRF-TOKEN')])).toEqual([
      ['GET', null],
      ['POST', 'token'],
      ['PATCH', 'token'],
      ['PUT', 'token'],
      ['DELETE', 'token'],
    ]);
  });

  it('waits for a token that is fetched when first needed, and asks for none on a read', async () => {
    const { requests, fetch } = recordingFetch(() => new Response(null, { status: 204 }));
    let asked = 0;
    const client = createPrismRagClient({
      baseUrl: 'https://rag.example.com',
      antiforgeryToken: async () => {
        asked += 1;
        await Promise.resolve();
        return 'fetched-token';
      },
      fetch,
    });

    await client.GET('/rag/v1/whoami');
    await client.POST('/rag/v1/admin/secrets/rotate');

    expect(asked).toBe(1);
    expect(requests[1]?.headers.get('X-CSRF-TOKEN')).toBe('fetched-token');
  });

  it('sends an API key as a bearer token, and then no anti-forgery header', async () => {
    const { requests, fetch } = recordingFetch(() => new Response(null, { status: 204 }));
    const client = createPrismRagClient({
      baseUrl: 'https://rag.example.com',
      apiKey: 'prismrag_key', // secret-scan:ignore — a fixture key
      antiforgeryToken: () => 'token',
      fetch,
    });

    await client.POST('/rag/v1/admin/secrets/rotate');

    expect(requests[0]?.headers.get('Authorization')).toBe('Bearer prismrag_key');
    expect(requests[0]?.headers.get('X-CSRF-TOKEN')).toBeNull();
  });

  it('turns a problem document into an ApiError with its field errors', async () => {
    const { fetch } = recordingFetch(() =>
      json(
        {
          title: 'Invalid',
          detail: 'Check the fields.',
          status: 400,
          code: 'validation.failed',
          traceId: 'trace-1',
          errors: { name: ['Name it.'] },
        },
        400,
      ),
    );
    const client = createPrismRagClient({ baseUrl: 'https://rag.example.com', fetch });

    const failure = await client.POST('/rag/v1/datasets', { body: { name: '' } }).catch((error: unknown) => error);

    expect(failure).toBeInstanceOf(ApiError);
    const error = failure as ApiError;
    expect([error.status, error.code, error.message, error.traceId]).toEqual([
      400,
      'validation.failed',
      'Check the fields.',
      'trace-1',
    ]);
    expect(error.fieldError('name')).toBe('Name it.');
    expect(error.fieldError('other')).toBeUndefined();
  });

  it('names an error without a problem document by its status', async () => {
    const { fetch } = recordingFetch(() => new Response('not json', { status: 502, statusText: 'Bad Gateway' }));
    const client = createPrismRagClient({ baseUrl: 'https://rag.example.com', fetch });

    const error = (await client.GET('/rag/v1/whoami').catch((caught: unknown) => caught)) as ApiError;

    expect([error.status, error.code]).toEqual([502, 'http.502']);
  });

  it('surfaces a network failure as a typed error', async () => {
    const fetch = (() => Promise.reject(new TypeError('Failed to fetch'))) as typeof globalThis.fetch;
    const client = createPrismRagClient({ baseUrl: 'https://rag.example.com', fetch });

    const error = (await client.GET('/rag/v1/whoami').catch((caught: unknown) => caught)) as ApiError;

    expect(error).toBeInstanceOf(ApiError);
    expect([error.status, error.code, error.message]).toEqual([0, 'network.failed', 'Failed to fetch']);
  });
});

/** A stream that sends the chunks given and then ends, or fails when the chunk is an Error. */
function eventStream(chunks: (string | Error)[]) {
  const pending = [...chunks];
  return new ReadableStream<Uint8Array>({
    // One chunk a read, so that a failure comes after the events before it, as when a connection drops.
    pull(controller) {
      const chunk = pending.shift();
      if (chunk === undefined) {
        controller.close();
      } else if (chunk instanceof Error) {
        controller.error(chunk);
      } else {
        controller.enqueue(new TextEncoder().encode(chunk));
      }
    },
  });
}

describe('StreamEventsTests', () => {
  const request = new Request('https://rag.example.com/rag/v1/datasets/ds_1/events');

  it('parses id, event and data, multi-line data, and ignores heartbeat comments', async () => {
    const { fetch } = recordingFetch(
      () =>
        new Response(
          eventStream([
            'id: 1\nevent: progress\ndata: {"percent":',
            '50}\n\n: heartbeat\n\n',
            'id: 2\nevent: done\ndata: {"lines":\ndata: 2}\n\n',
          ]),
        ),
    );

    const events = [];
    for await (const event of streamEvents(request, { fetch })) {
      events.push(event);
    }

    expect(events).toEqual([
      { id: '1', event: 'progress', data: { percent: 50 } },
      { id: '2', event: 'done', data: { lines: 2 } },
    ]);
  });

  it('reconnects with Last-Event-ID when the stream drops, and does not resume one that ended', async () => {
    let call = 0;
    const { requests, fetch } = recordingFetch(() => {
      call += 1;
      return new Response(
        call === 1
          ? eventStream(['id: 7\nevent: tick\ndata: 1\n\n', new Error('dropped')])
          : eventStream(['id: 8\nevent: tick\ndata: 2\n\n']),
      );
    });

    const ids = [];
    for await (const event of streamEvents(request, { fetch, lastEventId: '6' })) {
      ids.push(event.id);
    }

    expect(ids).toEqual(['7', '8']);
    expect(requests.map((sent) => sent.headers.get('Last-Event-ID'))).toEqual(['6', '7']);
  });

  it('resumes a POST stream with its body', async () => {
    let call = 0;
    const bodies: string[] = [];
    const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
      call += 1;
      bodies.push(await (input instanceof Request ? input : new Request(input, init)).text());
      return new Response(
        call === 1
          ? eventStream(['id: 1\nevent: content.delta\ndata: {"text":"A"}\n\n', new Error('dropped')])
          : eventStream(['id: 2\nevent: content.delta\ndata: {"text":"B"}\n\n']),
      );
    };
    const post = new Request('https://rag.example.com/rag/v1/answers', {
      method: 'POST',
      body: JSON.stringify({ question: 'Leave?', datasets: ['ds_1'] }),
    });

    const texts = [];
    for await (const event of streamEvents<{ text: string }>(post, { fetch })) {
      texts.push(event.data.text);
    }

    expect(texts).toEqual(['A', 'B']);
    expect(bodies).toEqual([bodies[0], bodies[0]]);
    expect(JSON.parse(bodies[0] ?? '{}')).toEqual({ question: 'Leave?', datasets: ['ds_1'] });
  });

  it('stops reading when aborted', async () => {
    const controller = new AbortController();
    const { fetch } = recordingFetch(
      () => new Response(eventStream(['id: 1\nevent: tick\ndata: 1\n\n', new Error('dropped')])),
    );

    const ids: (string | undefined)[] = [];
    const reading = (async () => {
      for await (const event of streamEvents(request, { fetch, signal: controller.signal })) {
        ids.push(event.id);
        controller.abort();
      }
    })();

    await expect(reading).rejects.toThrow('dropped');
    expect(ids).toEqual(['1']);
  });

  it('skips a malformed event with a warning', async () => {
    const warnings: string[] = [];
    const { fetch } = recordingFetch(
      () => new Response(eventStream(['id: 1\nevent: tick\ndata: not json\n\nid: 2\nevent: tick\ndata: 2\n\n'])),
    );

    const ids = [];
    for await (const event of streamEvents(request, { fetch, onWarning: (warning) => warnings.push(warning) })) {
      ids.push(event.id);
    }

    expect(ids).toEqual(['2']);
    expect(warnings).toHaveLength(1);
  });

  it('refuses a stream that does not open, with the problem the server gave', async () => {
    const { fetch } = recordingFetch(() => new Response(null, { status: 404 }));
    const refused = recordingFetch(() =>
      json(
        { status: 503, title: 'Failed', detail: 'The model provider is not answering.', code: 'model.unavailable' },
        503,
      ),
    );
    const empty = recordingFetch(() => new Response(null, { status: 200 }));

    await expect(streamEvents(request, { fetch }).next()).rejects.toThrow(ApiError);
    const error = await streamEvents(request, { fetch: refused.fetch })
      .next()
      .catch((caught: unknown) => caught);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe('model.unavailable');
    expect((error as ApiError).message).toBe('The model provider is not answering.');
    await expect(streamEvents(request, { fetch: empty.fetch }).next()).rejects.toThrow('without a body');
  });
});

// Each test starts the generator as a child process, which takes seconds on a loaded runner.
describe('SchemaDriftTests', { timeout: 60_000 }, () => {
  const run = promisify(execFile);
  const generate = path.join(packageRoot, 'scripts', 'generate.mjs');

  it('passes for the committed description', async () => {
    const { stdout } = await run(process.execPath, [generate, '--check']);

    expect(stdout).toContain('matches');
  });

  it('fails when the types differ from the description (run against a modified copy)', async () => {
    const folder = await mkdtemp(path.join(os.tmpdir(), 'prismrag-drift-'));
    const description = JSON.parse(await readFile(path.resolve(packageRoot, '../../../openapi/v1.json'), 'utf8')) as {
      paths: Record<string, unknown>;
    };
    description.paths['/rag/v1/seeded-difference'] = { get: { responses: { '200': { description: 'OK' } } } };
    const modified = path.join(folder, 'v1.json');
    await writeFile(modified, JSON.stringify(description), 'utf8');

    const failure = await run(process.execPath, [generate, '--check', '--description', modified]).catch(
      (error: unknown) => error as { code: number },
    );

    expect(failure).toMatchObject({ code: 1 });
  });
});
