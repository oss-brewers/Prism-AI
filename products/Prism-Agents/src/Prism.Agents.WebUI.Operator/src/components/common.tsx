import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { AgentsError } from '../api/client';
import type { RunStatus, TenantStatus } from '../api/types';
import { formatDateTime, isPast, relativeTo, words } from '../format';

export interface AsyncState<T> {
  data: T | undefined;
  error: unknown;
  loading: boolean;
  reload: () => void;
}

/** Runs a load when its keys change, cancels the one before, and offers a reload. */
export function useAsync<T>(load: (signal: AbortSignal) => Promise<T>, keys: readonly unknown[]): AsyncState<T> {
  const [state, setState] = useState<{ data: T | undefined; error: unknown; loading: boolean }>({ data: undefined, error: null, loading: true });
  const [generation, setGeneration] = useState(0);
  const loadRef = useRef(load);
  loadRef.current = load;

  useEffect(() => {
    const controller = new AbortController();
    setState((s) => ({ data: s.data, error: null, loading: true }));
    loadRef.current(controller.signal).then(
      (data) => {
        if (!controller.signal.aborted) setState({ data, error: null, loading: false });
      },
      (error: unknown) => {
        if (!controller.signal.aborted) setState((s) => ({ data: s.data, error, loading: false }));
      },
    );
    return () => controller.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...keys, generation]);

  const reload = useCallback(() => setGeneration((g) => g + 1), []);
  return { ...state, reload };
}

/** What a refusal means to an operator, by its code, where the code says more than the message. */
function explain(error: AgentsError): { title: string; hint?: string } {
  switch (error.code) {
    case 'auth.forbidden':
      return { title: 'Not permitted', hint: 'Your credential does not grant this permission in this tenant. Ask whoever runs the host for it.' };
    case 'tenant.unresolved':
      return {
        title: 'No tenant',
        hint:
          error.status === 401
            ? 'The host did not authenticate you, so it could not tell your tenant.'
            : 'Your credential names no tenant the host knows, so nothing can be read or changed for you.',
      };
    case 'tenant.suspended':
      return { title: 'The tenant is suspended' };
    case 'tenant.deleting':
      return { title: 'The tenant is being deleted' };
    case 'settings.exceeds_deployment':
      return { title: "Beyond the deployment's limits", hint: "A tenant can narrow what the deployment allows, never widen it. Lower the value to the deployment's ceiling or below." };
    case 'settings.version_conflict':
      return { title: 'Someone changed this since you read it' };
    case 'host.not_supported':
      return { title: 'Not supported by this deployment' };
    case 'run.not_waiting':
      return { title: 'The run no longer waits for this', hint: 'Someone else may have decided or answered it, or it expired.' };
    case 'run.already_answered':
      return { title: 'Already decided or answered' };
    case 'run.already_ended':
      return { title: 'The run has ended' };
    case 'approval.decision_refused':
      return { title: 'Your decision was refused', hint: 'The approver rules of this request do not let you decide it. The refusal is audited.' };
    case 'tool.arguments_invalid':
      return { title: 'Not valid for the schema' };
    case 'request.stream_limit':
      return { title: 'Too many open event streams', hint: 'Close another stream of yours, then try again.' };
    default:
      return { title: error.status === 403 ? 'Not permitted' : error.status === 0 ? 'The host could not be reached' : 'Something went wrong' };
  }
}

/** A failure, with the server's code, message and trace identifier when it sent them. */
export function ErrorMessage({ error, title }: { error: unknown; title?: string }) {
  if (!error) return null;
  const agents = error instanceof AgentsError ? error : null;
  const message = agents ? agents.message : error instanceof Error ? error.message : String(error);
  const explained = agents ? explain(agents) : { title: 'Something went wrong' };
  return (
    <div className="notice notice-error" role="alert">
      <p className="notice-title">{title ?? explained.title}</p>
      {title && agents && agents.status !== 0 && explained.title !== 'Something went wrong' && <p className="notice-subtitle">{explained.title}</p>}
      <p>{message}</p>
      {explained.hint && <p>{explained.hint}</p>}
      {agents && (agents.code || agents.status > 0) && (
        <p className="notice-meta">
          {agents.code && (
            <>
              Code <code>{agents.code}</code>
            </>
          )}
          {agents.code && agents.status > 0 && agents.status !== 200 && ' · '}
          {agents.status > 0 && agents.status !== 200 && <>HTTP {agents.status}</>}
          {agents.retryable && ' · can be retried'}
          {agents.traceId && (
            <>
              {' · '}trace <code>{agents.traceId}</code>
            </>
          )}
        </p>
      )}
    </div>
  );
}

export function Loading({ label = 'Loading…' }: { label?: string }) {
  return (
    <p className="loading" role="status" aria-live="polite">
      <span className="spinner" aria-hidden="true" />
      {label}
    </p>
  );
}

export function Panel({ title, actions, children, description }: { title: string; actions?: ReactNode; children: ReactNode; description?: ReactNode }) {
  const id = useId();
  return (
    <section className="panel" aria-labelledby={id}>
      <header className="panel-header">
        <div>
          <h2 id={id}>{title}</h2>
          {description && <p className="panel-description">{description}</p>}
        </div>
        {actions && <div className="panel-actions">{actions}</div>}
      </header>
      {children}
    </section>
  );
}

export type Tone = 'ok' | 'warn' | 'bad' | 'neutral' | 'info';

export function Badge({ tone, children }: { tone: Tone; children: ReactNode }) {
  return <span className={`badge badge-${tone}`}>{children}</span>;
}

const runTones: Record<RunStatus, Tone> = {
  pending: 'neutral',
  running: 'info',
  waitingForApproval: 'warn',
  waitingForInput: 'warn',
  suspended: 'warn',
  completed: 'ok',
  failed: 'bad',
  cancelled: 'neutral',
};

export function RunStatusBadge({ status }: { status: RunStatus }) {
  return <Badge tone={runTones[status] ?? 'neutral'}>{words(status)}</Badge>;
}

const tenantTones: Record<TenantStatus, Tone> = { active: 'ok', suspended: 'warn', deleting: 'bad', deleted: 'neutral' };

export function TenantStatusBadge({ status }: { status: TenantStatus }) {
  return <Badge tone={tenantTones[status] ?? 'neutral'}>{words(status)}</Badge>;
}

/** An instant with how far it is from now; an expiry that has passed is marked. */
export function Expiry({ at, label = 'Expires' }: { at: string | undefined; label?: string }) {
  if (!at) return <span className="muted">No time limit</span>;
  const past = isPast(at);
  return (
    <span className={past ? 'expired' : undefined}>
      {label} {formatDateTime(at)} <span className="muted">({past ? `expired ${relativeTo(at)}` : relativeTo(at)})</span>
    </span>
  );
}

/** A definition list of facts. */
export function Facts({ items }: { items: [string, ReactNode][] }) {
  return (
    <dl className="facts">
      {items.map(([term, value]) => (
        <div key={term} className="fact">
          <dt>{term}</dt>
          <dd>{value ?? '—'}</dd>
        </div>
      ))}
    </dl>
  );
}

/** A labelled multi-line JSON editor that says what is wrong with the text, if anything. */
export function JsonEditor({
  label,
  value,
  onChange,
  rows = 12,
  problem,
  help,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  rows?: number;
  problem?: string | null;
  help?: ReactNode;
}) {
  const id = useId();
  const helpId = useId();
  const problemId = useId();
  const describedBy = [help ? helpId : null, problem ? problemId : null].filter(Boolean).join(' ') || undefined;
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <textarea
        id={id}
        className="code-input"
        value={value}
        onChange={(e) => onChange(e.target.value)}
        rows={rows}
        spellCheck={false}
        autoComplete="off"
        autoCapitalize="off"
        aria-invalid={problem ? true : undefined}
        aria-describedby={describedBy}
      />
      {help && (
        <p id={helpId} className="field-help">
          {help}
        </p>
      )}
      {problem && (
        <p id={problemId} className="field-error" role="alert">
          {problem}
        </p>
      )}
    </div>
  );
}

/** Parses JSON text, or says why it cannot. */
export function parseJson(text: string): { value: unknown; problem: null } | { value: undefined; problem: string } {
  try {
    return { value: JSON.parse(text) as unknown, problem: null };
  } catch (error) {
    return { value: undefined, problem: `This is not JSON: ${error instanceof Error ? error.message : String(error)}` };
  }
}

/** A "load more" button for a keyset page. */
export function MoreButton({ cursor, loading, onMore }: { cursor: string | null | undefined; loading: boolean; onMore: () => void }) {
  if (!cursor) return null;
  return (
    <div className="button-row">
      <button type="button" className="button" onClick={onMore} disabled={loading}>
        {loading ? 'Loading…' : 'Load more'}
      </button>
    </div>
  );
}
