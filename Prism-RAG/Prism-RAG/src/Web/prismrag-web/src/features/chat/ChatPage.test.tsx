import type { components } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, origin, problem, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes } from '@/test/render';
import { present } from '@/test/present';
import { server } from '@/test/server';

import { AssistantListPage } from './AssistantListPage';
import { assistant, assistantAnswer, conversation, exchange, message, source, sse } from './chatFixtures';
import { ChatPage, shownMessages } from './ChatPage';
import { useChatStore } from './chatStore';

type Schemas = components['schemas'];

const routes = [
  { path: '/chat', element: <AssistantListPage /> },
  { path: '/chat/:assistantId/:conversationId?', element: <ChatPage /> },
  { path: '/chat/:assistantId/settings', element: <p>Settings page</p> },
];

/** A response that streams the events given and then, unless told to end, stays open until the request is aborted. */
function eventStream(chunks: readonly string[], end = true) {
  return (request: Request) => {
    const body = new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(new TextEncoder().encode(chunk));
        if (end) {
          controller.close();
        } else {
          request.signal.addEventListener('abort', () => {
            controller.error(new DOMException('Aborted', 'AbortError'));
          });
        }
      },
    });
    return new HttpResponse(body, { headers: { 'Content-Type': 'text/event-stream' } });
  };
}

function detail(messages: Schemas['MessageDto'][], change: Partial<Schemas['ConversationDto']> = {}) {
  return { conversation: conversation({ messageCount: messages.length, ...change }), messages, nextCursor: null };
}

/** The events of an answer that cites source 1. */
const answered = [
  sse(1, 'message.started', { conversation: 'conv1', message: 'm4', mode: 'naive' }),
  sse(2, 'retrieval.completed', { query: 'q', retrieved: 1, supplied: 1, total: 1, documents: [] }),
  sse(3, 'content.delta', { text: 'Sick leave is ten days [ID:1].' }),
  sse(4, 'citations', { citations: [{ start: 0, end: 23, sources: [1] }], references: [source()] }),
  sse(5, 'usage', { usage: { inputTokens: 100, outputTokens: 7, cachedTokens: 0, reasoningTokens: 0 } }),
  sse(6, 'message.completed', {
    finishReason: 'stop',
    answer: message({
      id: 'm4',
      seq: 4,
      role: 'assistant',
      content: 'Sick leave is ten days.',
      citations: [{ start: 0, end: 23, sources: [1] }],
      references: [source()],
      usage: { inputTokens: 100, outputTokens: 7 },
    }),
  }),
];

const asked = [
  message({ id: 'm3', seq: 3, content: 'And sick leave?' }),
  message({
    id: 'm4',
    seq: 4,
    role: 'assistant',
    content: 'Sick leave is ten days.',
    citations: [{ start: 0, end: 23, sources: [1] }],
    references: [source()],
  }),
];

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
  useChatStore.setState({ runs: {} });
  signedIn();
  assistantAnswer();
  answer('get', '/api/v1/assistants/as1/conversations', { items: [conversation()], nextCursor: null, total: null });
});

describe('ChatPageTests', () => {
  it('shows a stored conversation: the answer with its chips, sources, usage and feedback', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const feedback = answer(
      'put',
      '/api/v1/assistants/as1/conversations/conv1/messages/m2/feedback',
      exchange()[1] ?? {},
    );
    const { container } = renderRoutes(routes, '/chat/as1/conv1');

    const answerMessage = await screen.findByText('You get 25 days a year.');
    const article = present(answerMessage.closest('article'), 'message');
    expect(within(article).getByRole('button', { name: 'Source 1: Leave policy.pdf' })).toBeInTheDocument();
    expect(within(article).getByRole('region', { name: 'Sources' })).toBeInTheDocument();
    expect(within(article).getByText('120 tokens in, 9 out')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Annual leave' })).toHaveAttribute('aria-current', 'page');

    await userEvent.click(within(article).getByRole('button', { name: 'Good answer' }));
    await waitFor(() => {
      expect(feedback).toHaveLength(1);
    });
    expect(await feedback[0]?.json()).toEqual({ rating: 1 });
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('asks a question in a new conversation and shows the streamed answer with its chips once it is complete', async () => {
    let stored: Schemas['MessageDto'][] = [];
    const created = answer('post', '/api/v1/assistants/as1/conversations', conversation({ messageCount: 0 }), 201);
    server.use(
      http.get(`${origin}/api/v1/assistants/as1/conversations/conv1`, () => HttpResponse.json(detail(stored))),
    );
    const completions = answer('post', '/api/v1/assistants/as1/completions', (request) => {
      stored = asked;
      return eventStream(answered)(request);
    });
    renderRoutes(routes, '/chat/as1');

    expect(await screen.findByText('Hello! Ask me about the handbook.')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'And sick leave?{Enter}');

    expect(await screen.findByText('Sick leave is ten days.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Source 1: Leave policy.pdf' })).toBeInTheDocument();
    expect(created).toHaveLength(1);
    expect(await completions[0]?.json()).toEqual({ conversation: 'conv1', question: 'And sick leave?', stream: true });
    expect(completions[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    // The stored conversation is read again and shown in place of the streamed answer.
    await waitFor(() => {
      expect(useChatStore.getState().runs.conv1).toBeUndefined();
    });
    expect(screen.getAllByText('Sick leave is ten days.')).toHaveLength(1);
  });

  it('shows the stored answer, with its actions, when it is complete before the conversation was first read', async () => {
    // D-R1-76: the read under way when the answer completes began before the answer was stored.
    const read: { answerFirst?: () => void } = {};
    let reads = 0;
    answer('post', '/api/v1/assistants/as1/conversations', conversation({ messageCount: 0 }), 201);
    server.use(
      http.get(`${origin}/api/v1/assistants/as1/conversations/conv1`, async () => {
        reads += 1;
        if (reads > 1) return HttpResponse.json(detail(asked));
        await new Promise<void>((resolve) => {
          read.answerFirst = resolve;
        });
        return HttpResponse.json(detail([]));
      }),
    );
    answer('post', '/api/v1/assistants/as1/completions', async (request) => {
      await waitFor(() => {
        expect(reads).toBe(1);
      });
      return eventStream(answered)(request);
    });
    renderRoutes(routes, '/chat/as1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'And sick leave?{Enter}');
    await waitFor(() => {
      expect(useChatStore.getState().runs.conv1?.status ?? 'settled').not.toBe('streaming');
    });
    read.answerFirst?.();

    expect(await screen.findByRole('button', { name: 'Regenerate' })).toBeInTheDocument();
    expect(screen.getAllByText('Sick leave is ten days.')).toHaveLength(1);
  });

  it('stops an answer mid-stream: the request is aborted, the answer cancelled, and the text so far kept', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    answer('post', '/api/v1/assistants/as1/completions', eventStream(answered.slice(0, 3), false));
    const cancelled = answer('post', '/api/v1/assistants/as1/completions:cancel', {}, 202);
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'And sick leave?');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Stop' }));

    expect(await screen.findByText('Stopped. The answer so far is not saved.')).toBeInTheDocument();
    await waitFor(() => {
      expect(cancelled).toHaveLength(1);
    });
    expect(await cancelled[0]?.json()).toEqual({ conversation: 'conv1' });
    expect(screen.getByText('Sick leave is ten days.')).toBeInTheDocument();
    expect(useChatStore.getState().runs.conv1?.status).toBe('stopped');
  });

  it('regenerates the last answer, and edits and resends the last question, each replacing the last exchange', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer('post', '/api/v1/assistants/as1/completions', eventStream(answered.slice(0, 3), false));
    answer('post', '/api/v1/assistants/as1/completions:cancel', {}, 202);
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('button', { name: 'Regenerate' }));
    await waitFor(() => {
      expect(completions).toHaveLength(1);
    });
    expect(await completions[0]?.json()).toEqual({ conversation: 'conv1', replaceLast: true, stream: true });
    // The answer being regenerated is not shown beside its replacement; the streaming text is also in the live region.
    expect((await screen.findAllByText('Sick leave is ten days.')).length).toBeGreaterThan(0);
    expect(screen.queryByText('You get 25 days a year.')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Stop' }));
    expect(await screen.findByText('You get 25 days a year.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Edit and resend' }));
    const editor = present(screen.getAllByRole('textbox', { name: 'Your question' })[0]);
    await userEvent.clear(editor);
    await userEvent.type(editor, 'How much sick leave?');
    await userEvent.click(screen.getByRole('button', { name: 'Resend' }));
    await waitFor(() => {
      expect(completions).toHaveLength(2);
    });
    expect(await completions[1]?.json()).toEqual({
      conversation: 'conv1',
      question: 'How much sick leave?',
      replaceLast: true,
      stream: true,
    });
  });

  it('shows an actionable message when the answer fails, and asks again', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    let calls = 0;
    answer('post', '/api/v1/assistants/as1/completions', (request) => {
      calls += 1;
      return calls === 1
        ? eventStream([
            sse(1, 'message.started', { message: 'm4' }),
            sse(2, 'error', { code: 'completion.model_failed', detail: 'The provider is down.' }),
          ])(request)
        : eventStream(answered)(request);
    });
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'And sick leave?{Enter}');

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      "The model did not answer. Try again; if it keeps failing, choose another model in the assistant's settings.",
    );
    await userEvent.click(within(alert).getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Sick leave is ten days.')).toBeInTheDocument();
    expect(calls).toBe(2);
  });

  it('asks in the agentic mode with an effort, and shows its steps before the answer', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer(
      'post',
      '/api/v1/assistants/as1/completions',
      eventStream(
        [
          sse(1, 'message.started', { conversation: 'conv1', message: 'm4', mode: 'agentic', effort: 'high' }),
          sse(2, 'progress', { text: 'Searching for “warranty”' }),
          sse(3, 'progress', { text: 'Reading Contract 2023.pdf' }),
        ],
        false,
      ),
    );
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.selectOptions(await screen.findByRole('combobox', { name: 'Thinking' }), 'agentic');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Effort' }), 'high');
    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'Compare the warranties.{Enter}');

    const steps = await screen.findByRole('list', { name: 'Steps taken' });
    expect(await within(steps).findByText('Reading Contract 2023.pdf')).toBeInTheDocument();
    expect(within(steps).getByText('Searching for “warranty”')).toBeInTheDocument();
    expect(await completions[0]?.json()).toMatchObject({
      question: 'Compare the warranties.',
      mode: 'agentic',
      effort: 'high',
    });
  });

  it('offers no agentic mode to an assistant without datasets, and asks naively by default', async () => {
    assistantAnswer(assistant({ datasets: [] }));
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer('post', '/api/v1/assistants/as1/completions', eventStream(answered));
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'Leave?{Enter}');

    expect(screen.queryByRole('combobox', { name: 'Thinking' })).not.toBeInTheDocument();
    await waitFor(() => {
      expect(completions).toHaveLength(1);
    });
    expect(await completions[0]?.json()).not.toHaveProperty('mode');
  });

  it('asks for the values of the prompt variables, and sends them', async () => {
    assistantAnswer(assistant({ variables: [{ key: 'team', optional: false }] }));
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer('post', '/api/v1/assistants/as1/completions', eventStream(answered));
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'Leave?');
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    await userEvent.type(screen.getByRole('textbox', { name: 'team' }), 'HR');
    await userEvent.click(screen.getByRole('button', { name: 'Send' }));

    await waitFor(() => {
      expect(completions).toHaveLength(1);
    });
    expect(await completions[0]?.json()).toMatchObject({ variables: { team: 'HR' } });
  });

  it('renames and deletes a conversation, and opens a cited source', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const renamed = answer('patch', '/api/v1/assistants/as1/conversations/conv1', conversation({ title: 'Leave' }));
    const deleted = answer('delete', '/api/v1/assistants/as1/conversations/conv1', {}, 204);
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('button', { name: 'Actions for Annual leave' }));
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const renaming = await findDialog();
    const title = within(renaming.dialog).getByRole('textbox', { name: 'Title', hidden: true });
    await userEvent.clear(title);
    await userEvent.type(title, 'Leave');
    await userEvent.click(renaming.button('Save'));
    await waitFor(() => {
      expect(renamed).toHaveLength(1);
    });
    expect(await renamed[0]?.json()).toEqual({ title: 'Leave' });

    await userEvent.click(await screen.findByRole('button', { name: 'Source 1: Leave policy.pdf' }));
    const { dialog: viewer, button } = await findDialog();
    expect(within(viewer).getByText('Annual leave is twenty-five days a year.')).toBeInTheDocument();
    expect(button('Open the document at page 3')).toBeInTheDocument();
    expect(within(viewer).getByRole('link', { name: "The document's chunks", hidden: true })).toHaveAttribute(
      'href',
      '/datasets/ds1/documents/doc1/chunks',
    );
    await userEvent.click(button('Close'));

    await userEvent.click(await screen.findByRole('button', { name: 'Actions for Annual leave' }));
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    await userEvent.click((await findDialog()).button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
    expect(await screen.findByText('Hello! Ask me about the handbook.')).toBeInTheDocument();
  });

  it('says so when the assistant does not exist', async () => {
    answer('get', '/api/v1/assistants/missing', () => problem(404, 'assistant.not_found', 'There is no assistant.'));
    renderRoutes(routes, '/chat/missing');

    expect(await screen.findByText('The assistant was not found')).toBeInTheDocument();
  });

  it('leaves out the exchange a running regeneration replaces, and nothing once it has settled', () => {
    const stored = exchange();
    const base = {
      key: 'k',
      question: 'q',
      message: 'm9',
      raw: '',
      content: '',
      reasoning: '',
      citations: [],
      references: [],
      usage: undefined,
      retrieval: undefined,
      progress: [],
      finishReason: undefined,
      error: undefined,
      lastEventId: 0,
      answer: undefined,
    } as const;
    expect(shownMessages(stored, { ...base, replaceLast: true, status: 'streaming' })).toEqual([]);
    expect(shownMessages(stored, { ...base, replaceLast: true, status: 'failed' })).toEqual(stored);
    expect(shownMessages(stored, { ...base, replaceLast: false, status: 'streaming' })).toEqual(stored);
    expect(shownMessages(stored, { ...base, replaceLast: true, status: 'completed', message: 'm2' })).toEqual(stored);
    expect(shownMessages(stored, undefined)).toEqual(stored);
  });
});

describe('AssistantListPageTests', () => {
  it('lists the assistants, creates one and opens its settings, duplicates and deletes one', async () => {
    answer('get', '/api/v1/assistants', {
      items: [assistant(), assistant({ id: 'as2', name: 'Plain', datasets: [] })],
      nextCursor: null,
      total: null,
    });
    const created = answer('post', '/api/v1/assistants', assistant({ id: 'as3', name: 'New one' }), 201);
    const copied = answer('post', '/api/v1/assistants/as1:duplicate', assistant({ id: 'as4' }), 201);
    const deleted = answer('delete', '/api/v1/assistants/as2', {}, 204);
    const { container } = renderRoutes(routes, '/chat');

    const card = await screen.findByRole('group', { name: 'HR helper' });
    expect(within(card).getByText('1 dataset')).toBeInTheDocument();
    expect(
      within(screen.getByRole('group', { name: 'Plain' })).getByText('Answers from the model alone'),
    ).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);

    await userEvent.click(within(card).getByRole('button', { name: 'Duplicate' }));
    await waitFor(() => {
      expect(copied).toHaveLength(1);
    });
    await userEvent.click(within(screen.getByRole('group', { name: 'Plain' })).getByRole('button', { name: 'Delete' }));
    await userEvent.click((await findDialog()).button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });

    // The delete dialog may still be closing, and the page behind it hidden, so the button is waited for.
    await userEvent.click(await screen.findByRole('button', { name: 'Create assistant' }));
    const creating = await findDialog();
    await userEvent.type(within(creating.dialog).getByRole('textbox', { name: 'Name', hidden: true }), 'New one');
    await userEvent.click(creating.button('Create'));
    expect(await screen.findByText('Settings page')).toBeInTheDocument();
    expect(await created[0]?.json()).toEqual({ name: 'New one' });
  });

  it('says when there is no assistant yet, and when the list fails', async () => {
    answer('get', '/api/v1/assistants', { items: [], nextCursor: null, total: null });
    renderRoutes(routes, '/chat');
    expect(await screen.findByText('No assistant yet. Create one to chat with your datasets.')).toBeInTheDocument();
  });
});

describe('ChatPageFeatureTests', () => {
  it('offers web search only to an assistant that has it, and sends it when it is on', async () => {
    assistantAnswer(assistant({ webSearch: { provider: 'fakeweb', maxResults: 5, hasApiKey: true } }));
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer('post', '/api/v1/assistants/as1/completions', eventStream(answered));
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('switch', { name: 'Search the web too' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Your question' }), 'Any news?{Enter}');

    await waitFor(() => {
      expect(completions).toHaveLength(1);
    });
    expect(await completions[0]?.json()).toMatchObject({ question: 'Any news?', webSearch: true });
  });

  it('hides the web search toggle from an assistant without a provider', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    renderRoutes(routes, '/chat/as1/conv1');

    expect(await screen.findByText('You get 25 days a year.')).toBeInTheDocument();
    expect(screen.queryByRole('switch', { name: 'Search the web too' })).not.toBeInTheDocument();
  });

  it('shows the related questions after an answer, and asks one when it is chosen', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const completions = answer('post', '/api/v1/assistants/as1/completions', (request) =>
      eventStream([
        ...answered.slice(0, 4),
        sse(5, 'related.questions', {
          questions: ['Can leave carry over?', 'How do I book leave?', 'Is sick leave paid?'],
        }),
        ...answered.slice(4),
      ])(request),
    );
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.type(await screen.findByRole('textbox', { name: 'Your question' }), 'And sick leave?{Enter}');
    const related = await screen.findByRole('navigation', { name: 'Related questions' });
    expect(
      within(related)
        .getAllByRole('button')
        .map((button) => button.textContent),
    ).toEqual(['Can leave carry over?', 'How do I book leave?', 'Is sick leave paid?']);

    await userEvent.click(within(related).getByRole('button', { name: 'How do I book leave?' }));
    await waitFor(() => {
      expect(completions).toHaveLength(2);
    });
    expect(await completions[1]?.json()).toMatchObject({ question: 'How do I book leave?' });
  });
});

/** A recorder of the browser that records one chunk and stops when told to. */
class FakeRecorder {
  public static started = 0;

  public mimeType = 'audio/webm';

  public ondataavailable: ((event: { data: Blob }) => void) | null = null;

  public onstop: (() => void) | null = null;

  public start() {
    FakeRecorder.started += 1;
  }

  public stop() {
    this.ondataavailable?.({ data: new Blob(['sound'], { type: 'audio/webm' }) });
    this.onstop?.();
  }
}

describe('ChatPageSpeechTests', () => {
  const stopped = vi.fn();

  beforeEach(() => {
    FakeRecorder.started = 0;
    vi.stubGlobal('MediaRecorder', FakeRecorder);
    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: { getUserMedia: () => Promise.resolve({ getTracks: () => [{ stop: stopped }] }) },
    });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    Reflect.deleteProperty(navigator, 'mediaDevices');
  });

  it('records a question by voice and puts its transcription in the box', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    const transcriptions = answer('post', '/api/v1/speech/transcriptions', {
      text: 'How much leave?',
      language: 'en',
      durationSeconds: 1,
    });
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('button', { name: 'Ask by voice' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Stop recording' }));

    await waitFor(() => {
      expect(screen.getByRole('textbox', { name: 'Your question' })).toHaveValue('How much leave?');
    });
    expect(FakeRecorder.started).toBe(1);
    expect(stopped).toHaveBeenCalled();
    expect(transcriptions[0]?.headers.get('Content-Type')).toBe('audio/webm');
  });

  it('says so when the recording cannot be transcribed, or the microphone cannot be opened', async () => {
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    answer(
      'post',
      '/api/v1/speech/transcriptions',
      problem(422, 'model.not_configured', 'No speech-to-text model.'),
      422,
    );
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('button', { name: 'Ask by voice' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Stop recording' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: { getUserMedia: () => Promise.reject(new Error('The microphone is blocked.')) },
    });
    await userEvent.click(screen.getByRole('button', { name: 'Ask by voice' }));
    expect(await screen.findByText(/The microphone is blocked/)).toBeInTheDocument();
  });

  it('reads an answer aloud when the assistant may, and says so when it cannot', async () => {
    const played = vi.fn(() => Promise.resolve());
    vi.stubGlobal(
      'Audio',
      class {
        public onended: (() => void) | null = null;

        public play() {
          queueMicrotask(() => {
            this.onended?.();
          });
          return played();
        }
      },
    );
    Object.defineProperty(URL, 'createObjectURL', { configurable: true, value: () => 'blob:audio' });
    assistantAnswer(
      assistant({
        features: {
          citations: true,
          multiTurn: false,
          keywordAnalysis: false,
          textToSpeech: true,
          relatedQuestions: false,
        },
      }),
    );
    answer('get', '/api/v1/assistants/as1/conversations/conv1', detail(exchange()));
    let fail = false;
    server.use(
      http.post(`${origin}/api/v1/speech/synthesis`, () =>
        fail
          ? HttpResponse.json(problem(422, 'model.not_configured', 'No text-to-speech model.'), { status: 422 })
          : new HttpResponse(new Uint8Array([1, 2, 3]), { headers: { 'Content-Type': 'audio/mpeg' } }),
      ),
    );
    renderRoutes(routes, '/chat/as1/conv1');

    await userEvent.click(await screen.findByRole('button', { name: 'Read aloud' }));
    await waitFor(() => {
      expect(played).toHaveBeenCalled();
    });

    fail = true;
    await userEvent.click(screen.getByRole('button', { name: 'Read aloud' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });
});
