import type { ServerEvent } from '@prismrag/client';
import { create } from 'zustand';

import type { CitationSpan, CompletionEvent, Message, SourceRef } from '@/api/assistants';

/** Where an answer being given stands. */
export type RunStatus = 'streaming' | 'completed' | 'stopped' | 'failed';

/** The tokens an answer took, as the `usage` event gives them. */
export interface RunUsage {
  readonly inputTokens: number;
  readonly outputTokens: number;
  readonly cachedTokens: number;
  readonly reasoningTokens: number;
}

/** What retrieval gave the model, as the `retrieval.completed` event says. */
export interface RunRetrieval {
  readonly supplied: number;
  readonly documents: readonly { readonly document: string; readonly name: string }[];
}

/** An answer as it streams: the store's state of one conversation's current question. */
export interface AnswerRun {
  /** The client's own key of the run, so that events of a run that was replaced are ignored. */
  readonly key: string;
  readonly question: string;
  /** Whether the run replaces the conversation's last exchange (regenerate, edit and resend). */
  readonly replaceLast: boolean;
  /** The id the answer is stored under, from `message.started`. */
  readonly message: string | undefined;
  /** The text as the model wrote it, markers included. */
  readonly raw: string;
  /** What is shown: the stored answer once complete, else the streamed text without its markers. */
  readonly content: string;
  readonly reasoning: string;
  readonly citations: readonly CitationSpan[];
  readonly references: readonly SourceRef[];
  readonly usage: RunUsage | undefined;
  readonly retrieval: RunRetrieval | undefined;
  /** The steps of an agentic answer, in a person's words, as the `progress` events give them (FR-RET-053). */
  readonly progress: readonly string[];
  readonly finishReason: string | null | undefined;
  readonly status: RunStatus;
  readonly error: { readonly code: string; readonly detail: string } | undefined;
  /** The id of the last event applied; an event at or before it is a repeat after a reconnection. */
  readonly lastEventId: number;
  /** The answer as it was stored, from `message.completed`. */
  readonly answer: Message | undefined;
}

const number = (value: number | string | null | undefined) => (typeof value === 'number' ? value : Number(value ?? 0));

/**
 * The streamed text without its citation markers, which the stored answer does not carry either: `[ID:n]` (several
 * numbers in one bracket included) with the space before it, and the start of one the next delta finishes.
 */
export function withoutMarkers(raw: string): string {
  return raw
    .replace(/[ \t]?\[\s*ID\s*:\s*\d+(?:\s*,\s*(?:ID\s*:\s*)?\d+)*\s*\]/gi, '')
    .replace(/[ \t]?\[(?:\s*I(?:D(?:\s*:[\s\d,ID:]*)?)?)?$/i, '');
}

/** A run that has just been asked for. */
export function newRun(key: string, question: string, replaceLast: boolean): AnswerRun {
  return {
    key,
    question,
    replaceLast,
    message: undefined,
    raw: '',
    content: '',
    reasoning: '',
    citations: [],
    references: [],
    usage: undefined,
    retrieval: undefined,
    progress: [],
    finishReason: undefined,
    status: 'streaming',
    error: undefined,
    lastEventId: 0,
    answer: undefined,
  };
}

/**
 * Applies one event of the answer's stream to its run. An event that repeats one already applied (a reconnection),
 * that names another answer, or that arrives after the run ended changes nothing.
 */
export function reduce(run: AnswerRun, event: ServerEvent<CompletionEvent>): AnswerRun {
  const id = event.id === undefined ? undefined : Number(event.id);
  if (id !== undefined && Number.isFinite(id) && id <= run.lastEventId) {
    return run;
  }

  if (run.status !== 'streaming') {
    return run;
  }

  const data = event.data;
  // The answer an event names: the start names it, and the completion carries it.
  const named = data.message ?? data.answer?.id;
  if (run.message !== undefined && named && named !== run.message) {
    return run;
  }

  const next = { ...run, lastEventId: id !== undefined && Number.isFinite(id) ? id : run.lastEventId };
  switch (event.event) {
    case 'message.started':
      return { ...next, message: data.message ?? run.message };
    case 'retrieval.completed':
      return {
        ...next,
        retrieval: {
          supplied: number(data.supplied),
          documents: (data.documents ?? []).map((document) => ({ document: document.document, name: document.name })),
        },
      };
    case 'progress':
      return data.text ? { ...next, progress: [...run.progress, data.text] } : next;
    case 'reasoning.delta':
      return { ...next, reasoning: run.reasoning + (data.text ?? '') };
    case 'content.delta': {
      const raw = run.raw + (data.text ?? '');
      return { ...next, raw, content: withoutMarkers(raw) };
    }
    case 'citations':
      return { ...next, citations: data.citations ?? [], references: data.references ?? [] };
    case 'usage':
      return {
        ...next,
        usage: data.usage
          ? {
              inputTokens: number(data.usage.inputTokens),
              outputTokens: number(data.usage.outputTokens),
              cachedTokens: number(data.usage.cachedTokens),
              reasoningTokens: number(data.usage.reasoningTokens),
            }
          : run.usage,
      };
    case 'message.completed': {
      const answer = data.answer ?? undefined;
      return {
        ...next,
        status: 'completed',
        finishReason: data.finishReason ?? answer?.finishReason,
        answer,
        message: answer?.id ?? run.message,
        content: answer?.content ?? run.content,
        citations: answer?.citations ?? run.citations,
        references: answer?.references ?? run.references,
      };
    }
    case 'error':
      return {
        ...next,
        status: 'failed',
        error: { code: data.code ?? 'completion.failed', detail: data.detail ?? '' },
      };
    default:
      return next;
  }
}

interface ChatState {
  /** The current run of each conversation, by conversation. */
  readonly runs: Readonly<Record<string, AnswerRun>>;
  /**
   * The follow-up questions suggested after each conversation's last answer (FR-CHAT-017), kept apart from its run
   * so that they stay once the stored answer is shown, and dropped when the next question is asked.
   */
  readonly suggestions: Readonly<Record<string, readonly string[]>>;
  readonly begin: (conversation: string, key: string, question: string, replaceLast: boolean) => void;
  readonly apply: (conversation: string, key: string, event: ServerEvent<CompletionEvent>) => void;
  readonly stop: (conversation: string, key: string) => void;
  readonly fail: (conversation: string, key: string, code: string, detail: string) => void;
  readonly clear: (conversation: string) => void;
}

/** Changes the run of a conversation when it is still the run of that key. */
function change(
  runs: Readonly<Record<string, AnswerRun>>,
  conversation: string,
  key: string,
  update: (run: AnswerRun) => AnswerRun,
): Readonly<Record<string, AnswerRun>> {
  const run = runs[conversation];
  if (run?.key !== key) {
    return runs;
  }

  const changed = update(run);
  return changed === run ? runs : { ...runs, [conversation]: changed };
}

/** The answers being given, outside React so that a stream feeds it as its events arrive (design 08 §4.1). */
export const useChatStore = create<ChatState>((set) => ({
  runs: {},
  suggestions: {},
  begin: (conversation, key, question, replaceLast) => {
    set((state) => ({
      runs: { ...state.runs, [conversation]: newRun(key, question, replaceLast) },
      suggestions: { ...state.suggestions, [conversation]: [] },
    }));
  },
  apply: (conversation, key, event) => {
    set((state) =>
      event.event === 'related.questions' && state.runs[conversation]?.key === key
        ? { suggestions: { ...state.suggestions, [conversation]: event.data.questions ?? [] } }
        : { runs: change(state.runs, conversation, key, (run) => reduce(run, event)) },
    );
  },
  stop: (conversation, key) => {
    set((state) => ({
      runs: change(state.runs, conversation, key, (run) =>
        run.status === 'streaming' ? { ...run, status: 'stopped' } : run,
      ),
    }));
  },
  fail: (conversation, key, code, detail) => {
    set((state) => ({
      runs: change(state.runs, conversation, key, (run) =>
        run.status === 'streaming' ? { ...run, status: 'failed', error: { code, detail } } : run,
      ),
    }));
  },
  clear: (conversation) => {
    set((state) => {
      return { runs: Object.fromEntries(Object.entries(state.runs).filter(([key]) => key !== conversation)) };
    });
  },
}));
