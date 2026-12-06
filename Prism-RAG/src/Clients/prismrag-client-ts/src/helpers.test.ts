import { describe, expect, it } from 'vitest';

import {
  createPrismRag,
  IngestionFailedError,
  UploadInterruptedError,
  type AgentRunEvent,
  type AssistantEvent,
} from './index';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const stream = (...events: [string, unknown][]) =>
  new Response(
    events
      .map(([name, data], index) => `id: ${String(index + 1)}\nevent: ${name}\ndata: ${JSON.stringify(data)}\n\n`)
      .join(''),
    {
      status: 200,
      headers: { 'Content-Type': 'text/event-stream' },
    },
  );

/**
 * A deployment's resumable uploads in memory: the session, its parts and the composed file, with faults to inject on a
 * part's first try. `lostAnswer` stores the part and then drops the answer; `neverArrives` fails before it is stored.
 */
function uploadServer(faults: { lostAnswer?: number; neverArrives?: number; always?: boolean } = {}) {
  const parts = new Map<number, Uint8Array>();
  const arrived: number[] = [];
  const failedOnce = new Set<number>();
  const requests: Request[] = [];
  let healed = false;
  let completed: { sha256: string; autoParse: boolean; content: string } | undefined;

  const fetch = async (input: RequestInfo | URL) => {
    const request = input as Request;
    requests.push(request);
    const url = new URL(request.url);
    const session = () => ({
      id: 'up_1',
      datasetId: 'ds_1',
      fileName: 'leave.txt',
      maxPartBytes: 64,
      parts: [...parts.entries()].sort(([a], [b]) => a - b).map(([number, bytes]) => ({ number, size: bytes.length })),
      expiresAt: '2026-12-07T10:00:00Z',
    });
    if (request.method === 'POST' && url.pathname === '/api/v1/datasets/ds_1/uploads') {
      return json(session(), 201);
    }

    if (request.method === 'GET' && url.pathname === '/api/v1/datasets/ds_1/uploads/up_1') {
      return json(session());
    }

    const part = /\/parts\/(\d+)$/.exec(url.pathname);
    if (request.method === 'PUT' && part) {
      const number = Number(part[1]);
      if (!healed && number === faults.neverArrives && (faults.always || !failedOnce.has(-number))) {
        failedOnce.add(-number);
        throw new TypeError('The connection was reset before the part was sent.');
      }

      parts.set(number, new Uint8Array(await request.arrayBuffer()));
      arrived.push(number);
      if (!healed && number === faults.lostAnswer && !failedOnce.has(number)) {
        failedOnce.add(number);
        throw new TypeError('The connection was reset before the answer arrived.');
      }

      return json(session());
    }

    if (request.method === 'POST' && url.pathname === '/api/v1/datasets/ds_1/uploads/up_1/complete') {
      const body = (await request.json()) as { sha256: string; autoParse: boolean };
      const ordered = [...parts.entries()].sort(([a], [b]) => a - b).map(([, bytes]) => bytes);
      completed = { ...body, content: new TextDecoder().decode(Buffer.concat(ordered)) };
      return json(
        { id: 'doc_1', datasetId: 'ds_1', name: 'leave.txt', status: body.autoParse ? 'queued' : 'pending' },
        201,
      );
    }

    return json({ title: 'Not found.', code: 'test.not_found' }, 404);
  };

  return {
    fetch,
    arrived,
    requests,
    heal: () => {
      healed = true;
    },
    completed: () => completed,
  };
}

const text = 'Annual leave is twenty-five days.\n\nCarry-over is five days at most.\n\nSick leave needs a note.';

async function sha256(value: string) {
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(value));
  return [...new Uint8Array(digest)].map((byte) => byte.toString(16).padStart(2, '0')).join('');
}

describe('TypeScriptClientHelpersTests', () => {
  it('upload helper resumes after an interrupted part', async () => {
    const server = uploadServer({ lostAnswer: 2, neverArrives: 3 });
    const prism = createPrismRag({ baseUrl: 'https://rag.example.com', apiKey: 'test-key', fetch: server.fetch });

    const document = await prism.datasets.upload('ds_1', new Blob([text]), 'leave.txt', {
      partSize: 32,
      autoParse: true,
    });

    expect(document.id).toBe('doc_1');
    expect(server.arrived).toEqual([1, 2, 3]);
    expect(server.completed()).toEqual({ sha256: await sha256(text), autoParse: true, content: text });
    expect(server.requests.every((request) => request.headers.get('Authorization') === 'Bearer test-key')).toBe(true);
  });

  it('upload helper stops with the session to resume, and resuming sends only the missing parts', async () => {
    const server = uploadServer({ neverArrives: 2, always: true });
    const prism = createPrismRag({ baseUrl: 'https://rag.example.com', apiKey: 'test-key', fetch: server.fetch });

    const stopped = await prism.datasets
      .upload('ds_1', new Blob([text]), 'leave.txt', { partSize: 32, maxAttempts: 2 })
      .catch((error: unknown) => error);
    expect(stopped).toBeInstanceOf(UploadInterruptedError);
    expect((stopped as UploadInterruptedError).partNumber).toBe(2);
    expect(server.arrived).toEqual([1]);

    server.heal();
    await prism.datasets.upload('ds_1', new Blob([text]), 'leave.txt', {
      partSize: 32,
      uploadId: (stopped as UploadInterruptedError).uploadId,
    });

    expect(server.arrived).toEqual([1, 2, 3]);
    expect(server.completed()?.content).toBe(text);
  });

  it('wait helper resolves on Succeeded', async () => {
    const states = ['queued', 'running', 'succeeded'];
    const fetch = (input: RequestInfo | URL) => {
      const url = new URL((input as Request).url);
      expect(url.pathname).toBe('/api/v1/datasets/ds_1/documents/doc_1');
      return Promise.resolve(
        json({ id: 'doc_1', name: 'leave.txt', status: states.shift() ?? 'succeeded', stats: { chunks: 2 } }),
      );
    };
    const prism = createPrismRag({ baseUrl: 'https://rag.example.com', fetch });

    const document = await prism.documents.waitForIngestion('ds_1', 'doc_1', { pollInterval: 1 });

    expect(document.status).toBe('succeeded');
    expect(states).toEqual([]);
  });

  it('wait helper rejects on Failed with the run error', async () => {
    const fetch = (input: RequestInfo | URL) => {
      const url = new URL((input as Request).url);
      if (url.pathname.endsWith('/ingestion-runs')) {
        return Promise.resolve(
          json({
            items: [
              {
                documentId: 'doc_2',
                status: 'failed',
                stage: 'parse',
                error: 'Another document.',
                createdAt: '2026-12-06T10:00:00Z',
              },
              {
                documentId: 'doc_1',
                status: 'failed',
                stage: 'parse',
                error: 'An older failure.',
                createdAt: '2026-12-06T09:00:00Z',
              },
              {
                documentId: 'doc_1',
                status: 'failed',
                stage: 'parse',
                error: 'No parser reads application/pdf.',
                createdAt: '2026-12-06T10:00:00Z',
              },
            ],
            nextCursor: null,
          }),
        );
      }

      return Promise.resolve(json({ id: 'doc_1', name: 'scan.pdf', status: 'failed' }));
    };
    const prism = createPrismRag({ baseUrl: 'https://rag.example.com', fetch });

    const failed = await prism.documents
      .waitForIngestion('ds_1', 'doc_1', { pollInterval: 1 })
      .catch((error: unknown) => error);

    expect(failed).toBeInstanceOf(IngestionFailedError);
    expect((failed as IngestionFailedError).error).toBe('No parser reads application/pdf.');
    expect((failed as IngestionFailedError).message).toContain('scan.pdf');
    expect((failed as IngestionFailedError).message).toContain('at parse');
  });

  it('wait helper gives up after its timeout', async () => {
    const prism = createPrismRag({
      baseUrl: 'https://rag.example.com',
      fetch: () => Promise.resolve(json({ id: 'doc_1', name: 'a.txt', status: 'pending' })),
    });

    const late = await prism.documents
      .waitForIngestion('ds_1', 'doc_1', { pollInterval: 1, timeout: 0 })
      .catch((error: unknown) => error);

    expect((late as Error).name).toBe('TimeoutError');
    expect((late as Error).message).toContain('pending');
  });

  it('stream helpers yield typed events', async () => {
    const requests: Request[] = [];
    const fetch = (input: RequestInfo | URL) => {
      const request = input as Request;
      requests.push(request);
      return Promise.resolve(
        new URL(request.url).pathname.endsWith('/completions')
          ? stream(
              ['message.started', { conversation: 'conv_1', message: 'msg_1' }],
              ['content.delta', { text: 'Twenty-five ' }],
              ['content.delta', { text: 'days.' }],
              ['message.completed', { finishReason: 'stop' }],
            )
          : stream(
              ['run.started', { run: 'run_1', sequence: 1, type: 'run.started', nodeId: null, data: {} }],
              [
                'content.delta',
                { run: 'run_1', sequence: 2, type: 'content.delta', nodeId: 'say', data: { text: 'Hello' } },
              ],
              ['run.completed', { run: 'run_1', sequence: 3, type: 'run.completed', nodeId: null, data: {} }],
            ),
      );
    };
    const prism = createPrismRag({
      baseUrl: 'https://rag.example.com',
      workspace: () => 'ws_1',
      antiforgeryToken: () => 'token',
      fetch,
    });

    const answer: AssistantEvent[] = [];
    for await (const event of prism.assistants.ask('asst_1', 'How long is annual leave?')) {
      answer.push(event);
    }

    const run: AgentRunEvent[] = [];
    for await (const event of prism.agents.run('agt_1', { query: 'Dana', session: null })) {
      run.push(event);
    }

    expect(answer.map((event) => event.event)).toEqual([
      'message.started',
      'content.delta',
      'content.delta',
      'message.completed',
    ]);
    expect(answer[0]?.data.conversation).toBe('conv_1');
    expect(
      answer
        .filter((event) => event.event === 'content.delta')
        .map((event) => event.data.text)
        .join(''),
    ).toBe('Twenty-five days.');
    expect(run.map((event) => event.event)).toEqual(['run.started', 'content.delta', 'run.completed']);
    expect(run[1]?.data.nodeId).toBe('say');
    expect(run[1]?.data.data).toEqual({ text: 'Hello' });

    const [ask, start] = requests;
    expect(await ask?.json()).toEqual({ question: 'How long is annual leave?', stream: true });
    expect(await start?.json()).toEqual({ query: 'Dana', session: null, stream: true });
    expect(
      requests.map((request) => [
        request.headers.get('X-Workspace-Id'),
        request.headers.get('X-CSRF-TOKEN'),
        request.headers.get('Accept'),
      ]),
    ).toEqual([
      ['ws_1', 'token', 'text/event-stream'],
      ['ws_1', 'token', 'text/event-stream'],
    ]);
  });

  it('a failure before a stream begins rejects with the problem', async () => {
    const prism = createPrismRag({
      baseUrl: 'https://rag.example.com',
      fetch: () =>
        Promise.resolve(
          json(
            { title: 'No model.', detail: 'The workspace has no default chat model.', code: 'model.not_configured' },
            422,
          ),
        ),
    });

    const events = prism.assistants.ask('asst_1', 'Hello?');

    await expect(events.next()).rejects.toMatchObject({ status: 422, code: 'model.not_configured' });
  });
});
