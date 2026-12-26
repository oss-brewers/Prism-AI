// A test run's stream held as RunState (L10, section 14): events are buffered and applied once per animation frame, a dropped connection
// resumes from the run's events with the last id, and closing the pane or starting again closes the stream.
import { useCallback, useEffect, useRef, useState } from 'react';
import { openStream, type ServerEvent } from '@/api/sse';
import { isApiError } from '@/api/problems';
import { applyRunEvent, idleRun, type RunEvent, type RunState } from '@/lib/runState';
import type { DesignService } from './services';

const nextFrame = (run: () => void): (() => void) => {
  if (typeof requestAnimationFrame === 'function') {
    const id = requestAnimationFrame(run);
    return () => cancelAnimationFrame(id);
  }
  const id = setTimeout(run, 16);
  return () => clearTimeout(id);
};

export interface TestRun {
  state: RunState;
  /** Starts a run from the request that streams it; a run already going is closed first. */
  start(request: () => Request): void;
  stop(): void;
  reset(): void;
}

export function useTestRun(service: DesignService | undefined): TestRun {
  const [state, setState] = useState<RunState>(idleRun);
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
    setState({ ...idleRun, status: 'running' });
    stream.current = openStream<RunEvent>(request, {
      onEvent: (e) => {
        if (e.event === 'run.started' && typeof e.data.runId === 'string') runId.current = e.data.runId;
        push(e);
      },
      onClose: (reason, error) => {
        flush();
        if (reason !== 'error') return;
        const problem = isApiError(error) ? error.problem : undefined;
        setState((s) => applyRunEvent(s, {
          event: 'run.failed',
          data: { code: problem?.code ?? 'studio.run.disconnected', message: problem?.title ?? '', retryable: problem?.retryable ?? true },
        }));
      },
    }, {
      reconnect: (lastEventId) => (service && runId.current ? service.resume(runId.current, lastEventId) : undefined),
    });
  }, [close, flush, push, service]);

  const stop = useCallback(() => {
    close();
    setState((s) => (s.status === 'running' || s.status === 'waiting' ? applyRunEvent(s, { event: 'run.cancelled', data: { runId: s.runId ?? '' } }) : s));
  }, [close]);

  const reset = useCallback(() => {
    close();
    setState(idleRun);
  }, [close]);

  useEffect(() => close, [close]);
  return { state, start, stop, reset };
}
