import { useId, useState, type FormEvent } from 'react';
import { AgentsError } from '../api/client';
import type { ApprovalQueueItem, ApprovalRequestSpec, Json, PendingRequest } from '../api/types';
import { useApi } from '../auth';
import { Badge, ErrorMessage, Expiry, Facts, JsonEditor, Loading, Panel, parseJson, useAsync } from '../components/common';
import { formatDuration, isPast, prettyJson, words } from '../format';
import { Link, runHref } from '../router';

interface Loaded {
  spec: ApprovalRequestSpec;
  pending: PendingRequest | null;
  queued: ApprovalQueueItem | null;
}

/** What an approver is shown for one call, and the decision: approve, reject with a reason, or edit the arguments and approve. */
export function ApprovalPage({ run, request }: { run: string; request: string }) {
  const api = useApi();
  const loaded = useAsync<Loaded>(
    async (signal) => {
      // What the run waits for names the run whose step asked (a child run of a delegation), where the full request is read.
      const pending = (await api.pending(run, signal).catch(() => [] as PendingRequest[])).find((p) => p.requestId === request) ?? null;
      const spec = await api.getApproval(pending?.run ?? run, request, signal);
      const queued = (await api.listApprovals(signal).catch(() => null))?.find((q) => q.requestId === request) ?? null;
      return { spec, pending, queued };
    },
    [api, run, request],
  );
  const [decided, setDecided] = useState<string | null>(null);

  if (loaded.loading && !loaded.data) return <Loading />;
  if (!loaded.data) {
    return (
      <div className="stack">
        <ErrorMessage error={loaded.error} title="The approval request could not be read" />
        <p>
          <Link to="/">Back to the approvals</Link>
        </p>
      </div>
    );
  }

  const { spec, queued } = loaded.data;
  const rules = spec.approvers;
  const expired = isPast(spec.expiresAt);
  return (
    <div className="stack">
      <p>
        <Link to="/">← All approvals</Link>
      </p>
      <Panel
        title={`The call of ${spec.tool}`}
        description={spec.reason ? `Why it needs approval: ${spec.reason}` : 'The call waits for a decision before it runs.'}
        actions={<Badge tone={spec.risk === 'destructive' ? 'bad' : spec.risk === 'stateChanging' ? 'warn' : 'neutral'}>{words(spec.risk)}</Badge>}
      >
        <Facts
          items={[
            ['Tenant', <code key="t">{spec.tenant}</code>],
            ['Agent', `${spec.agent} (version ${spec.agentVersion})`],
            [
              'Run and step',
              <span key="r">
                <Link to={runHref(run)}>
                  <code>{spec.run}</code>
                </Link>
                , step {spec.step}, call <code>{spec.callId}</code>
              </span>,
            ],
            ['Acting for', spec.requestedFor ?? 'no user'],
            ['Subject and rule', <span key="s"><code>{spec.subject}</code> · {spec.rule}</span>],
            ['Who may decide', rules.assignees.join(', ')],
            ['Quorum', queued ? `${queued.approvals ?? 0} of ${rules.requiredApprovers ?? 1} approvals so far` : `${rules.requiredApprovers ?? 1} approver(s) must approve; one rejection rejects`],
            ['Expiry', <Expiry key="e" at={spec.expiresAt} />],
            ['When nobody decides', words(spec.onExpiry ?? rules.onExpiry ?? 'reject')],
            ['Escalation', rules.escalationAssignees?.length ? `${rules.escalationAssignees.join(', ')}${queued?.escalated ? ' (escalated)' : ''}` : 'none'],
            ['Rules', [rules.separateFromRequester ? 'the user the run acts for may not decide' : null, rules.allowEdit ? 'an approver may edit the arguments' : 'no edit', rules.expiresAfter ? `waits ${formatDuration(rules.expiresAfter)}` : null].filter(Boolean).join('; ')],
          ]}
        />
        <h3>Arguments</h3>
        {spec.argumentsWithheld ? (
          <div className="notice notice-warn" role="note">
            <p>The arguments are withheld: reading a run's content needs the permission runs.read_content.</p>
            <p className="notice-meta">
              SHA-256 <code>{spec.argumentsSha256}</code>
            </p>
          </div>
        ) : (
          <>
            <pre className="code-block" aria-label="The arguments of the call">
              {prettyJson(spec.arguments)}
            </pre>
            <p className="muted small">
              SHA-256 <code>{spec.argumentsSha256}</code>
            </p>
          </>
        )}
      </Panel>

      {decided ? (
        <div className="notice notice-ok" role="status">
          <p className="notice-title">{decided}</p>
          <p>
            <Link to="/">Back to the approvals</Link> · <Link to={runHref(run)}>Watch the run</Link>
          </p>
        </div>
      ) : (
        <DecisionPanel run={run} spec={spec} expired={expired} onDecided={setDecided} />
      )}
    </div>
  );
}

function DecisionPanel({ run, spec, expired, onDecided }: { run: string; spec: ApprovalRequestSpec; expired: boolean; onDecided: (message: string) => void }) {
  const api = useApi();
  const reasonId = useId();
  const [reason, setReason] = useState('');
  const [mode, setMode] = useState<'decide' | 'edit'>('decide');
  const [edit, setEdit] = useState(() => prettyJson(spec.arguments));
  const [checked, setChecked] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [state, setState] = useState<{ busy: boolean; error: unknown }>({ busy: false, error: null });
  const canEdit = spec.approvers.allowEdit === true && !spec.argumentsWithheld;

  const run_ = async (action: () => Promise<void>) => {
    setState({ busy: true, error: null });
    try {
      await action();
      setState({ busy: false, error: null });
    } catch (error) {
      setState({ busy: false, error });
    }
  };

  const editedArguments = (): Json | undefined => {
    const parsed = parseJson(edit);
    if (parsed.problem !== null) {
      setProblem(parsed.problem);
      return undefined;
    }
    if (typeof parsed.value !== 'object' || parsed.value === null || Array.isArray(parsed.value)) {
      setProblem('The arguments must be a JSON object.');
      return undefined;
    }
    setProblem(null);
    return parsed.value as Json;
  };

  const approve = (event: FormEvent) => {
    event.preventDefault();
    void run_(async () => {
      await api.decide(run, spec.requestId, { decision: 'approve', reason: reason.trim() || null, arguments: null });
      onDecided('Approved. Your decision is recorded; the call runs once every approval it needs is in.');
    });
  };

  const reject = () => {
    if (!reason.trim()) {
      setProblem('Give a reason for the rejection: the model reads it, and it is kept with the decision.');
      return;
    }
    setProblem(null);
    void run_(async () => {
      await api.decide(run, spec.requestId, { decision: 'reject', reason: reason.trim(), arguments: null });
      onDecided('Rejected. The call does not run, and the model reads your reason.');
    });
  };

  const check = () => {
    const args = editedArguments();
    if (args === undefined) return;
    void run_(async () => {
      const proposed = await api.proposeArguments(run, spec.requestId, args);
      setChecked(proposed.argumentsSha256);
    });
  };

  const approveEdited = () => {
    const args = editedArguments();
    if (args === undefined) return;
    void run_(async () => {
      await api.decide(run, spec.requestId, { decision: 'approve', reason: reason.trim() || null, arguments: args });
      onDecided('Approved with your edit. The call runs with the arguments you gave.');
    });
  };

  return (
    <Panel title="Your decision" description="The decision is recorded as yours, and audited.">
      {expired && (
        <div className="notice notice-warn" role="note">
          <p>This request has expired; the run host may already have applied its expiry action, and a decision may be refused.</p>
        </div>
      )}
      <form onSubmit={approve} noValidate>
        <div className="field">
          <label htmlFor={reasonId}>Reason</label>
          <textarea id={reasonId} rows={3} value={reason} onChange={(e) => setReason(e.target.value)} aria-describedby={`${reasonId}-help`} />
          <p id={`${reasonId}-help`} className="field-help">
            Optional for an approval; required for a rejection, whose reason the model reads.
          </p>
        </div>

        {mode === 'edit' && (
          <>
            <JsonEditor
              label="Arguments to run the call with"
              value={edit}
              onChange={(value) => {
                setEdit(value);
                setChecked(null);
              }}
              help="The server checks the arguments against the tool's schema. Check them before approving, or approve and let the server check."
            />
            {checked && (
              <p className="notice notice-ok" role="status">
                The edit is valid for the tool's schema. SHA-256 <code>{checked}</code>
              </p>
            )}
          </>
        )}

        {problem && (
          <p className="field-error" role="alert">
            {problem}
          </p>
        )}
        <ErrorMessage error={state.error} title={state.error instanceof AgentsError && state.error.code === 'tool.arguments_invalid' ? 'The edit is not valid' : 'The decision was not recorded'} />

        <div className="button-row">
          {mode === 'decide' ? (
            <>
              <button type="submit" className="button button-primary" disabled={state.busy}>
                Approve
              </button>
              <button type="button" className="button button-danger" onClick={reject} disabled={state.busy}>
                Reject
              </button>
              {canEdit && (
                <button type="button" className="button" onClick={() => setMode('edit')} disabled={state.busy}>
                  Edit the arguments
                </button>
              )}
            </>
          ) : (
            <>
              <button type="button" className="button" onClick={check} disabled={state.busy}>
                Check the edit
              </button>
              <button type="button" className="button button-primary" onClick={approveEdited} disabled={state.busy}>
                Approve with these arguments
              </button>
              <button
                type="button"
                className="button button-quiet"
                onClick={() => {
                  setMode('decide');
                  setProblem(null);
                }}
                disabled={state.busy}
              >
                Cancel the edit
              </button>
            </>
          )}
        </div>
      </form>
    </Panel>
  );
}
