import { useId, useState, type FormEvent } from 'react';
import type { AgentsApi } from '../api/agents';
import type { OperationRecord, TenantRecord } from '../api/types';
import { useApi } from '../auth';
import { ErrorMessage, Facts, Loading, Panel, TenantStatusBadge, useAsync } from '../components/common';
import { formatDateTime, saveBlob, words } from '../format';
import { Link } from '../router';

/** The tenant's record, read from the list of tenants (there is no route that reads one tenant): the first five pages are searched. */
async function findTenant(api: AgentsApi, tenant: string, signal: AbortSignal): Promise<TenantRecord | null> {
  let cursor: string | null = null;
  for (let page = 0; page < 5; page++) {
    const result = await api.listTenants('', cursor, signal);
    const found = result.items.find((t) => t.id === tenant);
    if (found) return found;
    cursor = result.nextCursor ?? null;
    if (!cursor) break;
  }
  return null;
}

/** One tenant, for an operator: its status, suspend and resume, the request and withdrawal of its deletion, its operations and its export. */
export function TenantPage({ tenant }: { tenant: string }) {
  const api = useApi();
  const record = useAsync((signal) => findTenant(api, tenant, signal), [api, tenant]);
  const [operation, setOperation] = useState<string | null>(null);

  return (
    <div className="stack">
      <p>
        <Link to="/tenants">← All tenants</Link>
      </p>
      <Panel
        title="The tenant"
        actions={
          <button type="button" className="button button-quiet" onClick={record.reload}>
            Refresh
          </button>
        }
      >
        {record.loading && !record.data && <Loading />}
        <ErrorMessage error={record.error} title="The tenant could not be read" />
        {record.data === null && <p className="muted">The tenant is not among the first tenants listed; its actions below still work by its identifier.</p>}
        {record.data && (
          <Facts
            items={[
              ['Tenant', <code key="id">{record.data.id}</code>],
              ['Name', record.data.displayName ?? '—'],
              ['Status', <TenantStatusBadge key="s" status={record.data.status} />],
              ['Created', formatDateTime(record.data.createdAt)],
              ['Suspended', record.data.suspendedAt ? formatDateTime(record.data.suspendedAt) : 'no'],
              ['Settings version', String(record.data.settingsVersion ?? 0)],
            ]}
          />
        )}
      </Panel>
      <Suspension tenant={tenant} record={record.data ?? null} onDone={record.reload} />
      <Deletion tenant={tenant} record={record.data ?? null} onOperation={setOperation} onDone={record.reload} />
      <Export tenant={tenant} onOperation={setOperation} />
      <Operation tenant={tenant} watched={operation} />
    </div>
  );
}

function useAction() {
  const [state, setState] = useState<{ busy: boolean; error: unknown; done: string | null }>({ busy: false, error: null, done: null });
  const run = async (done: string, action: () => Promise<void>, after?: () => void) => {
    setState({ busy: true, error: null, done: null });
    try {
      await action();
      setState({ busy: false, error: null, done });
      after?.();
    } catch (error) {
      setState({ busy: false, error, done: null });
    }
  };
  return { state, run };
}

function Suspension({ tenant, record, onDone }: { tenant: string; record: TenantRecord | null; onDone: () => void }) {
  const api = useApi();
  const reasonId = useId();
  const [reason, setReason] = useState('');
  const { state, run } = useAction();
  const suspended = record?.status === 'suspended';
  return (
    <Panel title="Suspension" description="A suspended tenant's new runs are refused and its runs are suspended; resuming lifts it and resumes them. Needs tenants.manage.">
      {!suspended && (
        <div className="field">
          <label htmlFor={reasonId}>Reason</label>
          <input id={reasonId} value={reason} onChange={(e) => setReason(e.target.value)} />
        </div>
      )}
      <div className="button-row">
        {suspended ? (
          <button type="button" className="button" disabled={state.busy} onClick={() => void run('The tenant is resumed.', () => api.resumeTenant(tenant), onDone)}>
            Resume the tenant
          </button>
        ) : (
          <button type="button" className="button button-danger" disabled={state.busy} onClick={() => void run('The tenant is suspended.', () => api.suspendTenant(tenant, reason), onDone)}>
            Suspend the tenant
          </button>
        )}
      </div>
      {state.done && (
        <p className="notice notice-ok" role="status">
          {state.done}
        </p>
      )}
      <ErrorMessage error={state.error} title="The tenant's state did not change" />
    </Panel>
  );
}

function Deletion({ tenant, record, onOperation, onDone }: { tenant: string; record: TenantRecord | null; onOperation: (id: string) => void; onDone: () => void }) {
  const api = useApi();
  const inputId = useId();
  const [typed, setTyped] = useState('');
  const { state, run } = useAction();
  const matches = typed === tenant;

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!matches) return;
    void run(
      'The deletion is requested. It runs once the grace period has passed, unless it is withdrawn first.',
      async () => {
        const started = await api.requestDeletion(tenant);
        onOperation(started.operation);
        setTyped('');
      },
      onDone,
    );
  };

  return (
    <Panel title="Deletion" description="Deletes the tenant and all its data after the deployment's grace period. Until then it can be withdrawn. Needs tenants.manage.">
      <form onSubmit={submit} className="danger-zone">
        <label htmlFor={inputId}>
          Type <code>{tenant}</code> to confirm
        </label>
        <input id={inputId} value={typed} onChange={(e) => setTyped(e.target.value)} autoComplete="off" spellCheck={false} aria-describedby={`${inputId}-help`} />
        <p id={`${inputId}-help`} className="field-help">
          The identifier must match exactly, case included.
        </p>
        <div className="button-row">
          <button type="submit" className="button button-danger" disabled={!matches || state.busy}>
            Request the deletion
          </button>
          <button
            type="button"
            className="button"
            disabled={state.busy || (record !== null && record.status !== 'deleting')}
            onClick={() => void run('The deletion is withdrawn.', () => api.withdrawDeletion(tenant), onDone)}
          >
            Withdraw the deletion
          </button>
        </div>
      </form>
      {state.done && (
        <p className="notice notice-ok" role="status">
          {state.done}
        </p>
      )}
      <ErrorMessage error={state.error} title="The deletion did not change" />
    </Panel>
  );
}

function Export({ tenant, onOperation }: { tenant: string; onOperation: (id: string) => void }) {
  const api = useApi();
  const { state, run } = useAction();
  return (
    <Panel title="Export" description="One zip archive of the tenant's data, with a manifest. The export is an operation of its own, and audited. Needs tenants.export.">
      <div className="button-row">
        <button
          type="button"
          className="button"
          disabled={state.busy}
          onClick={() =>
            void run('The export is downloaded.', async () => {
              const exported = await api.exportTenant(tenant);
              saveBlob(exported.blob, exported.fileName);
              if (exported.operation) onOperation(exported.operation);
            })
          }
        >
          {state.busy ? 'Preparing…' : 'Download the export'}
        </button>
      </div>
      {state.done && (
        <p className="notice notice-ok" role="status">
          {state.done}
        </p>
      )}
      <ErrorMessage error={state.error} title="The export failed" />
    </Panel>
  );
}

function Operation({ tenant, watched }: { tenant: string; watched: string | null }) {
  const api = useApi();
  const fieldId = useId();
  const [typed, setTyped] = useState('');
  const [asked, setAsked] = useState<string | null>(null);
  const id = asked ?? watched;
  const operation = useAsync<OperationRecord | null>((signal) => (id ? api.getOperation(tenant, id, signal) : Promise.resolve(null)), [api, tenant, id]);

  return (
    <Panel title="Operations" description="A deletion or an export goes on in the background as an operation; read its state and progress here.">
      <form
        className="filters"
        onSubmit={(e) => {
          e.preventDefault();
          if (typed.trim()) setAsked(typed.trim());
        }}
      >
        <div className="field">
          <label htmlFor={fieldId}>Operation identifier</label>
          <input id={fieldId} value={typed} onChange={(e) => setTyped(e.target.value)} autoComplete="off" spellCheck={false} />
        </div>
        <button type="submit" className="button">
          Read the operation
        </button>
        {id && (
          <button type="button" className="button button-quiet" onClick={operation.reload}>
            Refresh
          </button>
        )}
      </form>
      {id && operation.loading && !operation.data && <Loading />}
      <ErrorMessage error={operation.error} title="The operation could not be read" />
      {operation.data && (
        <Facts
          items={[
            ['Operation', <code key="id">{operation.data.id}</code>],
            ['Kind', words(operation.data.kind)],
            ['State', words(operation.data.state)],
            ['Requested', `${formatDateTime(operation.data.requestedAt)} by ${operation.data.requestedBy}`],
            ['Not before', formatDateTime(operation.data.notBefore)],
            ['Deadline', formatDateTime(operation.data.deadline)],
            ['Completed', formatDateTime(operation.data.completedAt)],
            ['Progress', Object.entries(operation.data.progress ?? {}).map(([k, v]) => `${k}: ${v}`).join('; ') || '—'],
            ['Error', operation.data.error ?? 'none'],
          ]}
        />
      )}
    </Panel>
  );
}
