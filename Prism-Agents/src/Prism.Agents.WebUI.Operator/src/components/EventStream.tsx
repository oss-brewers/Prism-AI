import { useEffect, useRef, useState } from 'react';
import { followRunEvents, type StreamedEvent, type StreamState } from '../api/events';
import { useApi } from '../auth';
import { formatDateTime, words } from '../format';
import { approvalHref, Link } from '../router';
import { ErrorMessage } from './common';

const phaseText: Record<StreamState['phase'], string> = {
  connecting: 'Connecting…',
  open: 'Live',
  reconnecting: 'The connection dropped; connecting again from the last event…',
  ended: 'The run has ended; the stream is closed.',
  failed: 'The stream stopped.',
  stopped: 'Not following.',
};

/** What an event says, in a line. Events carry identifiers and hashes, never arguments or results. */
function summary(event: StreamedEvent, run: string) {
  const d = event.data;
  const text = (key: string) => (typeof d[key] === 'string' ? (d[key] as string) : undefined);
  switch (event.type) {
    case 'tool.started':
      return `${text('tool')} started (attempt ${String(d['attempt'] ?? 1)})`;
    case 'tool.completed':
      return `${text('tool')}: ${words(text('outcome'))}${text('errorCode') ? ` (${text('errorCode')})` : ''}`;
    case 'approval.requested': {
      const request = text('requestId');
      return (
        <>
          {text('tool') ?? 'A call'} waits for approval{' '}
          {request && <Link to={approvalHref(run, request)}>Review it</Link>}
        </>
      );
    }
    case 'approval.decided':
      return `${words(text('decision'))} by ${text('decidedBy')}`;
    case 'approval.escalated':
      return `Escalated to ${Array.isArray(d['escalatedTo']) ? (d['escalatedTo'] as string[]).join(', ') : '—'}`;
    case 'input.requested':
      return `Asks: “${text('question') ?? ''}”`;
    case 'input.received':
      return `Answered by ${text('answeredBy')}`;
    case 'run.suspended':
      return `Suspended${text('reason') ? `: ${text('reason')}` : ''}`;
    case 'run.resumed':
      return `Resumed${text('reason') ? `: ${text('reason')}` : ''}`;
    case 'run.completed':
    case 'run.failed':
    case 'run.cancelled':
      return `Ended: ${words(text('reason'))}`;
    case 'model.completed':
      return `${text('model') ?? 'The model'} answered${text('finishReason') ? ` (${text('finishReason')})` : ''}`;
    case 'delegation.started':
      return `Delegated to ${text('childAgent') ?? 'a child agent'}`;
    case 'handoff':
      return `Handed off to ${text('toAgent') ?? 'another agent'}`;
    case 'events.dropped':
      return `Events ${String(d['firstDropped'])} to ${String(d['lastDropped'])} are no longer held by the run host`;
    default:
      return '';
  }
}

/**
 * The run's events as they happen, from the server's event stream. A dropped connection is resumed from the last sequence (Last-Event-ID), so
 * no event is missed or shown twice. Text deltas are gathered into the answer as it is written, not listed.
 */
export function EventStream({ run, follow, onEnded }: { run: string; follow: boolean; onEnded?: () => void }) {
  const api = useApi();
  const [events, setEvents] = useState<StreamedEvent[]>([]);
  const [live, setLive] = useState('');
  const [state, setState] = useState<StreamState>({ phase: 'stopped', lastEventId: null, connections: 0 });
  const [generation, setGeneration] = useState(follow ? 1 : 0);
  const lastId = useRef<string | null>(null);
  const onEndedRef = useRef(onEnded);
  onEndedRef.current = onEnded;

  useEffect(() => {
    if (generation === 0) return;
    const stream = followRunEvents(api, run, {
      lastEventId: lastId.current,
      onEvent: (event) => {
        if (event.id) lastId.current = event.id;
        if (event.type === 'content.delta' || event.type === 'reasoning.delta') {
          if (event.type === 'content.delta' && typeof event.data['text'] === 'string') setLive((t) => t + (event.data['text'] as string));
          return;
        }
        if (event.type === 'step.completed') setLive('');
        setEvents((list) => [...list, event]);
      },
      onState: (next) => {
        setState(next);
        if (next.phase === 'ended') onEndedRef.current?.();
      },
    });
    return () => stream.stop();
  }, [api, run, generation]);

  const following = state.phase === 'connecting' || state.phase === 'open' || state.phase === 'reconnecting';
  return (
    <div className="events">
      <div className="events-head">
        <p className="small" role="status" aria-live="polite">
          {phaseText[state.phase]} {events.length} event{events.length === 1 ? '' : 's'}
          {state.lastEventId && <> · last sequence {state.lastEventId}</>}
          {state.connections > 1 && <> · connected {state.connections} times</>}
        </p>
        <div className="button-row">
          {following ? (
            <button type="button" className="button" onClick={() => setGeneration(0)}>
              Stop following
            </button>
          ) : (
            <button type="button" className="button" onClick={() => setGeneration((g) => g + 1)}>
              {events.length === 0 ? 'Show the events' : 'Follow again'}
            </button>
          )}
        </div>
      </div>
      {state.error && <ErrorMessage error={state.error} title="The event stream stopped" />}
      {live && (
        <div className="live-answer">
          <p className="muted small">The answer as it is written:</p>
          <p>{live}</p>
        </div>
      )}
      {events.length > 0 && (
        <ol className="event-list" aria-label="The run's events">
          {events.map((event, i) => (
            <li key={event.id ?? `t${i}`} className={`event event-${event.type.split('.')[0]}`}>
              <span className="event-seq">{event.id ?? '·'}</span>
              <code className="event-type">{event.type}</code>
              <span className="event-time muted small">{formatDateTime(event.data.at)}</span>
              <span className="event-text">
                {summary(event, run)}
                {event.data.agent && event.data.run !== run && <span className="muted small"> · {String(event.data.agent)} (child run)</span>}
              </span>
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
