import { createPrismRagClient, streamEvents, type ServerEvent } from '@prismrag/client';

import type { CompletionEvent } from './assistants';

/** A public assistant as its page shows it. */
export interface PublicAssistant {
  readonly id: string;
  readonly name: string;
  readonly description?: string | null;
  readonly greeting?: string | null;
}

/** What opens a public assistant: the embed token of the page, and the visitor's own id. */
export interface PublicAccess {
  readonly token: string;
  readonly visitor: string;
}

/** The header a visitor names themself by. */
export const visitorHeader = 'X-PrismRag-Visitor';

const visitorKey = 'prismrag.visitor';

/** The visitor's id, kept in the browser so that their conversations are theirs on each visit; a new one without storage. */
export function visitorId(storage: Pick<Storage, 'getItem' | 'setItem'> = globalThis.localStorage): string {
  // Random bytes, not randomUUID: a widget framed by a page served over plain HTTP is not a secure context, where
  // randomUUID does not exist and getRandomValues does.
  const fresh = (): string =>
    Array.from(globalThis.crypto.getRandomValues(new Uint8Array(16)), (byte) =>
      byte.toString(16).padStart(2, '0'),
    ).join('');
  try {
    const kept = storage.getItem(visitorKey);
    if (kept && /^[A-Za-z0-9_-]{1,64}$/.test(kept)) {
      return kept;
    }

    const made = fresh();
    storage.setItem(visitorKey, made);
    return made;
  } catch {
    // Storage that is blocked, as in a third-party frame, keeps nothing: the visit is a visitor of its own.
    return fresh();
  }
}

function headersOf(access: PublicAccess): Headers {
  return new Headers({
    Authorization: `Bearer ${access.token}`,
    [visitorHeader]: access.visitor,
    'Content-Type': 'application/json',
  });
}

function urlOf(path: string): string {
  return `${globalThis.location.origin}/api/v1/public/assistants/${path}`;
}

/** The public assistant the token opens. */
export async function readPublicAssistant(assistant: string, access: PublicAccess): Promise<PublicAssistant> {
  // The embed token is the credential, sent as a bearer token as a key is.
  const client = createPrismRagClient({ baseUrl: globalThis.location.origin, apiKey: access.token });
  const { data } = await client.GET('/api/v1/public/assistants/{assistantId}', {
    params: { path: { assistantId: assistant } },
  });
  return data as PublicAssistant;
}

/** Asks the public assistant a question in the visitor's conversation, and follows the answer's events. */
export async function* streamPublicCompletion(
  assistant: string,
  access: PublicAccess,
  request: { readonly question: string; readonly conversation?: string },
  signal?: AbortSignal,
): AsyncGenerator<ServerEvent<CompletionEvent>> {
  const post = new Request(urlOf(`${encodeURIComponent(assistant)}/completions`), {
    method: 'POST',
    headers: headersOf(access),
    body: JSON.stringify({ ...request, stream: true }),
  });
  yield* streamEvents<CompletionEvent>(post, { retries: 0, ...(signal ? { signal } : {}) });
}
