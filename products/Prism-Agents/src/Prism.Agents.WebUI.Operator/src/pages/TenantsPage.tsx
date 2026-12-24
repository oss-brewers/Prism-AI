import { useEffect, useId, useState, type FormEvent } from 'react';
import { tenantStatuses, type TenantRecord, type TenantStatus } from '../api/types';
import { useApi } from '../auth';
import { ErrorMessage, Loading, MoreButton, Panel, TenantStatusBadge } from '../components/common';
import { formatDateTime, words } from '../format';
import { Link, navigate, tenantHref } from '../router';

// As the server checks a tenant id (IdentifierRules.CheckTenant): at most 128 letters, digits, hyphens, underscores and dots.
const TENANT_ID = /^[A-Za-z0-9._-]{1,128}$/;

/** The tenants of the deployment, for an operator: list them, and create one. */
export function TenantsPage() {
  const api = useApi();
  const statusId = useId();
  const [status, setStatus] = useState<TenantStatus | ''>('');
  const [state, setState] = useState<{ items: TenantRecord[]; next: string | null; loading: boolean; error: unknown }>({ items: [], next: null, loading: true, error: null });
  const [generation, setGeneration] = useState(0);

  const load = async (cursor: string | null, signal?: AbortSignal) => {
    setState((s) => ({ ...s, loading: true, error: null }));
    try {
      const page = await api.listTenants(status, cursor, signal);
      if (signal?.aborted) return;
      setState((s) => ({ items: cursor ? [...s.items, ...page.items] : page.items, next: page.nextCursor ?? null, loading: false, error: null }));
    } catch (error) {
      if (signal?.aborted) return;
      setState((s) => ({ ...s, items: cursor ? s.items : [], loading: false, error }));
    }
  };

  useEffect(() => {
    const controller = new AbortController();
    void load(null, controller.signal);
    return () => controller.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, status, generation]);

  return (
    <div className="stack">
      <CreateTenant onCreated={() => setGeneration((g) => g + 1)} />
      <Panel
        title="Tenants"
        description="Listing the tenants is a read across tenants: it needs runs.read_all_tenants in the system scope, and it is audited."
        actions={
          <div className="field field-inline">
            <label htmlFor={statusId}>Status</label>
            <select id={statusId} value={status} onChange={(e) => setStatus(e.target.value as TenantStatus | '')}>
              <option value="">Any</option>
              {tenantStatuses.map((s) => (
                <option key={s} value={s}>
                  {words(s)}
                </option>
              ))}
            </select>
          </div>
        }
      >
        {state.loading && state.items.length === 0 && <Loading />}
        <ErrorMessage error={state.error} title="The tenants could not be read" />
        {!state.loading && !state.error && state.items.length === 0 && <p className="empty">No tenant matches.</p>}
        {state.items.length > 0 && (
          <div className="table-wrap">
            <table className="data-table">
              <caption className="visually-hidden">Tenants</caption>
              <thead>
                <tr>
                  <th scope="col">Tenant</th>
                  <th scope="col">Name</th>
                  <th scope="col">Status</th>
                  <th scope="col">Created</th>
                  <th scope="col" className="num">
                    Settings version
                  </th>
                </tr>
              </thead>
              <tbody>
                {state.items.map((tenant) => (
                  <tr key={tenant.id}>
                    <td>
                      <Link to={tenantHref(tenant.id)}>
                        <code>{tenant.id}</code>
                      </Link>
                    </td>
                    <td>{tenant.displayName ?? '—'}</td>
                    <td>
                      <TenantStatusBadge status={tenant.status} />
                    </td>
                    <td>{formatDateTime(tenant.createdAt)}</td>
                    <td className="num">{tenant.settingsVersion ?? 0}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <MoreButton cursor={state.next} loading={state.loading} onMore={() => void load(state.next)} />
      </Panel>
    </div>
  );
}

function CreateTenant({ onCreated }: { onCreated: () => void }) {
  const api = useApi();
  const idField = useId();
  const nameField = useId();
  const [id, setId] = useState('');
  const [name, setName] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const [state, setState] = useState<{ busy: boolean; error: unknown; created: TenantRecord | null }>({ busy: false, error: null, created: null });

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const tenant = id.trim();
    if (!TENANT_ID.test(tenant)) {
      setProblem('A tenant identifier is 1 to 128 letters, digits, hyphens, underscores and dots.');
      return;
    }
    setProblem(null);
    setState({ busy: true, error: null, created: null });
    try {
      const created = await api.createTenant(tenant, name.trim() || null);
      setState({ busy: false, error: null, created });
      setId('');
      setName('');
      onCreated();
    } catch (error) {
      setState({ busy: false, error, created: null });
    }
  };

  return (
    <Panel title="Create a tenant" description="Creating a tenant that exists returns it unchanged. Needs tenants.manage in that tenant.">
      <form className="filters" onSubmit={(e) => void submit(e)} noValidate>
        <div className="field">
          <label htmlFor={idField}>Tenant identifier</label>
          <input id={idField} value={id} onChange={(e) => setId(e.target.value)} autoComplete="off" spellCheck={false} aria-invalid={problem ? true : undefined} />
        </div>
        <div className="field">
          <label htmlFor={nameField}>Display name</label>
          <input id={nameField} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <button type="submit" className="button button-primary" disabled={state.busy}>
          Create the tenant
        </button>
      </form>
      {problem && (
        <p className="field-error" role="alert">
          {problem}
        </p>
      )}
      {state.created && (
        <p className="notice notice-ok" role="status">
          The tenant <code>{state.created.id}</code> is {words(state.created.status)}.{' '}
          <a
            href="#open"
            onClick={(e) => {
              e.preventDefault();
              navigate(tenantHref(state.created!.id));
            }}
          >
            Open it
          </a>
        </p>
      )}
      <ErrorMessage error={state.error} title="The tenant was not created" />
    </Panel>
  );
}
