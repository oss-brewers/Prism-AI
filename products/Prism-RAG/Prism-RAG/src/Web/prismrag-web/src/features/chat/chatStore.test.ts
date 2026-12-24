import { ApiError, type ServerEvent } from '@prismrag/client';
import { beforeEach, describe, expect, it } from 'vitest';

import type { CompletionEvent, CompletionRequest, CompletionStreamOptions } from '@/api/assistants';

import { present } from '@/test/present';

import { newRun, reduce, useChatStore, withoutMarkers } from './chatStore';
import { runCompletion, type CompletionStreamer } from './useCompletionStream';

const conversation = 'conv_1';

function event(id: number, name: string, data: Partial<CompletionEvent> = {}): ServerEvent<CompletionEvent> {
  return { id: String(id), event: name, data: { schemaVersion: 1, conversation, ...data } };
}

type StoredAnswer = NonNullable<CompletionEvent['answer']>;

function answer(change: Partial<StoredAnswer> = {}): StoredAnswer {
  return {
    id: 'msg_a',
    seq: 2,
    role: 'assistant',
    content: 'Leave is 25 days.',
    reasoning: null,
    mode: 'naive',
    usage: { inputTokens: 120, outputTokens: 8 },
    finishReason: 'stop',
    citations: [{ start: 0, end: 17, sources: [1] }],
    references: [],
    // The event's description inlines the answer without its nullable fields (the WP-4.10 record in STATUS.md), so it
    // says an answer always has feedback, which a new one never has.
    feedback: { rating: 1 },
    createdAt: '2026-11-28T10:00:00Z',
    ...change,
  };
}

/** The events of one answer, as the server streams them. */
const answered = [
  event(1, 'message.started', { message: 'msg_a', mode: 'naive' }),
  event(2, 'retrieval.completed', {
    query: 'leave',
    retrieved: 3,
    supplied: 2,
    total: 3,
    documents: [{ document: 'doc_1', name: 'Leave.pdf', passages: 2 }],
  }),
  event(3, 'reasoning.delta', { text: 'The policy says ' }),
  event(4, 'reasoning.delta', { text: '25.' }),
  event(5, 'content.delta', { text: 'Leave is 25 days [I' }),
  event(6, 'content.delta', { text: 'D:1].' }),
  event(7, 'citations', { citations: [{ start: 0, end: 17, sources: [1] }], references: [] }),
  event(8, 'usage', { usage: { inputTokens: 120, outputTokens: 8, cachedTokens: 0, reasoningTokens: 3 } }),
  event(9, 'message.completed', { finishReason: 'stop', answer: answer() }),
];

/** A stream that yields the events given, then, when a signal is given, waits until it is aborted. */
function scripted(
  events: readonly ServerEvent<CompletionEvent>[],
  hang = false,
): CompletionStreamer & { requests: CompletionRequest[] } {
  const requests: CompletionRequest[] = [];
  const streamer = async function* (_assistant: string, request: CompletionRequest, options: CompletionStreamOptions) {
    requests.push(request);
    for (const item of events) {
      await Promise.resolve();
      yield item;
    }

    if (hang) {
      await new Promise<void>((_, reject) => {
        options.signal?.addEventListener('abort', () => {
          reject(new DOMException('The answer was stopped.', 'AbortError'));
        });
      });
    }
  };
  return Object.assign(streamer, { requests });
}

const run = () => useChatStore.getState().runs[conversation];

beforeEach(() => {
  useChatStore.setState({ runs: {} });
});

describe('ChatStoreTests', () => {
  it('reduces an event sequence into the message: content without markers, reasoning, citations, usage and status', async () => {
    const stream = scripted(answered);

    await runCompletion(
      'as_1',
      { conversation, question: 'How much leave?', send: 'How much leave?' },
      new AbortController().signal,
      stream,
    );

    expect(stream.requests).toEqual([{ conversation, question: 'How much leave?' }]);
    expect(run()).toMatchObject({
      question: 'How much leave?',
      message: 'msg_a',
      raw: 'Leave is 25 days [ID:1].',
      content: 'Leave is 25 days.',
      reasoning: 'The policy says 25.',
      citations: [{ start: 0, end: 17, sources: [1] }],
      usage: { inputTokens: 120, outputTokens: 8, cachedTokens: 0, reasoningTokens: 3 },
      retrieval: { supplied: 2, documents: [{ document: 'doc_1', name: 'Leave.pdf' }] },
      finishReason: 'stop',
      status: 'completed',
      lastEventId: 9,
    });
    expect(run()?.answer?.id).toBe('msg_a');
  });

  it('keeps the steps of an agentic answer in their order, and ignores an empty one', () => {
    let run = newRun('k', 'Compare.', false);
    run = reduce(run, event(1, 'message.started', { message: 'msg_a', mode: 'agentic', effort: 'medium' }));
    run = reduce(run, event(2, 'progress', { text: 'Searching for “warranty”' }));
    run = reduce(run, event(3, 'progress', {}));
    run = reduce(run, event(4, 'progress', { text: 'Reading Contract 2023.pdf' }));

    expect(run.progress).toEqual(['Searching for “warranty”', 'Reading Contract 2023.pdf']);
    expect(run.lastEventId).toBe(4);
  });

  it('shows streamed text without the start of a marker the next delta finishes', () => {
    let state = newRun('k', 'q', false);
    state = reduce(state, event(1, 'content.delta', { text: 'Leave is 25 days [ID:' }));
    expect(state.content).toBe('Leave is 25 days');
    state = reduce(state, event(2, 'content.delta', { text: '1, ID:2]. More [link](x)' }));
    expect(state.content).toBe('Leave is 25 days. More [link](x)');
    expect(withoutMarkers('A [ID:3][ID:4] b')).toBe('A b');
  });

  it('stops: the request is aborted and the message marked stopped, with the text so far', async () => {
    const controller = new AbortController();
    const stream = scripted(answered.slice(0, 5), true);

    const running = runCompletion('as_1', { conversation, question: 'q', send: 'q' }, controller.signal, stream);
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(run()?.status).toBe('streaming');
    controller.abort();
    await running;

    expect(run()?.status).toBe('stopped');
    expect(run()?.content).toBe('Leave is 25 days');
  });

  it('records an error event with its code, for an actionable message', async () => {
    const stream = scripted([
      event(1, 'message.started', { message: 'msg_a' }),
      event(2, 'error', { code: 'completion.model_failed', detail: 'The provider is down.' }),
    ]);

    await runCompletion('as_1', { conversation, question: 'q', send: 'q' }, new AbortController().signal, stream);

    expect(run()).toMatchObject({
      status: 'failed',
      error: { code: 'completion.model_failed', detail: 'The provider is down.' },
    });
  });

  it('records a refusal before the answer began, and a stream that ended without its final event', async () => {
    const refused: CompletionStreamer = async function* () {
      await Promise.resolve();
      yield* [];
      throw new ApiError(
        409,
        'completion.in_progress',
        'The conversation is answering a question already.',
        {},
        undefined,
      );
    };
    await runCompletion('as_1', { conversation, question: 'q', send: 'q' }, new AbortController().signal, refused);
    expect(run()?.error?.code).toBe('completion.in_progress');

    await runCompletion(
      'as_1',
      { conversation, question: 'q', send: 'q' },
      new AbortController().signal,
      scripted(answered.slice(0, 5)),
    );
    expect(run()?.error?.code).toBe('completion.interrupted');

    const unreachable: CompletionStreamer = async function* () {
      await Promise.resolve();
      yield* [];
      throw new TypeError('Failed to fetch');
    };
    await runCompletion('as_1', { conversation, question: 'q', send: 'q' }, new AbortController().signal, unreachable);
    expect(run()?.error?.code).toBe('completion.unreachable');
  });

  it('resumes after a reconnection without duplicating text: events at or before the last one seen are ignored', async () => {
    // The stream reconnected after event 5 and the server sent 5 again before 6.
    const stream = scripted([...answered.slice(0, 5), present(answered[4]), ...answered.slice(5)]);

    await runCompletion('as_1', { conversation, question: 'q', send: 'q' }, new AbortController().signal, stream);

    expect(run()?.raw).toBe('Leave is 25 days [ID:1].');
    expect(run()?.reasoning).toBe('The policy says 25.');
  });

  it('ignores events for another message id, and events of a run that a newer one replaced', () => {
    let state = reduce(newRun('k', 'q', false), event(1, 'message.started', { message: 'msg_a' }));
    state = reduce(state, event(2, 'content.delta', { text: 'Mine.' }));
    state = reduce(state, event(3, 'message.started', { message: 'msg_other' }));
    state = reduce(state, event(4, 'message.completed', { answer: answer({ id: 'msg_other', content: 'Theirs.' }) }));

    expect(state.message).toBe('msg_a');
    expect(state.content).toBe('Mine.');
    expect(state.status).toBe('streaming');

    const store = useChatStore.getState();
    store.begin(conversation, 'old', 'first', false);
    store.begin(conversation, 'new', 'second', false);
    store.apply(conversation, 'old', event(1, 'content.delta', { text: 'Late.' }));
    store.fail(conversation, 'old', 'x', 'y');
    store.stop(conversation, 'old');
    expect(run()).toMatchObject({ key: 'new', question: 'second', content: '', status: 'streaming' });

    store.clear(conversation);
    expect(run()).toBeUndefined();
  });

  it('changes nothing once the run has ended, and sends a regeneration without a question', async () => {
    let state = reduce(newRun('k', 'q', true), present(answered[8]));
    const ended = reduce(state, event(10, 'content.delta', { text: 'More.' }));
    expect(ended).toBe(state);
    state = reduce(newRun('k', 'q', false), event(1, 'unknown.event'));
    expect(state.lastEventId).toBe(1);

    const stream = scripted(answered);
    await runCompletion(
      'as_1',
      { conversation, question: 'Last question', replaceLast: true, variables: { team: 'HR' } },
      new AbortController().signal,
      stream,
    );
    expect(stream.requests).toEqual([{ conversation, replaceLast: true, variables: { team: 'HR' } }]);
    expect(run()).toMatchObject({ question: 'Last question', replaceLast: true });
  });
});
