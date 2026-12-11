import { streamEvents, type components, type ServerEvent } from '@prismrag/client';

import { api, streamHeaders, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Assistant = Schemas['AssistantDto'];
export type AssistantRequest = Schemas['AssistantRequest'];
export type PromptVariable = Schemas['PromptVariable'];
export type Conversation = Schemas['ConversationDto'];
export type ConversationDetail = Schemas['ConversationDetailDto'];
export type Message = Schemas['MessageDto'];
export type CitationSpan = Schemas['CitationSpan'];
export type SourceRef = Schemas['SourceRef'];
export type CompletionRequest = Schemas['CompletionRequest'];
export type CompletionEvent = Schemas['CompletionEvent'];
export type AgenticTemplate = Schemas['AgenticTemplateDto'];

/** The most messages a conversation page holds; a page reads them all at once up to this many. */
export const messagePage = 200;

/** The keys of the chat pages' server state, by the workspace they act in. */
export const assistantKeys = {
  all: (workspace: string | undefined) => ['assistants', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, assistant: string) =>
    ['assistants', workspace ?? 'personal', assistant] as const,
  conversations: (workspace: string | undefined, assistant: string) =>
    ['assistants', workspace ?? 'personal', assistant, 'conversations'] as const,
  conversation: (workspace: string | undefined, assistant: string, conversation: string) =>
    ['assistants', workspace ?? 'personal', assistant, 'conversations', conversation] as const,
};

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The caller's assistants (FR-CHAT-001); each is private to its creator. */
export function useAssistants() {
  const workspace = useWorkspace();
  return useApiQuery<Assistant[]>(
    assistantKeys.all(workspace),
    async () => (await api.GET('/api/v1/assistants', { params: { query: { limit: 200 } } })).data?.items ?? [],
  );
}

/** An assistant, with the entity tag a change of it must carry. */
export function useAssistant(assistant: string) {
  const workspace = useWorkspace();
  return useApiQuery<{ assistant: Assistant; etag: string }>(assistantKeys.one(workspace, assistant), async () => {
    const { data, response } = await api.GET('/api/v1/assistants/{assistantId}', {
      params: { path: { assistantId: assistant } },
    });
    if (!data) {
      throw new Error('The assistant was not found.');
    }

    return { assistant: data, etag: response.headers.get('ETag') ?? '' };
  });
}

export function useCreateAssistant() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: AssistantRequest) => (await api.POST('/api/v1/assistants', { body: request })).data,
    [assistantKeys.all(workspace)],
  );
}

/**
 * Replaces an assistant's settings; a version changed since it was read is refused with 412. `onSaved` is told once the
 * assistant has been read again: it belongs to the mutation, not to a call of `mutate`, because the read gives a new
 * version, which can replace the form that called `mutate` before that call's own callback runs, and then the callback
 * is not run at all.
 */
export function useUpdateAssistant(assistant: string, onSaved?: () => void) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ request, etag }: { request: AssistantRequest; etag: string }) =>
      (
        await api.PUT('/api/v1/assistants/{assistantId}', {
          params: { path: { assistantId: assistant } },
          headers: { 'If-Match': etag },
          body: request,
        })
      ).data,
    [assistantKeys.all(workspace), assistantKeys.one(workspace, assistant)],
    {
      onSuccess: () => {
        onSaved?.();
      },
    },
  );
}

/** The agentic instruction template an assistant uses: its own, or the shipped one (FR-RET-052). */
export function useAgenticTemplate(assistant: string) {
  const workspace = useWorkspace();
  return useApiQuery<AgenticTemplate>([...assistantKeys.one(workspace, assistant), 'agentic-template'], async () => {
    const { data } = await api.GET('/api/v1/assistants/{assistantId}/agentic-template', {
      params: { path: { assistantId: assistant } },
    });
    if (!data) {
      throw new Error('The template was not found.');
    }

    return data;
  });
}

/** Keeps a template of the assistant's own, or, given none, goes back to the shipped one. */
export function useSetAgenticTemplate(assistant: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (template: string | null) =>
      template === null
        ? (
            await api.DELETE('/api/v1/assistants/{assistantId}/agentic-template', {
              params: { path: { assistantId: assistant } },
            })
          ).data
        : (
            await api.PUT('/api/v1/assistants/{assistantId}/agentic-template', {
              params: { path: { assistantId: assistant } },
              body: { template },
            })
          ).data,
    [assistantKeys.one(workspace, assistant)],
  );
}

export function useDuplicateAssistant() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (assistant: string) =>
      (
        await api.POST('/api/v1/assistants/{assistantId}:duplicate', {
          params: { path: { assistantId: assistant } },
          body: {},
        })
      ).data,
    [assistantKeys.all(workspace)],
  );
}

export function useDeleteAssistant() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (assistant: string) => {
      await api.DELETE('/api/v1/assistants/{assistantId}', { params: { path: { assistantId: assistant } } });
    },
    [assistantKeys.all(workspace)],
  );
}

/** The images an avatar may be, and the largest, as the API takes them (FR-CHAT-001). */
export const avatarTypes = ['image/png', 'image/jpeg', 'image/webp'] as const;
export const avatarMaximumBytes = 4 * 1024 * 1024;

/**
 * An assistant's avatar as an address the page can show: the image is fetched with the session and the workspace,
 * which an image element would not send, and shown from memory. A new version of the assistant reads it again.
 */
export function useAssistantAvatar(assistant: Assistant | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<Blob>(
    [...assistantKeys.one(workspace, assistant?.id ?? ''), 'avatar', assistant?.updatedAt ?? ''],
    async () => {
      const { data } = await api.GET('/api/v1/assistants/{assistantId}/avatar', {
        params: { path: { assistantId: assistant?.id ?? '' } },
        parseAs: 'blob',
      });
      if (!data) {
        throw new Error('The assistant has no avatar.');
      }

      return data;
    },
    assistant?.hasAvatar === true,
  );
}

/** Gives an assistant a new avatar from an image file, or takes it away with none. */
export function useChangeAvatar(assistant: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (image: File | null) => {
      if (image === null) {
        return (
          await api.DELETE('/api/v1/assistants/{assistantId}/avatar', { params: { path: { assistantId: assistant } } })
        ).data;
      }

      return (
        await api.PUT('/api/v1/assistants/{assistantId}/avatar', {
          params: { path: { assistantId: assistant } },
          // The image is the body as it is; the API reads its kind from its bytes.
          body: image as unknown as string,
          bodySerializer: (body: unknown) => body as Blob,
          headers: { 'Content-Type': image.type || 'application/octet-stream' },
        })
      ).data;
    },
    [assistantKeys.all(workspace), assistantKeys.one(workspace, assistant)],
  );
}

/** The caller's conversations with an assistant, the latest first (FR-CHAT-014). */
export function useConversations(assistant: string) {
  const workspace = useWorkspace();
  return useApiQuery<Conversation[]>(
    assistantKeys.conversations(workspace, assistant),
    async () =>
      (
        await api.GET('/api/v1/assistants/{assistantId}/conversations', {
          params: { path: { assistantId: assistant }, query: { limit: 200 } },
        })
      ).data?.items ?? [],
  );
}

/** A conversation with its messages, oldest first; none is read without a conversation. */
export function useConversation(assistant: string, conversation: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<ConversationDetail>(
    assistantKeys.conversation(workspace, assistant, conversation ?? ''),
    async () => {
      const { data } = await api.GET('/api/v1/assistants/{assistantId}/conversations/{conversationId}', {
        params: {
          path: { assistantId: assistant, conversationId: conversation ?? '' },
          query: { limit: messagePage },
        },
      });
      if (!data) {
        throw new Error('The conversation was not found.');
      }

      return data;
    },
    conversation !== undefined,
  );
}

export function useCreateConversation(assistant: string) {
  const workspace = useWorkspace();
  return useApiMutation(async () => {
    const { data } = await api.POST('/api/v1/assistants/{assistantId}/conversations', {
      params: { path: { assistantId: assistant } },
      body: {},
    });
    if (!data) {
      throw new Error('The conversation was not created.');
    }

    return data;
  }, [assistantKeys.conversations(workspace, assistant)]);
}

export function useRenameConversation(assistant: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ conversation, title }: { conversation: string; title: string }) =>
      (
        await api.PATCH('/api/v1/assistants/{assistantId}/conversations/{conversationId}', {
          params: { path: { assistantId: assistant, conversationId: conversation } },
          body: { title },
        })
      ).data,
    [assistantKeys.conversations(workspace, assistant)],
  );
}

export function useDeleteConversation(assistant: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (conversation: string) => {
      await api.DELETE('/api/v1/assistants/{assistantId}/conversations/{conversationId}', {
        params: { path: { assistantId: assistant, conversationId: conversation } },
      });
    },
    [assistantKeys.conversations(workspace, assistant)],
  );
}

/** What the user thought of an answer: 1 for good, −1 for bad, or none to take it back. */
export function useSetFeedback(assistant: string, conversation: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ message, rating }: { message: string; rating: 1 | -1 | null }) =>
      (
        await api.PUT('/api/v1/assistants/{assistantId}/conversations/{conversationId}/messages/{messageId}/feedback', {
          params: { path: { assistantId: assistant, conversationId: conversation, messageId: message } },
          body: rating === null ? null : { rating },
        })
      ).data,
    [assistantKeys.conversation(workspace, assistant, conversation)],
  );
}

/** How a completion is followed. */
export interface CompletionStreamOptions {
  readonly signal?: AbortSignal;
  /** The id of the last event seen, to resume after it. */
  readonly lastEventId?: string;
  /** How many times a dropped stream is resumed; 3 by default. */
  readonly retries?: number;
}

function headers(): Promise<Headers> {
  return streamHeaders();
}

/**
 * Asks an assistant a question and yields the events of its answer as they arrive (FR-CHAT-005, FR-API-005). The
 * request names its conversation, so a stream that drops is resumed with `Last-Event-ID` and only later events arrive.
 * A refusal before the answer begins is thrown as an `ApiError`.
 */
export async function* streamCompletion(
  assistant: string,
  request: CompletionRequest,
  options: CompletionStreamOptions = {},
): AsyncGenerator<ServerEvent<CompletionEvent>> {
  const post = new Request(
    `${globalThis.location.origin}/api/v1/assistants/${encodeURIComponent(assistant)}/completions`,
    {
      method: 'POST',
      headers: await headers(),
      body: JSON.stringify({ ...request, stream: true }),
      credentials: 'include',
    },
  );
  yield* streamEvents<CompletionEvent>(post, {
    retries: options.retries ?? 3,
    ...(options.signal ? { signal: options.signal } : {}),
    ...(options.lastEventId ? { lastEventId: options.lastEventId } : {}),
  });
}

/** Stops the answer a conversation is giving; one that already finished is left as it is. */
export async function cancelCompletion(assistant: string, conversation: string): Promise<void> {
  await api.POST('/api/v1/assistants/{assistantId}/completions:cancel', {
    params: { path: { assistantId: assistant } },
    body: { conversation },
  });
}

export type WebSearchProvider = Schemas['WebSearchProviderDto'];
export type WebSearchSettings = Schemas['WebSearchSettings'];

/** The web search providers an assistant may use (FR-CHAT-012): the enabled plugins. */
export function useWebSearchProviders() {
  const workspace = useWorkspace();
  return useApiQuery<WebSearchProvider[]>(
    ['web-search-providers', workspace ?? 'personal'],
    async () => (await api.GET('/api/v1/web-search-providers')).data ?? [],
  );
}

/** What a recording said (FR-CHAT-016), transcribed by the workspace's speech-to-text model. */
export async function transcribe(audio: Blob): Promise<string> {
  const { data } = await api.POST('/api/v1/speech/transcriptions', {
    // The recording is the body as it is.
    body: audio as unknown as never,
    bodySerializer: (body: unknown) => body as Blob,
    headers: { 'Content-Type': audio.type || 'application/octet-stream' },
  });
  return data?.text ?? '';
}

/**
 * A text read aloud (FR-CHAT-016) by the workspace's text-to-speech model. The audio streams as it is produced; the
 * page plays it once it has arrived.
 */
export async function synthesize(text: string, signal?: AbortSignal): Promise<Blob> {
  const { data } = await api.POST('/api/v1/speech/synthesis', {
    body: { text },
    parseAs: 'blob',
    ...(signal ? { signal } : {}),
  });
  if (!data) {
    throw new Error('The answer could not be read aloud.');
  }

  return data;
}
