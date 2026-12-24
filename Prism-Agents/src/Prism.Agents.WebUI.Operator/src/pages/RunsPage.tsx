import { useEffect, useId, useState, type FormEvent } from 'react';
import { runStatuses, type Page, type RunRecord, type RunStatus } from '../api/types';
import { useApi } from '../auth';
import { ErrorMessage, Loading, MoreButton, Panel, RunStatusBadge } from '../components/common';
import { formatDateTime, formatInteger, words } from '../format';
import { Link, runHref } from '../router';

interface Filter {
  scope: 'tenant' | 'all';
  status: RunStatus | '';
  agent: string;
  session: string;
  tenant: string;
  inFlight: boolean;
}

const initial: Filter = { scope: 'tenant', status: '', agent: '', session: '', tenant: '', inFlight: false };

/** The runs of the caller's tenant, or, for an operator, of every tenant (an audited read across tenants, without content). */
export function RunsPage() {
  const api = useApi();
  const ids = useId();
  const [draft, setDraft] = useState<Filter>(initial);
  const [filter, setFilter] = useState<Filter>(initial);
  const [state, setState] = useState<{ items: RunRecord[]; next: string | null; loading: boolean; error: unknown }>({ items: [], next: null, loading: true, error: null });

  const load = async (cursor: string | null, signal?: AbortSignal) => {
    setState((s) => ({ ...s, loading: true, error: null }));
    try {
      const page: Page<RunRecord> =
        filter.scope === 'all'
          ? await api.listRunsAcrossTenants({ tenant: filter.tenant, status: filter.status, agent: filter.agent, inFlight: filter.inFlight, cursor }, signal)
          : await api.listRuns({ status: filter.status, agent: filter.agent, session: filter.session, cursor }, signal);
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
  }, [api, filter]);

  const apply = (event: FormEvent) => {
    event.preventDefault();
    setFilter(draft);
  };
  const set = <K extends keyof Filter>(key: K, value: Filter[K]) => setDraft((d) => ({ ...d, [key]: value }));
  const all = filter.scope === 'all';

  return (
    <div className="stack">
      <Panel title="Find runs" description="Newest first. Across every tenant needs runs.read_all_tenants in the system scope; each such read is audited.">
        <form className="filters" onSubmit={apply}>
          <fieldset className="segmented">
            <legend className="visually-hidden">Whose runs</legend>
            <label>
              <input type="radio" name={`${ids}-scope`} checked={draft.scope === 'tenant'} onChange={() => set('scope', 'tenant')} /> Your tenant
            </label>
            <label>
              <input type="radio" name={`${ids}-scope`} checked={draft.scope === 'all'} onChange={() => set('scope', 'all')} /> Every tenant
            </label>
          </fieldset>
          <div className="field">
            <label htmlFor={`${ids}-status`}>Status</label>
            <select id={`${ids}-status`} value={draft.status} onChange={(e) => set('status', e.target.value as RunStatus | '')}>
              <option value="">Any</option>
              {runStatuses.map((s) => (
                <option key={s} value={s}>
                  {words(s)}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor={`${ids}-agent`}>Agent</label>
            <input id={`${ids}-agent`} value={draft.agent} onChange={(e) => set('agent', e.target.value)} />
          </div>
          {draft.scope === 'tenant' ? (
            <div className="field">
              <label htmlFor={`${ids}-session`}>Session</label>
              <input id={`${ids}-session`} value={draft.session} onChange={(e) => set('session', e.target.value)} />
            </div>
          ) : (
            <>
              <div className="field">
                <label htmlFor={`${ids}-tenant`}>Tenant</label>
                <input id={`${ids}-tenant`} value={draft.tenant} onChange={(e) => set('tenant', e.target.value)} />
              </div>
              <label className="choice">
                <input type="checkbox" checked={draft.inFlight} onChange={(e) => set('inFlight', e.target.checked)} /> In flight only
              </label>
            </>
          )}
          <button type="submit" className="button button-primary">
            Show runs
          </button>
        </form>
      </Panel>

      <Panel title={all ? 'Runs of every tenant' : 'Runs of your tenant'}>
        {state.loading && state.items.length === 0 && <Loading />}
        <ErrorMessage error={state.error} title="The runs could not be read" />
        {!state.loading && !state.error && state.items.length === 0 && <p className="empty">No run matches.</p>}
        {state.items.length > 0 && (
          <div className="table-wrap">
            <table className="data-table">
              <caption className="visually-hidden">Runs</caption>
              <thead>
                <tr>
                  <th scope="col">Run</th>
                  {all && <th scope="col">Tenant</th>}
                  <th scope="col">Agent</th>
                  <th scope="col">Status</th>
                  <th scope="col">Created</th>
                  <th scope="col" className="num">
                    Steps
                  </th>
                  <th scope="col" className="num">
                    Tokens
                  </th>
                </tr>
              </thead>
              <tbody>
                {state.items.map((run) => (
                  <tr key={`${run.tenant}|${run.id}`}>
                    <td>
                      {/* A run of another tenant is not readable through the caller's own routes, so it is not a link. */}
                      {all ? (
                        <code>{run.id}</code>
                      ) : (
                        <Link to={runHref(run.id)}>
                          <code>{run.id}</code>
                        </Link>
                      )}
                    </td>
                    {all && (
                      <td>
                        <code>{run.tenant}</code>
                      </td>
                    )}
                    <td>{run.activeAgent ?? run.agentName}</td>
                    <td>
                      <RunStatusBadge status={run.status} />
                    </td>
                    <td>{formatDateTime(run.createdAt)}</td>
                    <td className="num">{formatInteger(run.stepCount ?? 0)}</td>
                    <td className="num">{formatInteger((run.inputTokens ?? 0) + (run.outputTokens ?? 0))}</td>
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
