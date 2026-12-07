import { createPrismRagClient, type PrismRagClient } from '@prismrag/client';
import { create } from 'zustand';

import { i18n } from '@/i18n/i18n';

/** What the browser keeps of the session: the workspace it acts in and the anti-forgery token of the session. */
interface SessionState {
  readonly workspace: string | undefined;
  readonly antiforgery: string | undefined;
  readonly setWorkspace: (workspace: string | undefined) => void;
  readonly setAntiforgery: (token: string | undefined) => void;
}

const workspaceKey = 'prismrag.workspace';

function storedWorkspace(): string | undefined {
  try {
    return window.localStorage.getItem(workspaceKey) ?? undefined;
  } catch {
    return undefined;
  }
}

/** The session's state, outside React so that the client reads it on every request. */
export const useSessionStore = create<SessionState>((set) => ({
  workspace: storedWorkspace(),
  antiforgery: undefined,
  setWorkspace: (workspace) => {
    try {
      if (workspace) {
        window.localStorage.setItem(workspaceKey, workspace);
      } else {
        window.localStorage.removeItem(workspaceKey);
      }
    } catch {
      // A browser that keeps nothing still switches for this tab.
    }

    set({ workspace });
  },
  setAntiforgery: (antiforgery) => {
    set({ antiforgery });
  },
}));

/** The one client of the web app: the session cookie, the workspace switched to, and the anti-forgery token. */
export const api: PrismRagClient = createPrismRagClient({
  // The page's own origin: the API host serves the web client.
  baseUrl: globalThis.location.origin,
  workspace: () => useSessionStore.getState().workspace,
  // The server titles its problems, and writes the emails a request sends, in the language the interface shows.
  language: () => i18n.language,
  // A reloaded page keeps the session cookie but not the token, so the first change it makes fetches one.
  antiforgeryToken: async () => useSessionStore.getState().antiforgery ?? (await refreshAntiforgery()),
});

/** Fetches a fresh anti-forgery token; the token belongs to the user, so it is fetched again after signing in or out. */
export async function refreshAntiforgery(): Promise<string | undefined> {
  const { data } = await api.GET('/api/v1/auth/antiforgery');
  useSessionStore.getState().setAntiforgery(data?.token);
  return data?.token;
}

/**
 * The headers of a request the client sends itself, as a stream of server events is: JSON, the workspace switched to
 * and the anti-forgery token of the session.
 */
export async function streamHeaders(contentType = 'application/json'): Promise<Headers> {
  const { workspace, antiforgery } = useSessionStore.getState();
  const token = antiforgery ?? (await refreshAntiforgery());
  const sent = new Headers({ 'Content-Type': contentType, 'Accept-Language': i18n.language });
  if (workspace) {
    sent.set('X-Workspace-Id', workspace);
  }

  if (token) {
    sent.set('X-CSRF-TOKEN', token);
  }

  return sent;
}
