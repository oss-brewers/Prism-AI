import { ApiError, type ServerEvent } from '@prismrag/client';
import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef } from 'react';

import {
  assistantKeys,
  cancelCompletion,
  streamCompletion,
  type CompletionEvent,
  type CompletionRequest,
  type CompletionStreamOptions,
} from '@/api/assistants';
import { useSessionStore } from '@/api/client';

import { useChatStore } from './chatStore';

/** Follows the answer to a request: `streamCompletion` in the application, a scripted stream in a test. */
export type CompletionStreamer = (
  assistant: string,
  request: CompletionRequest,
  options: CompletionStreamOptions,
) => AsyncIterable<ServerEvent<CompletionEvent>>;

/** What a question to an assistant asks. */
export interface Ask {
  readonly conversation: string;
  /** The question shown while it is answered; for a regeneration, the last question. */
  readonly question: string;
  /** The question sent; none asks the last question again. */
  readonly send?: string;
  readonly replaceLast?: boolean;
  readonly variables?: Record<string, string>;
  /** The thinking mode (FR-CHAT-011): naive by default, or agentic with an effort level. */
  readonly mode?: 'naive' | 'agentic';
  readonly effort?: string;
  /** Whether the web is searched for this question too (FR-CHAT-012). */
  readonly webSearch?: boolean;
}

let runs = 0;

/** A key unique to the page for each run. */
function nextKey(): string {
  runs += 1;
  return `run-${String(runs)}`;
}

/**
 * Runs one completion into the chat store: begins the run, applies each event of the stream to it, and ends it as
 * stopped when the signal aborts or as failed, with the problem's code, when the request or the stream fails. It
 * returns the run's key.
 */
export async function runCompletion(
  assistant: string,
  ask: Ask,
  signal: AbortSignal,
  stream: CompletionStreamer = streamCompletion,
  onKey?: (key: string) => void,
): Promise<string> {
  const store = useChatStore.getState();
  const key = nextKey();
  onKey?.(key);
  store.begin(ask.conversation, key, ask.question, ask.replaceLast ?? false);
  const request: CompletionRequest = {
    conversation: ask.conversation,
    ...(ask.send !== undefined ? { question: ask.send } : {}),
    ...(ask.replaceLast ? { replaceLast: true } : {}),
    ...(ask.variables ? { variables: ask.variables } : {}),
    ...(ask.mode === 'agentic' ? { mode: 'agentic', ...(ask.effort ? { effort: ask.effort } : {}) } : {}),
    ...(ask.webSearch ? { webSearch: true } : {}),
  };
  try {
    for await (const event of stream(assistant, request, { signal })) {
      useChatStore.getState().apply(ask.conversation, key, event);
    }

    // A stream that ended without its final event was cut off.
    const run = useChatStore.getState().runs[ask.conversation];
    if (run?.key === key && run.status === 'streaming') {
      useChatStore.getState().fail(ask.conversation, key, 'completion.interrupted', '');
    }
  } catch (error) {
    if (signal.aborted) {
      useChatStore.getState().stop(ask.conversation, key);
    } else if (error instanceof ApiError) {
      useChatStore.getState().fail(ask.conversation, key, error.code, error.message);
    } else {
      useChatStore.getState().fail(ask.conversation, key, 'completion.unreachable', String(error));
    }
  }

  return key;
}

/**
 * The hook of the chat page (design 08 §4.1): asks a question and feeds its events to the chat store, resuming a
 * dropped stream with `Last-Event-ID`; stops it through an `AbortController` and the cancellation route; and once an
 * answer is stored, reads the conversation and the list again. A page that is left stops its answers.
 */
export function useCompletionStream(assistant: string, stream: CompletionStreamer = streamCompletion) {
  const queryClient = useQueryClient();
  const workspace = useSessionStore((state) => state.workspace);
  const controllers = useRef(new Map<string, { controller: AbortController; key: string }>());

  useEffect(() => {
    const running = controllers.current;
    return () => {
      for (const { controller } of running.values()) {
        controller.abort();
      }

      running.clear();
    };
  }, []);

  const ask = useCallback(
    async (question: Ask) => {
      controllers.current.get(question.conversation)?.controller.abort();
      const controller = new AbortController();
      const key = await runCompletion(assistant, question, controller.signal, stream, (started) => {
        controllers.current.set(question.conversation, { controller, key: started });
      });
      if (controllers.current.get(question.conversation)?.key === key) {
        controllers.current.delete(question.conversation);
      }

      if (useChatStore.getState().runs[question.conversation]?.status === 'completed') {
        // A first read still under way began before the answer was stored, and a query without data yet joins that read
        // instead of reading again: the answer would stay without its actions until the page was loaded again (D-R1-76).
        // The key of the list is the beginning of the conversation's, so both are stopped, and both read again.
        const stored = { queryKey: assistantKeys.conversations(workspace, assistant) };
        await queryClient.cancelQueries(stored);
        await queryClient.invalidateQueries(stored);
      }
    },
    [assistant, queryClient, stream, workspace],
  );

  const stop = useCallback(
    async (conversation: string) => {
      const running = controllers.current.get(conversation);
      if (!running) {
        return;
      }

      running.controller.abort();
      useChatStore.getState().stop(conversation, running.key);
      controllers.current.delete(conversation);
      try {
        await cancelCompletion(assistant, conversation);
      } catch {
        // An answer that finished meanwhile is not running; the stop holds either way.
      }
    },
    [assistant],
  );

  return { ask, stop };
}
