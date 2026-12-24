/**
 * A failed call to the routes of Prism-Agents, with the server's problem details when it sent them (design 11, section 9): the stable `code`,
 * whether a retry can succeed, and the trace identifier to quote to whoever runs the host.
 */
export class AgentsError extends Error {
  readonly status: number;
  readonly code: string | null;
  readonly retryable: boolean;
  readonly traceId: string | null;

  constructor(status: number, message: string, code: string | null = null, retryable = false, traceId: string | null = null) {
    super(message);
    this.name = 'AgentsError';
    this.status = status;
    this.code = code;
    this.retryable = retryable;
    this.traceId = traceId;
  }

  /** The settings were changed by someone else since they were read (412, `settings.version_conflict`). */
  get isConflict(): boolean {
    return this.status === 412 || this.code === 'settings.version_conflict';
  }

  /** The run host keeps no queue of approvals (the in-process host): 501, `host.not_supported`. */
  get isNotSupported(): boolean {
    return this.status === 501 || this.code === 'host.not_supported';
  }
}

/** What each status means to an operator, when the server sent no problem details of its own. */
export function describeStatus(status: number): string {
  switch (status) {
    case 0:
      return 'The host could not be reached.';
    case 400:
      return 'The host refused the request as not valid.';
    case 401:
      return 'You are not signed in to the host, or your sign-in has expired. Sign in again.';
    case 403:
      return 'Your credential does not grant this permission.';
    case 404:
      return 'Not found.';
    case 409:
      return 'The request conflicts with the current state.';
    case 412:
      return 'Someone changed this since you read it.';
    case 413:
      return 'The request is too large.';
    case 429:
      return 'Too many requests. Try again shortly.';
    case 501:
      return 'This deployment does not support it.';
    case 503:
      return 'The host or one of its dependencies is unavailable.';
    default:
      return `The host answered ${status}.`;
  }
}

interface ProblemBody {
  detail?: unknown;
  title?: unknown;
  code?: unknown;
  retryable?: unknown;
  traceId?: unknown;
}

export async function errorFrom(response: Response): Promise<AgentsError> {
  let message = describeStatus(response.status);
  let code: string | null = null;
  let retryable = false;
  let traceId: string | null = null;
  try {
    const text = await response.text();
    if (text) {
      const body = JSON.parse(text) as ProblemBody;
      if (typeof body.detail === 'string' && body.detail) message = body.detail;
      else if (typeof body.title === 'string' && body.title) message = body.title;
      if (typeof body.code === 'string') code = body.code;
      retryable = body.retryable === true;
      if (typeof body.traceId === 'string') traceId = body.traceId;
    }
  } catch {
    // no body, or not problem details: keep the status's description
  }
  return new AgentsError(response.status, message, code, retryable, traceId);
}

/** How the console proves who the operator is. It adds no authentication of its own: it uses the host's. */
export type Credential =
  /** The host's own sign-in: its cookie goes with each request to the console's origin. */
  | { kind: 'host' }
  /** A bearer token the operator pasted, kept in this tab only. */
  | { kind: 'token'; token: string };

export interface ClientOptions {
  /** The credential, read at each call. */
  getCredential: () => Credential | null;
  /** Called on 401, so the console can ask the operator to sign in again. */
  onUnauthorized?: () => void;
  /** For tests. */
  fetchImpl?: typeof fetch;
}

export type Client = (path: string, init?: RequestInit) => Promise<Response>;

/**
 * Sends a request with the operator's credential and turns a failure into an AgentsError. A bearer token goes only in the Authorization header,
 * never in a URL, and then no cookie is sent; with the host's sign-in the cookie goes to the console's own origin only. Every request carries
 * `X-Requested-With`, which a host that signs in with cookies can require of state-changing requests, since a form on another site cannot send it.
 */
export function createClient({ getCredential, onUnauthorized, fetchImpl }: ClientOptions): Client {
  return async (path, init = {}) => {
    const headers = new Headers(init.headers);
    const credential = getCredential();
    if (credential?.kind === 'token') headers.set('Authorization', `Bearer ${credential.token}`);
    if (!headers.has('Accept')) headers.set('Accept', 'application/json');
    headers.set('X-Requested-With', 'prism-agents-console');
    let response: Response;
    try {
      response = await (fetchImpl ?? fetch)(path, {
        ...init,
        headers,
        credentials: credential?.kind === 'host' ? 'same-origin' : 'omit',
        cache: 'no-store',
      });
    } catch (cause) {
      if (cause instanceof DOMException && cause.name === 'AbortError') throw cause;
      throw new AgentsError(0, describeStatus(0));
    }
    if (!response.ok) {
      const error = await errorFrom(response);
      if (response.status === 401) onUnauthorized?.();
      throw error;
    }
    return response;
  };
}
