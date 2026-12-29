// A run's stream held as RunState (L10, section 14), for the chat, the canvas's test and anything else that streams a run: events are
// buffered and applied once per animation frame, a dropped connection resumes from the run's events with the last id, and unmounting or
// starting again closes the stream. A refusal is kept as it came (a limit's wait included) for the error state to say.
import { useCallback, useEffect, useRef, useState } from 'react';
import { openStream, type ServerEvent } from '@/api/sse';
import { isApiError } from '@/api/problems';
import { applyRunEvent, idleRun, type RunEvent, type RunState } from '@/lib/runState';

const nextFrame = (run: () => void): (() => void) => {
  if (typeof requestAnimationFrame === 'function') {
    const id = requestAnimationFrame(run);
    return () => cancelAnimationFrame(id);
  }
  const id = setTimeout(run, 16);
  return () => clearTimeout(id);
};

export interface RunStream {
  state: RunState;
  /** The refusal or failure that ended the stream, as it came: an ApiError with its problem, for ErrorState. */
  failure: unknown;
  /** Starts a run from the request that streams it; a run already going is closed first. */
  start(request: () => Request): void;
  stop(): void;
  reset(): void;
}

/** How to resume a run's events after a drop: the request for the run's events from the last id, or none. */
export type Resume = (runId: string, lastEventId: string | undefined) => Request;

export function useRunStream(resume?: Resume): RunStream {
  const [state, setState] = useState<RunState>(idleRun);
  const [failure, setFailure] = useState<unknown>(null);
  const stream = useRef<{ close(): void } | null>(null);
  const buffer = useRef<ServerEvent<RunEvent>[]>([]);
  const cancelFrame = useRef<(() => void) | null>(null);
  const runId = useRef<string | undefined>(undefined);

  const flush = useCallback(() => {
    cancelFrame.current = null;
    const events = buffer.current;
    buffer.current = [];
    if (events.length > 0) setState((s) => events.reduce(applyRunEvent, s));
  }, []);
  const push = useCallback((e: ServerEvent<RunEvent>) => {
    buffer.current.push(e);
    cancelFrame.current ??= nextFrame(flush);
  }, [flush]);

  const close = useCallback(() => {
    stream.current?.close();
    stream.current = null;
    cancelFrame.current?.();
    cancelFrame.current = null;
  }, []);

  const start = useCallback((request: () => Request) => {
    close();
    buffer.current = [];
    runId.current = undefined;
    setFailure(null);
    setState({ ...idleRun, status: 'running' });
    stream.current = openStream<RunEvent>(request, {
      onEvent: (e) => {
        if (e.event === 'run.started' && typeof e.data.runId === 'string') runId.current = e.data.runId;
        push(e);
      },
      onClose: (reason, error) => {
        flush();
        if (reason === 'done') return;
        if (reason === 'reconnect') {
          // The connection ended before the run did and cannot be resumed: the run's outcome is unknown here.
          setState((s) => (s.status === 'running' ? applyRunEvent(s, { event: 'run.failed', data: { code: 'studio.run.disconnected', message: '', retryable: true } }) : s));
          return;
        }
        setFailure(error ?? null);
        const problem = isApiError(error) ? error.problem : undefined;
        setState((s) => applyRunEvent(s, {
          event: 'run.failed',
          data: { code: problem?.code ?? 'studio.run.disconnected', message: problem?.title ?? '', retryable: problem?.retryable ?? true },
        }));
      },
    }, {
      reconnect: (lastEventId) => (resume && runId.current ? resume(runId.current, lastEventId) : undefined),
    });
  }, [close, flush, push, resume]);

  const stop = useCallback(() => {
    close();
    setState((s) => (s.status === 'running' || s.status === 'waiting' ? applyRunEvent(s, { event: 'run.cancelled', data: { runId: s.runId ?? '' } }) : s));
  }, [close]);

  const reset = useCallback(() => {
    close();
    setFailure(null);
    setState(idleRun);
  }, [close]);

  useEffect(() => close, [close]);
  return { state, failure, start, stop, reset };
}
