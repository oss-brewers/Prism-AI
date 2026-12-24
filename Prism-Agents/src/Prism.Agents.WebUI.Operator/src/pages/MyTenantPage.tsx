import { useEffect, useId, useState, type FormEvent } from 'react';
import { AgentsError } from '../api/client';
import { quotaKinds, type QuotaKindName, type QuotaLimit, type TenantApprovalPolicy, type TenantSettings, type TenantSettingsVersion } from '../api/types';
import { useApi } from '../auth';
import { ErrorMessage, Facts, JsonEditor, Loading, Panel, parseJson, useAsync } from '../components/common';
import { formatDateTime, formatDuration, prettyJson, words } from '../format';
import { Link, myTenantHref, tenantSections, type TenantSection } from '../router';

const sectionLabels: Record<TenantSection, string> = { settings: 'Settings', policy: 'Approval policy', quotas: 'Quotas' };

/** The caller's own tenant, as its administrator sees it: its settings, its approval policy and its quotas. */
export function MyTenantPage({ section }: { section: TenantSection }) {
  return (
    <div className="stack">
      <p className="muted">The tenant your credential belongs to. A tenant can narrow what the deployment allows, never widen it.</p>
      <nav aria-label="Tenant sections" className="tabs">
        {tenantSections.map((s) => (
          <Link key={s} to={myTenantHref(s)} className="tab" aria-current={section === s ? 'page' : undefined}>
            {sectionLabels[s]}
          </Link>
        ))}
      </nav>
      {section === 'settings' && <SettingsSection />}
      {section === 'policy' && <PolicySection />}
      {section === 'quotas' && <QuotasSection />}
    </div>
  );
}

function SettingsSection() {
  const api = useApi();
  const settings = useAsync((signal) => api.readSettings(signal), [api]);
  const [editing, setEditing] = useState<{ base: TenantSettingsVersion; text: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [state, setState] = useState<{ busy: boolean; error: unknown; saved: number | null; latest: TenantSettingsVersion | null }>({ busy: false, error: null, saved: null, latest: null });

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!editing) return;
    const parsed = parseJson(editing.text);
    if (parsed.problem !== null || typeof parsed.value !== 'object' || parsed.value === null || Array.isArray(parsed.value)) {
      setProblem(parsed.problem ?? 'The settings must be a JSON object.');
      return;
    }
    setProblem(null);
    setState({ busy: true, error: null, saved: null, latest: null });
    try {
      const written = await api.updateSettings(parsed.value as TenantSettings, editing.base.version);
      setState({ busy: false, error: null, saved: written.version, latest: null });
      setEditing(null);
      settings.reload();
    } catch (error) {
      // Someone saved first: the edit is kept, and the latest version is offered.
      const latest = error instanceof AgentsError && error.isConflict ? await api.readSettings().catch(() => null) : null;
      setState({ busy: false, error, saved: null, latest });
    }
  };

  if (settings.loading && !settings.data) return <Loading />;
  return (
    <Panel
      title="Settings"
      description="Reading needs settings.read; saving needs settings.write, and policy.write when the approval policy changes. A save names the version it replaces."
      actions={
        !editing &&
        settings.data && (
          <button type="button" className="button" onClick={() => setEditing({ base: settings.data!, text: prettyJson(settings.data!.settings) })}>
            Edit the settings
          </button>
        )
      }
    >
      <ErrorMessage error={settings.error} title="The settings could not be read" />
      {state.saved !== null && (
        <p className="notice notice-ok" role="status">
          Saved as version {state.saved}.
        </p>
      )}
      {settings.data && (
        <Facts
          items={[
            ['Version', settings.data.version === 0 ? "0: the tenant has none of its own, so the deployment's apply" : String(settings.data.version)],
            ['Changed', settings.data.changedAt ? `${formatDateTime(settings.data.changedAt)} by ${settings.data.changedBy ?? '—'}` : '—'],
          ]}
        />
      )}
      {editing ? (
        <form onSubmit={(e) => void save(e)} noValidate>
          <JsonEditor
            label="Settings as JSON"
            value={editing.text}
            onChange={(text) => setEditing({ ...editing, text })}
            rows={20}
            problem={problem}
            help={`You are editing version ${editing.base.version}.`}
          />
          {state.latest ? (
            <div className="notice notice-error" role="alert">
              <p className="notice-title">Someone changed these settings</p>
              <p>
                You edited version {editing.base.version}; the latest is version {state.latest.version}
                {state.latest.changedBy ? `, saved by ${state.latest.changedBy}` : ''}. Your edit is kept below.
              </p>
              <div className="button-row">
                <button type="button" className="button" onClick={() => { setEditing({ base: state.latest!, text: editing.text }); setState({ busy: false, error: null, saved: null, latest: null }); }}>
                  Keep my edit, to save over version {state.latest.version}
                </button>
                <button type="button" className="button button-quiet" onClick={() => { setEditing({ base: state.latest!, text: prettyJson(state.latest!.settings) }); setState({ busy: false, error: null, saved: null, latest: null }); }}>
                  Discard my edit and load version {state.latest.version}
                </button>
              </div>
            </div>
          ) : (
            <ErrorMessage error={state.error} title="The settings were not saved" />
          )}
          <div className="button-row">
            <button type="submit" className="button button-primary" disabled={state.busy}>
              Save
            </button>
            <button type="button" className="button button-quiet" onClick={() => { setEditing(null); setProblem(null); setState({ busy: false, error: null, saved: null, latest: null }); }}>
              Cancel
            </button>
          </div>
        </form>
      ) : (
        settings.data && (
          <pre className="code-block" aria-label="The settings as JSON">
            {prettyJson(settings.data.settings)}
          </pre>
        )
      )}
    </Panel>
  );
}

function PolicySection() {
  const api = useApi();
  const settings = useAsync((signal) => api.readSettings(signal), [api]);
  const [text, setText] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [state, setState] = useState<{ busy: boolean; error: unknown; saved: number | null }>({ busy: false, error: null, saved: null });
  const policy: TenantApprovalPolicy = settings.data?.settings.approvals ?? { rules: [] };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    const parsed = parseJson(text ?? '');
    const value = parsed.value as TenantApprovalPolicy | undefined;
    if (parsed.problem !== null || !value || !Array.isArray(value.rules)) {
      setProblem(parsed.problem ?? 'The policy is an object with a list of rules: {"rules": [...]}.');
      return;
    }
    setProblem(null);
    setState({ busy: true, error: null, saved: null });
    try {
      const written = await api.updateApprovalPolicy(value);
      setState({ busy: false, error: null, saved: written.version });
      setText(null);
      settings.reload();
    } catch (error) {
      setState({ busy: false, error, saved: null });
    }
  };

  if (settings.loading && !settings.data) return <Loading />;
  return (
    <Panel
      title="Approval policy"
      description="The tenant's rules for its tools and risk classes (tool:<name>, risk:<class>). A rule the deployment or an agent's author locked cannot be relaxed. Needs policy.write."
      actions={
        text === null &&
        settings.data && (
          <button type="button" className="button" onClick={() => setText(prettyJson(policy))}>
            Edit the policy
          </button>
        )
      }
    >
      <ErrorMessage error={settings.error} title="The policy could not be read" />
      {state.saved !== null && (
        <p className="notice notice-ok" role="status">
          Saved: the settings are now version {state.saved}.
        </p>
      )}
      {text === null ? (
        policy.rules.length === 0 ? (
          <p className="empty">The tenant has no rules of its own: the agents' and the deployment's apply.</p>
        ) : (
          <div className="table-wrap">
            <table className="data-table">
              <caption className="visually-hidden">The tenant's approval rules</caption>
              <thead>
                <tr>
                  <th scope="col">Subject</th>
                  <th scope="col">Mode</th>
                  <th scope="col">Approvers</th>
                  <th scope="col" className="num">
                    Required
                  </th>
                  <th scope="col">Waits</th>
                </tr>
              </thead>
              <tbody>
                {policy.rules.map((rule) => (
                  <tr key={rule.subject}>
                    <td>
                      <code>{rule.subject}</code>
                    </td>
                    <td>{words(rule.mode ?? 'requireApproval')}</td>
                    <td>{rule.assignees?.join(', ') || '—'}</td>
                    <td className="num">{rule.requiredApprovers ?? '—'}</td>
                    <td>{rule.expiresAfter ? formatDuration(rule.expiresAfter) : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )
      ) : (
        <form onSubmit={(e) => void save(e)} noValidate>
          <JsonEditor
            label="Approval policy as JSON"
            value={text}
            onChange={setText}
            rows={14}
            problem={problem}
            help='Each rule: "subject" (tool:<name> or risk:<class>), "mode" (requireApproval or autonomous), "assignees", "requiredApprovers", "expiresAfter" (hh:mm:ss).'
          />
          <ErrorMessage error={state.error} title="The policy was not saved" />
          <div className="button-row">
            <button type="submit" className="button button-primary" disabled={state.busy}>
              Save the policy
            </button>
            <button type="button" className="button button-quiet" onClick={() => { setText(null); setProblem(null); }}>
              Cancel
            </button>
          </div>
        </form>
      )}
    </Panel>
  );
}

function kindName(kind: QuotaLimit['kind']): QuotaKindName | string {
  return typeof kind === 'number' ? (quotaKinds[kind] ?? String(kind)) : kind;
}

function QuotasSection() {
  const api = useApi();
  const fieldId = useId();
  const quotas = useAsync((signal) => api.readQuotas(signal), [api]);
  const [values, setValues] = useState<Record<string, string>>({});
  const [problem, setProblem] = useState<string | null>(null);
  const [state, setState] = useState<{ busy: boolean; error: unknown; saved: boolean }>({ busy: false, error: null, saved: false });

  useEffect(() => {
    if (!quotas.data) return;
    const next: Record<string, string> = {};
    for (const item of quotas.data) next[kindName(item.kind)] = String(item.limit);
    setValues(next);
  }, [quotas.data]);

  const save = async (event: FormEvent) => {
    event.preventDefault();
    const items: QuotaLimit[] = [];
    for (const kind of quotaKinds) {
      const text = (values[kind] ?? '').trim();
      if (text === '') continue;
      if (!/^\d+$/.test(text) || Number(text) < 1) {
        setProblem(`The limit of ${words(kind)} must be a whole number of at least 1, or empty for the deployment's default.`);
        return;
      }
      items.push({ kind, limit: Number(text) });
    }
    setProblem(null);
    setState({ busy: true, error: null, saved: false });
    try {
      await api.updateQuotas(items);
      setState({ busy: false, error: null, saved: true });
      quotas.reload();
    } catch (error) {
      setState({ busy: false, error, saved: false });
    }
  };

  const ceiling = state.error instanceof AgentsError && state.error.code === 'settings.exceeds_deployment';
  if (quotas.loading && !quotas.data) return <Loading />;
  return (
    <Panel
      title="Quotas"
      description="The tenant's own limits. Without one, the deployment's default applies. A limit can never exceed the deployment's ceiling (Prism:Agents:Quotas). Reading needs settings.read; saving needs settings.write."
    >
      <ErrorMessage error={quotas.error} title="The quotas could not be read" />
      <form onSubmit={(e) => void save(e)} noValidate>
        {quotaKinds.map((kind) => (
          <div className="field" key={kind}>
            <label htmlFor={`${fieldId}-${kind}`}>{kind === 'concurrentRuns' ? 'Runs at once' : words(kind)}</label>
            <input
              id={`${fieldId}-${kind}`}
              inputMode="numeric"
              value={values[kind] ?? ''}
              onChange={(e) => setValues((v) => ({ ...v, [kind]: e.target.value }))}
              aria-describedby={`${fieldId}-${kind}-help`}
              aria-invalid={problem || ceiling ? true : undefined}
            />
            <p id={`${fieldId}-${kind}-help`} className="field-help">
              Empty: the deployment's default.
            </p>
          </div>
        ))}
        {problem && (
          <p className="field-error" role="alert">
            {problem}
          </p>
        )}
        {state.saved && (
          <p className="notice notice-ok" role="status">
            The quotas are saved.
          </p>
        )}
        <ErrorMessage error={state.error} title={ceiling ? "The limit is above the deployment's ceiling" : 'The quotas were not saved'} />
        <div className="button-row">
          <button type="submit" className="button button-primary" disabled={state.busy}>
            Save the quotas
          </button>
        </div>
      </form>
    </Panel>
  );
}
