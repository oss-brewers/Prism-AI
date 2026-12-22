import { createPrismRagClient, streamEvents, type components, type ServerEvent } from '@prismrag/client';

import { api, streamHeaders, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type SearchApp = Schemas['SearchAppDto'];
export type SearchAppRequest = Schemas['SearchAppRequest'];
export type SearchFeatures = Schemas['SearchFeatures'];
export type SearchEvent = Schemas['SearchEvent'];
export type SearchDocument = NonNullable<SearchEvent['documents']>[number];
export type SearchHit = SearchDocument['results'][number];

/** A node of a search's mind map. */
export interface MindMapNode {
  readonly label: string;
  readonly children: readonly MindMapNode[];
}
export type PublicSearchApp = Schemas['PublicSearchAppDto'];

/** A search as the page asks it. */
export interface SearchQuery {
  readonly query: string;
  readonly documents?: readonly string[];
  readonly page?: number;
}

/** Follows a search's events: the app's search in the application, the public search on a public page, a script in a test. */
export type SearchStreamer = (
  app: string,
  query: SearchQuery,
  signal: AbortSignal,
) => AsyncIterable<ServerEvent<SearchEvent>>;

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the search apps' server state, by the workspace they are in. */
export const searchAppKeys = {
  all: (workspace: string | undefined) => ['search-apps', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, app: string) => [...searchAppKeys.all(workspace), app] as const,
  publishing: (workspace: string | undefined, app: string) =>
    [...searchAppKeys.one(workspace, app), 'publishing'] as const,
};

/** The search apps the user can see (FR-SRCH-001). */
export function useSearchApps() {
  const workspace = useWorkspace();
  return useApiQuery<SearchApp[]>(searchAppKeys.all(workspace), async () => {
    const { data } = await api.GET('/api/v1/search-apps');
    return data ?? [];
  });
}

/** A search app with its settings. */
export function useSearchApp(app: string) {
  const workspace = useWorkspace();
  return useApiQuery<SearchApp>(searchAppKeys.one(workspace, app), async () => {
    const { data } = await api.GET('/api/v1/search-apps/{searchAppId}', { params: { path: { searchAppId: app } } });
    if (!data) throw new Error('The search app was not found.');
    return data;
  });
}

/** Creates a search app, or replaces one's settings whole. */
export function useSaveSearchApp() {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ app, request }: { app?: string; request: SearchAppRequest }) => {
      const { data } = app
        ? await api.PUT('/api/v1/search-apps/{searchAppId}', { params: { path: { searchAppId: app } }, body: request })
        : await api.POST('/api/v1/search-apps', { body: request });
      return data;
    },
    [searchAppKeys.all(workspace)],
  );
}

/** Deletes a search app. */
export function useDeleteSearchApp() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (app: string) => {
      await api.DELETE('/api/v1/search-apps/{searchAppId}', { params: { path: { searchAppId: app } } });
    },
    [searchAppKeys.all(workspace)],
  );
}

/** Opens a search app to the public, or closes it (FR-SRCH-004). */
export function useSetSearchAppPublishing(app: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (open: boolean) => {
      const { data } = await api.PUT('/api/v1/search-apps/{searchAppId}/publishing', {
        params: { path: { searchAppId: app } },
        body: { public: open },
      });
      return data;
    },
    [searchAppKeys.all(workspace)],
  );
}

/** Issues an embed token for a public search app. */
export function useIssueSearchAppToken(app: string) {
  return useApiMutation(async ({ origins, expiresAt }: { origins: readonly string[]; expiresAt: string }) => {
    const { data } = await api.POST('/api/v1/search-apps/{searchAppId}/embed-tokens', {
      params: { path: { searchAppId: app } },
      body: { allowedOrigins: [...origins], expiresAt },
    });
    return data;
  });
}

function bodyOf(query: SearchQuery): string {
  return JSON.stringify({
    query: query.query,
    ...(query.documents && query.documents.length > 0 ? { documents: [...query.documents] } : {}),
    ...(query.page && query.page > 1 ? { page: query.page } : {}),
  });
}

/** Searches an app and yields the sections of the answer as they come (design 06, section 16). */
export async function* streamSearch(
  app: string,
  query: SearchQuery,
  signal: AbortSignal,
): AsyncGenerator<ServerEvent<SearchEvent>> {
  const post = new Request(`${globalThis.location.origin}/api/v1/search-apps/${encodeURIComponent(app)}/search`, {
    method: 'POST',
    headers: await streamHeaders(),
    body: bodyOf(query),
    credentials: 'include',
  });
  yield* streamEvents<SearchEvent>(post, { signal, retries: 0 });
}

/** The public search app an embed token opens. */
export async function readPublicSearchApp(app: string, token: string): Promise<PublicSearchApp> {
  // The embed token is the credential, sent as a bearer token as a key is.
  const client = createPrismRagClient({ baseUrl: globalThis.location.origin, apiKey: token });
  const { data } = await client.GET('/api/v1/public/search-apps/{searchAppId}', {
    params: { path: { searchAppId: app } },
  });
  if (!data) throw new Error('The search app was not found.');
  return data;
}

/** A streamer of the public search that the embed token opens. */
export function publicSearch(token: string): SearchStreamer {
  return async function* stream(app, query, signal) {
    const post = new Request(
      `${globalThis.location.origin}/api/v1/public/search-apps/${encodeURIComponent(app)}/search`,
      {
        method: 'POST',
        headers: new Headers({
          Authorization: `Bearer ${token}`,
          'Content-Type': 'application/json',
          Accept: 'text/event-stream',
        }),
        body: bodyOf(query),
      },
    );
    yield* streamEvents<SearchEvent>(post, { signal, retries: 0 });
  };
}

/** A highlighted text as parts: the escaped markup undone, each part marked whether it matched. */
export function highlightParts(highlighted: string): { readonly text: string; readonly match: boolean }[] {
  const unescape = (text: string) =>
    text
      .replace(/&lt;/g, '<')
      .replace(/&gt;/g, '>')
      .replace(/&quot;/g, '"')
      .replace(/&#39;/g, "'")
      .replace(/&amp;/g, '&');
  return highlighted
    .split(/(<em>[\s\S]*?<\/em>)/)
    .filter((part) => part.length > 0)
    .map((part) =>
      part.startsWith('<em>') && part.endsWith('</em>')
        ? { text: unescape(part.slice(4, -5)), match: true }
        : { text: unescape(part), match: false },
    );
}
