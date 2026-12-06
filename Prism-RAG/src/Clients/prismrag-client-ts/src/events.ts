import { createParser, type EventSourceMessage } from 'eventsource-parser';

import { apiErrorOf } from './client.js';

/** One server-sent event: its id, its name and its data as JSON. */
export interface ServerEvent<T = unknown> {
  readonly id: string | undefined;
  readonly event: string;
  readonly data: T;
}

/** How to follow a stream. */
export interface StreamEventsOptions {
  /** Stops the stream. */
  readonly signal?: AbortSignal;
  /** The id of the last event seen, to resume after it. */
  readonly lastEventId?: string;
  /** How many times to reconnect when the stream drops; 3 by default. A stream the server ends is not resumed. */
  readonly retries?: number;
  /** The fetch to use; the global one by default. */
  readonly fetch?: typeof globalThis.fetch;
  /** Where a malformed event is reported; it is skipped either way. */
  readonly onWarning?: (message: string) => void;
}

/**
 * Follows a server-sent event stream (FR-API-005): yields each event with its JSON data, skips heartbeats and
 * malformed events, and when the stream drops reconnects with `Last-Event-ID` so that only later events arrive.
 */
export async function* streamEvents<T = unknown>(
  request: Request,
  options: StreamEventsOptions = {},
): AsyncGenerator<ServerEvent<T>> {
  const fetchImplementation = options.fetch ?? ((input: Request) => globalThis.fetch(input));
  let lastEventId = options.lastEventId;
  let retries = options.retries ?? 3;

  for (;;) {
    const headers = new Headers(request.headers);
    headers.set('Accept', 'text/event-stream');
    if (lastEventId) {
      headers.set('Last-Event-ID', lastEventId);
    }

    // Each attempt sends a copy, so that the body of a POST is still there to send again when the stream is resumed.
    const response = await fetchImplementation(
      new Request(request.clone(), { headers, signal: options.signal ?? null }),
    );
    // A stream refused before it began, such as a test prompt to a model that is down, says why in a problem document.
    if (!response.ok) {
      throw await apiErrorOf(response);
    }

    if (!response.body) {
      throw new Error(`The event stream answered ${String(response.status)} without a body.`);
    }

    const queue: EventSourceMessage[] = [];
    const parser = createParser({ onEvent: (message) => queue.push(message) });
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let dropped = false;
    try {
      for (;;) {
        let chunk: ReadableStreamReadResult<string>;
        try {
          chunk = await reader.read();
        } catch (error) {
          if (options.signal?.aborted || retries <= 0) {
            throw error;
          }

          dropped = true;
          break;
        }

        const { done, value } = chunk;
        if (done) {
          break;
        }

        parser.feed(value);
        while (queue.length > 0) {
          const message = queue.shift();
          if (message === undefined) {
            break;
          }

          let data: T;
          try {
            data = JSON.parse(message.data) as T;
          } catch {
            options.onWarning?.(`An event with data that is not JSON was skipped: ${message.data.slice(0, 80)}`);
            continue;
          }

          lastEventId = message.id ?? lastEventId;
          yield { id: message.id, event: message.event ?? 'message', data };
        }
      }
    } finally {
      reader.releaseLock();
    }

    // A stream that ended is over; one that dropped is resumed after the last event seen.
    if (!dropped) {
      return;
    }

    retries -= 1;
  }
}
