import { url, type AgentsApi } from './agents';
import { AgentsError } from './client';
import { terminalStatuses, type RunEvent } from './types';

// The run's event stream (design 11, section 9): server-sent events whose id is the event's sequence and whose name is its type; a transient
// event (a text delta) has no id; a comment line keeps the connection open. The browser's EventSource cannot send an Authorization header, so
// the stream is read with fetch. When the connection drops before the run ends, the reader connects again with Last-Event-ID, the last
// sequence it saw, and the server resumes after it: nothing is missed and nothing is shown twice.

/** A frame of the stream. */
export interface StreamedEvent {
  /** The sequence, as the frame's id; null for a transient event. */
  id: string | null;
  /** The event's type, the frame's name. */
  type: string;
  data: RunEvent;
}

export type StreamPhase = 'connecting' | 'open' | 'reconnecting' | 'ended' | 'failed' | 'stopped';

export interface StreamState {
  phase: StreamPhase;
  /** The last sequence received, sent as Last-Event-ID on the next connection. */
  lastEventId: string | null;
  /** How many times the reader has connected. */
  connections: number;
  error?: AgentsError;
}

/** How long the reader waits before each attempt to connect again; the last is repeated. Tests set it to zero. */
export const eventStreamTiming = { retryDelaysMs: [1000, 2000, 5000, 10000] as number[], maxRetries: 20 };

/** The types of the last event of a run. */
export const endEvents = new Set(['run.completed', 'run.failed', 'run.cancelled']);

/** Parses the frames of a stream's text; returns the frames and the unfinished rest. */
export function parseFrames(text: string): { frames: { id: string | null; event: string; data: string }[]; rest: string } {
  const normalised = text.replace(/\r\n?/g, '\n');
  const parts = normalised.split('\n\n');
  const rest = parts.pop() ?? '';
  const frames: { id: string | null; event: string; data: string }[] = [];
  for (const part of parts) {
    let id: string | null = null;
    let event = 'message';
    const data: string[] = [];
    for (const line of part.split('\n')) {
      if (line === '' || line.startsWith(':')) continue; // a comment: the keep-alive
      const colon = line.indexOf(':');
      const field = colon < 0 ? line : line.slice(0, colon);
      const value = colon < 0 ? '' : line.slice(colon + 1).replace(/^ /, '');
      if (field === 'id') id = value;
      else if (field === 'event') event = value;
      else if (field === 'data') data.push(value);
    }
    if (data.length > 0) frames.push({ id, event, data: data.join('\n') });
  }
  return { frames, rest };
}

export interface FollowOptions {
  /** Resume after this sequence; from the start when null. */
  lastEventId?: string | null;
  onEvent: (event: StreamedEvent) => void;
  onState: (state: StreamState) => void;
}

/** Follows the run's events until the run ends, the server refuses, or `stop` is called. */
export function followRunEvents(api: AgentsApi, runId: string, options: FollowOptions): { stop: () => void } {
  const controller = new AbortController();
  let lastEventId = options.lastEventId ?? null;
  let connections = 0;
  let stopped = false;

  const report = (phase: StreamPhase, error?: AgentsError) => options.onState({ phase, lastEventId, connections, ...(error ? { error } : {}) });

  const wait = (ms: number) =>
    new Promise<void>((resolve) => {
      if (ms <= 0) return void queueMicrotask(resolve);
      const timer = setTimeout(resolve, ms);
      controller.signal.addEventListener('abort', () => {
        clearTimeout(timer);
        resolve();
      });
    });

  // One connection: true when the run ended (or the server said it failed), false when the stream closed early.
  const connect = async (): Promise<boolean> => {
    const headers: Record<string, string> = { Accept: 'text/event-stream' };
    if (lastEventId) headers['Last-Event-ID'] = lastEventId;
    connections += 1;
    const response = await api.client(url(api.apiBase, 'events', { runId }), { headers, signal: controller.signal });
    report('open');
    const reader = response.body?.getReader();
    if (!reader) return false;
    const decoder = new TextDecoder();
    let buffer = '';
    for (;;) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      const { frames, rest } = parseFrames(buffer);
      buffer = rest;
      for (const frame of frames) {
        if (frame.event === 'error') {
          // A failure after the stream began is its last frame.
          let problem: { code?: string; retryable?: boolean; detail?: string } = {};
          try {
            problem = JSON.parse(frame.data) as typeof problem;
          } catch {
            // not JSON
          }
          throw new AgentsError(200, problem.detail ?? 'The event stream failed.', problem.code ?? null, problem.retryable === true);
        }
        let data: RunEvent;
        try {
          data = JSON.parse(frame.data) as RunEvent;
        } catch {
          continue;
        }
        if (frame.id) lastEventId = frame.id;
        options.onEvent({ id: frame.id, type: frame.event, data });
        if (endEvents.has(frame.event)) {
          void reader.cancel().catch(() => undefined);
          return true;
        }
      }
    }
    return false;
  };

  void (async () => {
    let retries = 0;
    report('connecting');
    while (!stopped) {
      try {
        if (await connect()) {
          report('ended');
          return;
        }
        // The stream closed before an end event: either the connection dropped, or the run had already ended after the last event seen.
        const record = await api.getRun(runId, controller.signal);
        if (terminalStatuses.includes(record.status)) {
          report('ended');
          return;
        }
      } catch (error) {
        if (stopped || (error instanceof DOMException && error.name === 'AbortError')) return;
        const failure = error instanceof AgentsError ? error : new AgentsError(0, 'The event stream was interrupted.');
        // A refusal is final; a dropped connection, a stream limit or a retryable failure is tried again.
        const retry = failure.status === 0 || failure.status === 429 || failure.status === 503 || (failure.status === 200 && failure.retryable);
        if (!retry) {
          report('failed', failure);
          return;
        }
      }
      if (stopped) return;
      retries += 1;
      if (retries > eventStreamTiming.maxRetries) {
        report('failed', new AgentsError(0, 'The event stream kept closing; it is no longer followed.'));
        return;
      }
      report('reconnecting');
      const delays = eventStreamTiming.retryDelaysMs;
      await wait(delays[Math.min(retries - 1, delays.length - 1)] ?? 0);
    }
  })();

  return {
    stop: () => {
      if (stopped) return;
      stopped = true;
      controller.abort();
      report('stopped');
    },
  };
}
