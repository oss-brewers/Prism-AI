// Problems on the wire (L09, section 6; L10, section 3.1). Every failure the client sees is an ApiError carrying the stable code of the
// error catalogue, so that a screen chooses its words and its action by code, never by status or by text.

export interface FieldProblem {
  field: string;
  code: string;
  message: string;
}

export interface ApiErrorShape {
  status: number;
  code: string;
  title: string;
  detail?: string;
  retryable: boolean;
  traceId?: string;
  errors?: FieldProblem[];
  details?: Record<string, string>;
  retryAfterSeconds?: number;
  /** Anything else the problem carried (a draft's `current`, a gate's result, findings), for the screen that knows its shape. */
  extensions?: Record<string, unknown>;
}

export class ApiError extends Error {
  constructor(readonly problem: ApiErrorShape) {
    super(problem.detail ?? problem.title);
    this.name = 'ApiError';
  }

  get code(): string {
    return this.problem.code;
  }

  get status(): number {
    return this.problem.status;
  }
}

/** The code a failure that is not a problem document gets: a defect, or something between the client and Studio. */
export const internalCode = 'studio.internal';

/** The code a request that never reached Studio gets. */
export const unreachableCode = 'studio.unreachable';

const known = new Set(['type', 'title', 'status', 'detail', 'instance', 'code', 'retryable', 'traceId', 'errors', 'details']);

/** Seconds from a Retry-After header, in either of its forms (RFC 9110, section 10.2.3). */
export function parseRetryAfter(value: string | null, now: Date = new Date()): number | undefined {
  if (value === null || value.trim() === '') return undefined;
  const trimmed = value.trim();
  if (/^\d+$/.test(trimmed)) return Number(trimmed);
  const at = Date.parse(trimmed);
  if (Number.isNaN(at)) return undefined;
  return Math.max(0, Math.ceil((at - now.getTime()) / 1000));
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function fieldProblems(value: unknown): FieldProblem[] | undefined {
  if (Array.isArray(value)) {
    const items = value.filter(isRecord).map((e) => ({
      field: String(e.field ?? e.name ?? ''),
      code: String(e.code ?? 'invalid'),
      message: String(e.message ?? e.detail ?? ''),
    }));
    return items.length > 0 ? items : undefined;
  }
  // ASP.NET's validation problem: { "field": ["message", …] }.
  if (isRecord(value)) {
    const items = Object.entries(value).flatMap(([field, messages]) =>
      (Array.isArray(messages) ? messages : [messages]).map((m) => ({ field, code: 'invalid', message: String(m) })));
    return items.length > 0 ? items : undefined;
  }
  return undefined;
}

function stringRecord(value: unknown): Record<string, string> | undefined {
  if (!isRecord(value)) return undefined;
  return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, typeof v === 'string' ? v : JSON.stringify(v)]));
}

/** Turns a failed response into an ApiError. Reads the body once; never throws. */
export async function toApiError(response: Response, now: Date = new Date()): Promise<ApiError> {
  const retryAfterSeconds = parseRetryAfter(response.headers.get('Retry-After'), now);
  const traceId = response.headers.get('X-Trace-Id') ?? undefined;
  const type = response.headers.get('Content-Type') ?? '';
  let body: unknown;
  if (type.includes('json')) {
    try {
      body = await response.json();
    } catch {
      body = undefined;
    }
  }
  if (type.includes('application/problem+json') && isRecord(body) && typeof body.code === 'string') {
    const extensions = Object.fromEntries(Object.entries(body).filter(([k]) => !known.has(k)));
    const errors = fieldProblems(body.errors);
    const details = stringRecord(body.details);
    const shape: ApiErrorShape = {
      status: typeof body.status === 'number' ? body.status : response.status,
      code: body.code,
      title: typeof body.title === 'string' ? body.title : response.statusText,
      retryable: typeof body.retryable === 'boolean' ? body.retryable : response.status === 429 || response.status === 503,
    };
    if (typeof body.detail === 'string') shape.detail = body.detail;
    const trace = typeof body.traceId === 'string' ? body.traceId : traceId;
    if (trace !== undefined) shape.traceId = trace;
    if (errors !== undefined) shape.errors = errors;
    if (details !== undefined) shape.details = details;
    if (retryAfterSeconds !== undefined) shape.retryAfterSeconds = retryAfterSeconds;
    if (Object.keys(extensions).length > 0) shape.extensions = extensions;
    return new ApiError(shape);
  }
  const shape: ApiErrorShape = {
    status: response.status,
    code: internalCode,
    title: response.statusText || `HTTP ${response.status}`,
    retryable: response.status >= 500,
  };
  if (traceId !== undefined) shape.traceId = traceId;
  if (retryAfterSeconds !== undefined) shape.retryAfterSeconds = retryAfterSeconds;
  return new ApiError(shape);
}

/** A request that failed before an answer: offline, refused, or cut off. Aborts are not wrapped. */
export function unreachable(cause: unknown): ApiError {
  const error = new ApiError({ status: 0, code: unreachableCode, title: 'Studio could not be reached', retryable: true });
  (error as { cause?: unknown }).cause = cause;
  return error;
}

/** An abort, whichever realm's DOMException carries it. */
export function isAbort(error: unknown): boolean {
  return typeof error === 'object' && error !== null && (error as { name?: unknown }).name === 'AbortError';
}

export function isApiError(value: unknown, code?: string): value is ApiError {
  return value instanceof ApiError && (code === undefined || value.code === code);
}
