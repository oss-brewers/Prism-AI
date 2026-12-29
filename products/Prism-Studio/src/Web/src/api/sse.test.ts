import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { server, testOrigin } from '@/test/server';
import { buildRequest, configureClient } from './client';
import { EventStreamParser, openStream, retryDelay, retryDelays, type CloseReason, type ServerEvent } from './sse';

const events = `${testOrigin}/api/v1/workspaces/default/runs/run_1/events`;

/** A response whose body is the given pieces, as bytes, one read each. */
function streamOf(pieces: (string | Uint8Array)[]): Response {
  const encoder = new TextEncoder();
  return new Response(new ReadableStream<Uint8Array>({
    start(controller) {
      for (const piece of pieces) controller.enqueue(typeof piece === 'string' ? encoder.encode(piece) : piece);
      controller.close();
    },
  }), { headers: { 'Content-Type': 'text/event-stream' } });
}

function collect(open: (handlers: { onEvent(e: ServerEvent): void; onClose(r: CloseReason, error?: unknown): void }) => void) {
  return new Promise<{ events: ServerEvent[]; reason: CloseReason; error?: unknown }>((resolve) => {
    const seen: ServerEvent[] = [];
    open({ onEvent: (e) => seen.push(e), onClose: (reason, error) => resolve({ events: seen, reason, error }) });
  });
}

const noWait = () => Promise.resolve();

describe('the parser', () => {
  it('reads an event split anywhere, including between CR and LF', () => {
    const seen: ServerEvent[] = [];
    const parser = new EventStreamParser((e) => seen.push(e));
    const text = 'id: 7\r\nevent: content.delta\r\ndata: {"text":"Hel\r\n\r\n: a comment\n\nid: 8\ndata: line one\ndata: line two\n\n';
    for (const piece of text.split(/(?<=\r)|(?<=Hel)|(?<=ev)/)) parser.push(piece);

    expect(seen).toEqual([
      { id: '7', event: 'content.delta', data: '{"text":"Hel' },
      { id: '8', event: 'message', data: 'line one\nline two' },
    ]);
    expect(parser.lastEventId).toBe('8');
  });

  it('keeps the last id when a later event has none, and ignores an id with a null', () => {
    const parser = new EventStreamParser(() => undefined);
    parser.push('id: 3\ndata: 1\n\ndata: 2\n\nid: bad\0id\ndata: 3\n\n');
    expect(parser.lastEventId).toBe('3');
  });

  it('drops an event without its blank line at the end of the stream', () => {
    const seen: ServerEvent[] = [];
    const parser = new EventStreamParser((e) => seen.push(e));
    parser.push('data: {"a":1}\n\ndata: unfinished');
    parser.end();
    expect(seen).toEqual([{ event: 'message', data: { a: 1 } }]);
  });
});

describe('openStream', () => {
  it('decodes a character split across two chunks', async () => {
    const bytes = new TextEncoder().encode('event: content.delta\ndata: {"text":"Grüße €"}\n\nevent: run.completed\ndata: {}\n\n');
    const cut = bytes.indexOf(0xe2) + 1; // inside the euro sign's three bytes
    server.use(http.get(events, () => streamOf([bytes.slice(0, cut), bytes.slice(cut)])));

    const result = await collect((h) => openStream(() => buildRequest(events), h, { sleep: noWait }));

    expect(result.reason).toBe('done');
    expect(result.events[0]!.data).toEqual({ text: 'Grüße €' });
  });

  it('resumes a dropped stream with Last-Event-ID', async () => {
    const asked: (string | null)[] = [];
    server.use(http.get(events, ({ request }) => {
      asked.push(request.headers.get('Last-Event-ID'));
      return asked.length === 1
        ? streamOf(['id: 1\nevent: node.started\ndata: {"nodeId":"a"}\n\n', 'id: 2\nevent: content.delta\ndata: {"text":"Hi"}\n\n'])
        : streamOf(['id: 3\nevent: run.completed\ndata: {"runId":"run_1"}\n\n']);
    }));

    const result = await collect((h) => openStream(() => buildRequest(events), h, { sleep: noWait }));

    expect(asked).toEqual([null, '2']);
    expect(result.events.map((e) => e.event)).toEqual(['node.started', 'content.delta', 'run.completed']);
    expect(result.reason).toBe('done');
  });

  it('reconnects at once on the reconnect event, with the last id', async () => {
    const asked: (string | null)[] = [];
    server.use(http.get(events, ({ request }) => {
      asked.push(request.headers.get('Last-Event-ID'));
      return asked.length === 1
        ? streamOf(['id: 5\nevent: content.delta\ndata: {"text":"a"}\n\nevent: reconnect\ndata: {}\n\nid: 6\nevent: content.delta\ndata: {"text":"lost"}\n\n'])
        : streamOf(['id: 6\nevent: run.completed\ndata: {}\n\n']);
    }));

    const result = await collect((h) => openStream(() => buildRequest(events), h, { sleep: noWait }));

    expect(asked).toEqual([null, '5']);
    expect(result.events.map((e) => (e.data as { text?: string }).text ?? e.event)).toEqual(['a', 'run.completed']);
  });

  it('never repeats a POST: without a reconnection it stops, with one it goes to the run\'s events', async () => {
    const turn = `${testOrigin}/api/v1/workspaces/default/apps/chat/sessions/new/messages`;
    let posts = 0;
    let gets = 0;
    server.use(
      http.post(turn, () => {
        posts += 1;
        return streamOf(['id: 1\nevent: run.started\ndata: {"runId":"run_1"}\n\n']);
      }),
      http.get(events, ({ request }) => {
        gets += 1;
        expect(request.headers.get('Last-Event-ID')).toBe('1');
        return streamOf(['id: 2\nevent: run.completed\ndata: {}\n\n']);
      }),
    );
    const post = () => buildRequest(turn, { method: 'POST', body: JSON.stringify({ text: 'Hi' }), headers: { 'Content-Type': 'application/json' } });

    const alone = await collect((h) => openStream(post, h, { sleep: noWait }));
    expect(alone.reason).toBe('reconnect');
    expect(posts).toBe(1);

    let runId: string | undefined;
    const resumed = await collect((h) => openStream(post, {
      onEvent: (e) => {
        if (e.event === 'run.started') runId = (e.data as { runId: string }).runId;
        h.onEvent(e);
      },
      onClose: h.onClose,
    }, {
      sleep: noWait,
      reconnect: (last) => buildRequest(`/api/v1/workspaces/default/runs/${runId}/events`, { headers: last ? { 'Last-Event-ID': last } : {} }),
    }));
    expect(posts).toBe(2);
    expect(gets).toBe(1);
    expect(resumed.events.map((e) => e.event)).toEqual(['run.started', 'run.completed']);
  });

  it('waits 0.5, 1, 2, 4 and then 8 seconds between attempts, and gives up after the last', async () => {
    let attempts = 0;
    server.use(http.get(events, () => {
      attempts += 1;
      return HttpResponse.error();
    }));
    const waits: number[] = [];

    const result = await collect((h) => openStream(() => buildRequest(events), h, {
      maxRetries: 6, random: () => 0.5, sleep: (ms) => {
        waits.push(ms);
        return Promise.resolve();
      },
    }));

    expect(waits).toEqual([500, 1000, 2000, 4000, 8000, 8000]);
    expect(attempts).toBe(7);
    expect(result.reason).toBe('error');
  });

  it('jitters each wait by at most a fifth', () => {
    for (const [attempt, base] of retryDelays.entries()) {
      expect(retryDelay(attempt, () => 0)).toBe(base * 0.8);
      expect(retryDelay(attempt, () => 1)).toBe(base * 1.2);
    }
  });

  it('stops at a refusal that is not retryable', async () => {
    server.use(http.get(events, () => new HttpResponse(JSON.stringify({ code: 'studio.auth.forbidden', title: 'No', status: 403 }),
      { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));

    const result = await collect((h) => openStream(() => buildRequest(events), h, { sleep: noWait }));

    expect(result.reason).toBe('error');
    expect((result.error as { code: string }).code).toBe('studio.auth.forbidden');
  });

  it('close ends the stream as done', async () => {
    // A stream that never ends, answered without the network stack (whose interceptor does not take an abort of an open body well).
    configureClient({ baseUrl: testOrigin, fetch: () => Promise.resolve(new Response(new ReadableStream({ start() { /* never sends */ } }), { headers: { 'Content-Type': 'text/event-stream' } })) });
    const result = await collect((h) => {
      const stream = openStream(() => buildRequest(events), h, { sleep: noWait });
      setTimeout(() => stream.close(), 10);
    });
    expect(result.reason).toBe('done');
  });
});
