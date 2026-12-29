// Server-sent events over fetch (L10, section 14), since the browser's EventSource can send neither a body nor headers. Parses by line over a
// streamed UTF-8 decoder, keeps the last event id, and resumes a dropped stream with Last-Event-ID after 0.5, 1, 2, 4 and then 8 seconds
// with jitter. A POST that streams is never sent twice: a reconnection goes where `reconnect` says, usually the run's events.
import { sendRequest } from './client';
import { isApiError } from './problems';

export interface ServerEvent<T = unknown> {
  id?: string;
  event: string;
  data: T;
}

export type CloseReason = 'done' | 'reconnect' | 'error';

export interface StreamHandlers<T> {
  onEvent(e: ServerEvent<T>): void;
  onOpen?(): void;
  onClose?(reason: CloseReason, error?: unknown): void;
}

export interface StreamOptions<T> {
  signal?: AbortSignal;
  /** Attempts after a drop before giving up; 8 by default. */
  maxRetries?: number;
  /**
   * The request that resumes the stream after a drop, given the last event id. By default a GET is repeated and a POST is not resumed.
   * Return undefined to stop.
   */
  reconnect?: (lastEventId: string | undefined) => Request | undefined;
  /** Whether an event ends the stream. By default a run's end (L09, section 4). */
  endsOn?: (e: ServerEvent<T>) => boolean;
  /** For tests: the wait before a retry, and the random source of the jitter. */
  sleep?: (ms: number, signal?: AbortSignal) => Promise<void>;
  random?: () => number;
}

export const retryDelays = [500, 1000, 2000, 4000, 8000] as const;

/** The wait before attempt `attempt` (0-based), with jitter of ±20 % (L10, section 14). */
export function retryDelay(attempt: number, random: () => number = Math.random): number {
  const base = retryDelays[Math.min(attempt, retryDelays.length - 1)]!;
  return Math.round(base * (0.8 + 0.4 * random()));
}

const runEnds = new Set(['run.completed', 'run.failed', 'run.cancelled']);

export function endsRun(e: ServerEvent): boolean {
  return runEnds.has(e.event);
}

/**
 * An incremental parser of the event-stream format (WHATWG HTML, section 9.2.6). Feed it decoded text in any pieces; it calls `emit` for
 * each complete event. A chunk may end in the middle of a line, or between the CR and the LF of one line ending.
 */
export class EventStreamParser {
  private buffer = '';
  private data: string[] = [];
  private event = '';
  private id: string | undefined;
  lastEventId: string | undefined;

  constructor(private readonly emit: (e: ServerEvent<unknown>) => void) {}

  push(text: string): void {
    this.buffer += text;
    for (;;) {
      const match = /\r\n|\r|\n/.exec(this.buffer);
      if (match === null) return;
      // A CR at the very end may be the first half of a CRLF; wait for the next piece.
      if (match[0] === '\r' && match.index === this.buffer.length - 1) return;
      const line = this.buffer.slice(0, match.index);
      this.buffer = this.buffer.slice(match.index + match[0].length);
      this.line(line);
    }
  }

  /** At the end of the stream: a final line without its ending is processed; an event without its blank line is dropped (per the format). */
  end(): void {
    if (this.buffer.length > 0) {
      const rest = this.buffer.replace(/\r$/, '');
      this.buffer = '';
      this.line(rest);
    }
    this.data = [];
    this.event = '';
    this.id = undefined;
  }

  private line(line: string): void {
    if (line === '') {
      this.dispatch();
      return;
    }
    if (line.startsWith(':')) return;
    const colon = line.indexOf(':');
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? '' : line.slice(colon + 1);
    if (value.startsWith(' ')) value = value.slice(1);
    switch (field) {
      case 'data':
        this.data.push(value);
        break;
      case 'event':
        this.event = value;
        break;
      case 'id':
        if (!value.includes('\0')) this.id = value;
        break;
      default:
        break;
    }
  }

  private dispatch(): void {
    if (this.id !== undefined && this.id !== '') this.lastEventId = this.id;
    if (this.data.length === 0) {
      this.event = '';
      this.id = undefined;
      return;
    }
    const raw = this.data.join('\n');
    let data: unknown = raw;
    try {
      data = JSON.parse(raw);
    } catch {
      // Not JSON: the text as it came.
    }
    const e: ServerEvent<unknown> = { event: this.event || 'message', data };
    if (this.id !== undefined && this.id !== '') e.id = this.id;
    this.data = [];
    this.event = '';
    this.id = undefined;
    this.emit(e);
  }
}

function defaultSleep(ms: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(resolve, ms);
    signal?.addEventListener('abort', () => {
      clearTimeout(timer);
      reject(signal.reason);
    }, { once: true });
  });
}

function withLastEventId(request: Request, lastEventId: string | undefined): Request {
  const next = new Request(request);
  if (lastEventId !== undefined) next.headers.set('Last-Event-ID', lastEventId);
  return next;
}

export function openStream<T>(
  request: () => Request,
  handlers: StreamHandlers<T>,
  options: StreamOptions<T> = {},
): { close(): void; readonly lastEventId: string | undefined } {
  const controller = new AbortController();
  const outer = options.signal;
  if (outer) {
    if (outer.aborted) controller.abort(outer.reason);
    else outer.addEventListener('abort', () => controller.abort(outer.reason), { once: true });
  }
  const maxRetries = options.maxRetries ?? 8;
  const endsOn = options.endsOn ?? (endsRun as (e: ServerEvent<T>) => boolean);
  const sleep = options.sleep ?? defaultSleep;
  const random = options.random ?? Math.random;
  let lastEventId: string | undefined;
  let closed = false;
  let seen = 0;

  const first = request();
  const resume = options.reconnect
    ?? ((id: string | undefined) => (first.method.toUpperCase() === 'GET' ? withLastEventId(request(), id) : undefined));

  const finish = (reason: CloseReason, error?: unknown) => {
    if (closed) return;
    closed = true;
    handlers.onClose?.(reason, error);
  };

  /** Reads one connection. Resolves 'ended' at an event that ends the stream, 'dropped' when the connection closed or broke first. */
  async function read(req: Request): Promise<'ended' | 'dropped' | 'reconnect'> {
    const response = await sendRequest(new Request(req, { signal: controller.signal }));
    if (response.body === null) return 'dropped';
    handlers.onOpen?.();
    let outcome: 'ended' | 'reconnect' | undefined;
    const parser = new EventStreamParser((e) => {
      if (outcome !== undefined) return;
      if (e.event === 'reconnect') {
        outcome = 'reconnect';
        return;
      }
      seen += 1;
      if (e.id !== undefined) lastEventId = e.id;
      handlers.onEvent(e as ServerEvent<T>);
      if (endsOn(e as ServerEvent<T>)) outcome = 'ended';
    });
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    // A body that does not end with the request's signal still ends with close().
    controller.signal.addEventListener('abort', () => void reader.cancel().catch(() => undefined), { once: true });
    try {
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        parser.push(value);
        if (outcome !== undefined) break;
      }
      if (outcome === undefined) parser.end();
    } catch (error) {
      if (controller.signal.aborted) throw error;
      return 'dropped';
    } finally {
      reader.cancel().catch(() => undefined);
    }
    return outcome ?? 'dropped';
  }

  void (async () => {
    let next: Request | undefined = first;
    let attempt = 0;
    let failure: unknown;
    while (next !== undefined && !closed) {
      const before = seen;
      failure = undefined;
      try {
        const outcome = await read(next);
        if (outcome === 'ended') {
          finish('done');
          return;
        }
        // A connection that delivered something starts the delays again; one that delivered nothing counts as a failed attempt.
        if (seen > before || outcome === 'reconnect') attempt = 0;
      } catch (error) {
        if (controller.signal.aborted) {
          finish('done');
          return;
        }
        // A refusal (a problem) is final: retrying would be refused again, except where Studio says to retry.
        if (isApiError(error) && !error.problem.retryable) {
          finish('error', error);
          return;
        }
        failure = error;
      }
      if (attempt >= maxRetries) {
        finish('error', failure);
        return;
      }
      next = resume(lastEventId);
      if (next === undefined) {
        // Nothing to resume from (a POST before its run began): a failure ends the stream as the failure it was.
        if (failure !== undefined) finish('error', failure);
        else finish('reconnect');
        return;
      }
      try {
        await sleep(retryDelay(attempt, random), controller.signal);
      } catch {
        finish('done');
        return;
      }
      attempt += 1;
    }
  })();

  return {
    close() {
      controller.abort();
      finish('done');
    },
    get lastEventId() {
      return lastEventId;
    },
  };
}
