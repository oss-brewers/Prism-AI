import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import { createAgentsApi, type AgentsApi } from './api/agents';
import { createClient, type Credential } from './api/client';
import { apiBase } from './config';

// The console adds no authentication of its own (design 11, section 9.1): it uses the host's. Either the host's own sign-in, whose cookie the
// browser sends to this origin, or a bearer token the operator pastes. What is kept is kept in this tab's session storage only: never in local
// storage, a cookie of the console's, a URL or a log.
export const CREDENTIAL_KEY = 'prism-agents.credential';
export const TOKEN_KEY = 'prism-agents.token';

interface AuthState {
  credential: Credential | null;
  /** Why the last session ended, when the console ended it. */
  notice: string | null;
  signIn: (credential: Credential) => void;
  signOut: (notice?: string) => void;
  api: AgentsApi;
}

const AuthContext = createContext<AuthState | null>(null);

function readCredential(): Credential | null {
  try {
    const kind = sessionStorage.getItem(CREDENTIAL_KEY);
    if (kind === 'host') return { kind: 'host' };
    const token = sessionStorage.getItem(TOKEN_KEY);
    return kind === 'token' && token ? { kind: 'token', token } : null;
  } catch {
    return null;
  }
}

export function AuthProvider({ children, fetchImpl, base }: { children: ReactNode; fetchImpl?: typeof fetch; base?: string }) {
  const [credential, setCredential] = useState<Credential | null>(readCredential);
  const [notice, setNotice] = useState<string | null>(null);
  const credentialRef = useRef(credential);
  credentialRef.current = credential;

  const signIn = useCallback((value: Credential) => {
    const next: Credential = value.kind === 'token' ? { kind: 'token', token: value.token.trim().replace(/^Bearer\s+/i, '') } : value;
    try {
      sessionStorage.setItem(CREDENTIAL_KEY, next.kind);
      if (next.kind === 'token') sessionStorage.setItem(TOKEN_KEY, next.token);
      else sessionStorage.removeItem(TOKEN_KEY);
    } catch {
      // storage refused: the credential lasts until the page is reloaded
    }
    credentialRef.current = next;
    setNotice(null);
    setCredential(next);
  }, []);

  const signOut = useCallback((reason?: string) => {
    try {
      sessionStorage.removeItem(CREDENTIAL_KEY);
      sessionStorage.removeItem(TOKEN_KEY);
    } catch {
      // nothing stored
    }
    credentialRef.current = null;
    setNotice(reason ?? null);
    setCredential(null);
  }, []);

  const api = useMemo(
    () =>
      createAgentsApi(
        createClient({
          getCredential: () => credentialRef.current,
          onUnauthorized: () =>
            signOut(
              credentialRef.current?.kind === 'token'
                ? 'The host refused the token: it is missing, expired or not issued for this host. Sign in again.'
                : 'The host did not accept your sign-in: you are not signed in to it, or your session has expired. Sign in to the host, then choose it here again.',
            ),
          ...(fetchImpl ? { fetchImpl } : {}),
        }),
        base ?? apiBase(),
      ),
    [fetchImpl, signOut, base],
  );

  const value = useMemo(() => ({ credential, notice, signIn, signOut, api }), [credential, notice, signIn, signOut, api]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const state = useContext(AuthContext);
  if (!state) throw new Error('useAuth is used outside AuthProvider');
  return state;
}

export function useApi(): AgentsApi {
  return useAuth().api;
}

/** What a JWT says about its holder, read without verifying it: for display only. The host verifies the token. */
export interface TokenClaims {
  subject: string | null;
  expires: Date | null;
}

export function readClaims(token: string): TokenClaims | null {
  const parts = token.split('.');
  if (parts.length !== 3 || !parts[1]) return null;
  try {
    const json = atob(parts[1].replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(parts[1].length / 4) * 4, '='));
    const payload = JSON.parse(new TextDecoder().decode(Uint8Array.from(json, (c) => c.charCodeAt(0)))) as Record<string, unknown>;
    const name = payload['name'] ?? payload['preferred_username'] ?? payload['sub'];
    return {
      subject: typeof name === 'string' ? name : null,
      expires: typeof payload['exp'] === 'number' ? new Date(payload['exp'] * 1000) : null,
    };
  } catch {
    return null;
  }
}
