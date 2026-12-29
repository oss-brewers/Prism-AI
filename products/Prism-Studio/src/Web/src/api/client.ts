// The only caller of fetch (L10, section 3.1). A typed client over openapi-fetch for every described route (schema.gen.ts, generated
// from the committed openapi/v1.json) and every route Studio does not serve yet (pending.ts). A failed answer rejects with an ApiError;
// a successful one resolves with openapi-fetch's { data, response }.
import createClient, { type Client, type Middleware } from 'openapi-fetch';
import type { pendingPaths } from './pending';
import { ApiError, isAbort, toApiError, unreachable } from './problems';
import type { paths as ContextPaths } from './context.gen';
import type { paths } from './schema.gen';

export type StudioPaths = paths & pendingPaths;

export interface ClientOptions {
  /** Same origin unless set (L10, section 3.1). */
  baseUrl?: string;
  /** The fetch to call; the browser's by default. Tests and the mock server set it. */
  fetch?: (request: Request) => Promise<Response>;
  /**
   * A development key sent as a bearer before sign-in exists. Honoured only in a development build: a production build compiles the
   * branch away (L10, section 12), and the build's bundle check fails if it is present.
   */
  credential?: () => string | undefined;
  /** The forgery token's cookie, read from document.cookie unless set. */
  cookies?: () => string;
}

/** The readable cookie that carries the forgery token (L08, section 1: double submit). */
export const forgeryCookie = 'prism-studio-csrf';
export const forgeryHeader = 'X-CSRF-Token';

const safeMethods = new Set(['GET', 'HEAD', 'OPTIONS', 'TRACE']);

let settings: ClientOptions = {};

function readCookie(name: string, source: string): string | undefined {
  for (const part of source.split(';')) {
    const [key, ...rest] = part.trim().split('=');
    if (key === name) return decodeURIComponent(rest.join('='));
  }
  return undefined;
}

function cookieSource(): string {
  if (settings.cookies) return settings.cookies();
  return typeof document === 'undefined' ? '' : document.cookie;
}

/** The headers every request carries: the forgery token on an unsafe method, and in development the development bearer. */
function prepare(request: Request): Request {
  if (!safeMethods.has(request.method.toUpperCase())) {
    const token = readCookie(forgeryCookie, cookieSource());
    if (token !== undefined && !request.headers.has(forgeryHeader)) request.headers.set(forgeryHeader, token);
  }
  if (__STUDIO_DEV_CREDENTIAL__) {
    const key = settings.credential?.() ?? developmentKey();
    if (key && !request.headers.has('Authorization')) request.headers.set('Authorization', `Bearer ${key}`);
  }
  return request;
}

const middleware: Middleware = {
  onRequest({ request }) {
    return prepare(request);
  },
  async onResponse({ response }) {
    if (response.ok || response.status === 304) return response;
    throw await toApiError(response);
  },
  onError({ error }) {
    if (error instanceof ApiError) return error;
    if (isAbort(error)) return error as Error;
    return unreachable(error);
  },
};

/** The development key: from the environment of `npm run dev`, or the developer's local settings. Never in a production build. */
function developmentKey(): string | undefined {
  if (!__STUDIO_DEV_CREDENTIAL__) return undefined;
  const fromEnvironment = import.meta.env.VITE_STUDIO_DEV_KEY as string | undefined;
  if (fromEnvironment) return fromEnvironment;
  try {
    return globalThis.localStorage?.getItem('prism.studio.devCredential') ?? undefined;
  } catch {
    return undefined;
  }
}

function send(request: Request): Promise<Response> {
  return settings.fetch ? settings.fetch(request) : globalThis.fetch(request);
}

function create(): Client<StudioPaths> {
  const client = createClient<StudioPaths>({
    baseUrl: settings.baseUrl ?? '',
    credentials: 'same-origin',
    fetch: send,
  });
  client.use(middleware);
  return client;
}

/** The client. Every query passes TanStack Query's signal: `api.GET(path, { params, signal })`. */
export let api: Client<StudioPaths> = create();

export function configureClient(options: ClientOptions): void {
  settings = { ...options };
  api = create();
}

/**
 * A client for a context binding's own API, forwarded by Studio (design 05, section 3.4; L06, section 7.2): its paths and types are the
 * context component's description (context.gen.ts), under /api/v1/workspaces/{workspace}/context/{binding}. Same headers, same problems.
 */
export function contextClient(workspace: string, binding: string): Client<ContextPaths> {
  const client = createClient<ContextPaths>({
    baseUrl: `${settings.baseUrl ?? ''}/api/v1/workspaces/${encodeURIComponent(workspace)}/context/${encodeURIComponent(binding)}`,
    credentials: 'same-origin',
    fetch: send,
  });
  client.use(middleware);
  return client;
}

/** The address of a forwarded path, for a stream or an upload. */
export function contextPath(workspace: string, binding: string, path: string): string {
  return `/api/v1/workspaces/${encodeURIComponent(workspace)}/context/${encodeURIComponent(binding)}${path}`;
}

/** A raw request for what openapi-fetch does not model: a stream (sse.ts) or a file. Same headers, same problems. */
export function request(input: string, init: RequestInit = {}): Promise<Response> {
  return sendRequest(buildRequest(input, init));
}

/** A Request against Studio's origin (or the configured base). */
export function buildRequest(input: string, init: RequestInit = {}): Request {
  return new Request(new URL(input, settings.baseUrl || globalThis.location?.origin || 'http://localhost'), {
    credentials: 'same-origin',
    ...init,
  });
}

/** Sends a built Request with the client's headers; rejects with an ApiError on a failed answer. */
export async function sendRequest(req: Request): Promise<Response> {
  let response: Response;
  try {
    response = await send(prepare(req));
  } catch (error) {
    if (isAbort(error)) throw error;
    throw unreachable(error);
  }
  if (!response.ok) throw await toApiError(response);
  return response;
}

/**
 * Uploads a file as multipart form data with its progress (0 to 1). XMLHttpRequest reports an upload's progress where fetch cannot; it
 * carries the same headers as every request. With a configured fetch (a test, a host's own transport) the upload goes through it and
 * reports its progress only at the end.
 */
export async function upload<T>(path: string, file: File, onProgress: (fraction: number) => void, signal?: AbortSignal): Promise<T> {
  const form = new FormData();
  form.append('file', file, file.name);
  // The headers come from a request without the body; the body goes as it is, so that no copy of the file is made.
  const req = prepare(buildRequest(path, { method: 'POST' }));
  if (settings.fetch || typeof XMLHttpRequest === 'undefined') {
    const response = await sendRequest(new Request(req.url, { method: 'POST', headers: req.headers, body: form, credentials: req.credentials, ...(signal ? { signal } : {}) }));
    onProgress(1);
    return (await response.json()) as T;
  }
  return new Promise<T>((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open('POST', req.url);
    xhr.withCredentials = false;
    req.headers.forEach((value, name) => { if (name.toLowerCase() !== 'content-type') xhr.setRequestHeader(name, value); });
    xhr.upload.onprogress = (e) => { if (e.lengthComputable && e.total > 0) onProgress(e.loaded / e.total); };
    xhr.onerror = () => reject(unreachable(new Error('The upload could not reach Studio.')));
    xhr.onabort = () => reject(new DOMException('The upload was stopped.', 'AbortError'));
    xhr.onload = () => {
      const response = new Response(xhr.responseText, { status: xhr.status, headers: { 'Content-Type': xhr.getResponseHeader('Content-Type') ?? 'application/json' } });
      if (!response.ok) { void toApiError(response).then(reject); return; }
      onProgress(1);
      resolve(JSON.parse(xhr.responseText || 'null') as T);
    };
    signal?.addEventListener('abort', () => xhr.abort(), { once: true });
    xhr.send(form);
  });
}

/** A key for a create: made once per form submission and kept across its retries (L09, section 1). */
export function idempotencyKey(): string {
  return crypto.randomUUID();
}

/** The entity tag of a read, to send back as If-Match on the update (L09, section 1). */
export function etagOf(response: Response): string | undefined {
  return response.headers.get('ETag') ?? undefined;
}

export function ifMatch(etag: string | undefined): Record<string, string> {
  return etag === undefined ? {} : { 'If-Match': etag };
}
