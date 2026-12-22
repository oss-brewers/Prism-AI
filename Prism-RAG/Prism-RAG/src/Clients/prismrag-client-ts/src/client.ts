import createClient, { type Client, type Middleware } from 'openapi-fetch';

import type { paths } from './schema.js';

/** How a client reaches the API. */
export interface PrismRagClientOptions {
  /** The API's origin, such as `https://rag.example.com`; the page's own origin when empty. */
  readonly baseUrl?: string;
  /** An API key, sent as `Authorization: Bearer`; without one the session cookie is sent. */
  readonly apiKey?: string;
  /** The workspace to act in, sent as `X-Workspace-Id`; the caller's personal workspace when absent. */
  readonly workspace?: () => string | undefined;
  /**
   * The anti-forgery token of the session, sent on every state-changing request. It is asked for only when one is
   * sent, and may be fetched then: a page that was reloaded holds the session cookie but no token yet.
   */
  readonly antiforgeryToken?: () => string | undefined | Promise<string | undefined>;
  /**
   * The language the caller reads, such as `de`, sent as `Accept-Language` so that the titles of problem documents
   * and the emails a request sends are in it; the platform's default when absent.
   */
  readonly language?: () => string | undefined;
  /** The fetch to use; the global one by default. */
  readonly fetch?: typeof globalThis.fetch;
}

/** A problem document the API answered with, or a request that never reached it. */
export class ApiError extends Error {
  /** The HTTP status; 0 when the request failed before an answer. */
  readonly status: number;
  /** The stable code of the error, such as `workspace.not_found`; `network.failed` without an answer. */
  readonly code: string;
  /** The messages by field, for a validation error. */
  readonly errors: Readonly<Record<string, readonly string[]>>;
  /** The trace id an operator searches for. */
  readonly traceId: string | undefined;

  constructor(status: number, code: string, message: string, errors: Record<string, string[]> = {}, traceId?: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.errors = errors;
    this.traceId = traceId;
  }

  /** The first message of a field, for a form. */
  fieldError(field: string): string | undefined {
    return this.errors[field]?.[0];
  }
}

interface ProblemDocument {
  readonly title?: string;
  readonly detail?: string;
  readonly code?: string;
  readonly traceId?: string;
  readonly errors?: Record<string, string[]>;
}

const stateChanging = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

/** The typed client of the Prism-RAG API. */
export type PrismRagClient = Client<paths>;

/**
 * Creates the client. Every request carries the credential and the workspace; a state-changing request with the
 * session cookie also carries the anti-forgery token; every answer that is not a success throws an `ApiError`.
 */
export function createPrismRagClient(options: PrismRagClientOptions = {}): PrismRagClient {
  // Resolved at each call, so that a fetch replaced after the client was made (a test's mock server) is the one used.
  const fetchImplementation = options.fetch ?? ((input: Request) => globalThis.fetch(input));
  const client = createClient<paths>({
    baseUrl: options.baseUrl ?? '',
    credentials: options.apiKey ? 'omit' : 'include',
    fetch: async (request: Request) => {
      try {
        return await fetchImplementation(request);
      } catch (error) {
        throw new ApiError(
          0,
          'network.failed',
          error instanceof Error ? error.message : 'The request did not reach the server.',
        );
      }
    },
  });

  const headers: Middleware = {
    async onRequest({ request }) {
      if (options.apiKey) {
        request.headers.set('Authorization', `Bearer ${options.apiKey}`);
      }

      const workspace = options.workspace?.();
      if (workspace) {
        request.headers.set('X-Workspace-Id', workspace);
      }

      const language = options.language?.();
      if (language) {
        request.headers.set('Accept-Language', language);
      }

      if (!options.apiKey && stateChanging.has(request.method.toUpperCase())) {
        const token = await options.antiforgeryToken?.();
        if (token) {
          request.headers.set('X-CSRF-TOKEN', token);
        }
      }

      return request;
    },
    async onResponse({ response }) {
      if (response.ok) {
        return response;
      }

      throw await apiErrorOf(response);
    },
  };

  client.use(headers);
  return client;
}

/** The error of an answer that is not a success, from its problem document when it has one. */
export async function apiErrorOf(response: Response): Promise<ApiError> {
  const problem = await readProblem(response);
  return new ApiError(
    response.status,
    problem.code ?? `http.${String(response.status)}`,
    problem.detail ?? problem.title ?? response.statusText,
    problem.errors ?? {},
    problem.traceId,
  );
}

async function readProblem(response: Response): Promise<ProblemDocument> {
  try {
    const text = await response.clone().text();
    return text.length > 0 ? (JSON.parse(text) as ProblemDocument) : {};
  } catch {
    return {};
  }
}
