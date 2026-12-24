import type { AgentsApi } from '../api/agents';
import type { ApprovalQueueItem, PendingRequest, RunRecord } from '../api/types';
import { useApi } from '../auth';
import { Badge, ErrorMessage, Expiry, Loading, Panel, useAsync } from '../components/common';
import { approvalHref, Link, runHref } from '../router';

/** One approval that waits, from the run host's queue or, on a host that keeps none, from the runs that wait for approval. */
export interface QueueEntry {
  run: string;
  requestId: string;
  tool?: string;
  subject?: string;
  agent?: string;
  requestedFor?: string;
  reason?: string;
  assignees: string[];
  requiredApprovers: number;
  /** How many have approved so far; unknown without a queue. */
  approvals?: number;
  escalated?: boolean;
  expiresAt?: string;
}

export function fromQueueItem(item: ApprovalQueueItem): QueueEntry {
  return {
    run: item.run,
    requestId: item.requestId,
    tool: item.tool,
    subject: item.subject,
    agent: item.agent,
    requestedFor: item.requestedFor,
    reason: item.reason,
    assignees: item.assignees ?? [],
    requiredApprovers: item.requiredApprovers ?? 1,
    approvals: item.approvals ?? 0,
    escalated: item.escalated,
    expiresAt: item.expiresAt,
  };
}

export function fromPending(run: RunRecord, pending: PendingRequest): QueueEntry {
  return {
    run: run.id,
    requestId: pending.requestId,
    tool: pending.tool,
    subject: pending.approval?.subject,
    agent: run.activeAgent ?? run.agentName,
    requestedFor: run.user,
    reason: pending.approval?.reason,
    assignees: pending.approval?.approvers.assignees ?? [],
    requiredApprovers: pending.approval?.approvers.requiredApprovers ?? 1,
    expiresAt: pending.approval?.expiresAt,
  };
}

/** The pending approvals: the queue where the run host keeps one, else what each run that waits for approval waits for. */
export async function loadQueue(api: AgentsApi, signal: AbortSignal): Promise<{ source: 'queue' | 'runs'; entries: QueueEntry[] }> {
  const items = await api.listApprovals(signal);
  if (items) return { source: 'queue', entries: items.map(fromQueueItem) };
  const page = await api.listRuns({ status: 'waitingForApproval', limit: 100 }, signal);
  const entries: QueueEntry[] = [];
  for (const run of page.items) {
    const pending = await api.pending(run.id, signal);
    for (const request of pending) if (request.kind === 'approval') entries.push(fromPending(run, request));
  }
  entries.sort((a, b) => (a.expiresAt ?? '').localeCompare(b.expiresAt ?? ''));
  return { source: 'runs', entries };
}

export function ApprovalsPage() {
  const api = useApi();
  const queue = useAsync((signal) => loadQueue(api, signal), [api]);

  return (
    <div className="stack">
      <Panel
        title="Waiting for a decision"
        description="Tool calls that wait for approval in your tenant, soonest to expire first. Open one to see the call in full and decide it."
        actions={
          <button type="button" className="button" onClick={queue.reload} disabled={queue.loading}>
            Refresh
          </button>
        }
      >
        {queue.loading && !queue.data && <Loading />}
        <ErrorMessage error={queue.error} title="The approvals could not be read" />
        {queue.data && queue.data.source === 'runs' && (
          <p className="muted small">The run host keeps no queue of its own, so these are read from the runs that wait for approval.</p>
        )}
        {queue.data && queue.data.entries.length === 0 && <p className="empty">Nothing waits for approval.</p>}
        {queue.data && queue.data.entries.length > 0 && (
          <div className="table-wrap">
            <table className="data-table">
              <caption className="visually-hidden">Approvals that wait for a decision</caption>
              <thead>
                <tr>
                  <th scope="col">Tool</th>
                  <th scope="col">Agent and run</th>
                  <th scope="col">For</th>
                  <th scope="col">Who may decide</th>
                  <th scope="col">Approvals</th>
                  <th scope="col">Expiry</th>
                </tr>
              </thead>
              <tbody>
                {queue.data.entries.map((entry) => (
                  <tr key={`${entry.run}|${entry.requestId}`}>
                    <td>
                      <Link to={approvalHref(entry.run, entry.requestId)} aria-label={`Review ${entry.tool ?? entry.subject ?? 'the call'} of run ${entry.run}`}>
                        <code>{entry.tool ?? entry.subject ?? entry.requestId}</code>
                      </Link>
                      {entry.reason && <div className="muted small">{entry.reason}</div>}
                    </td>
                    <td>
                      {entry.agent ?? '—'}
                      <div className="small">
                        <Link to={runHref(entry.run)}>
                          <code>{entry.run}</code>
                        </Link>
                      </div>
                    </td>
                    <td>{entry.requestedFor ?? '—'}</td>
                    <td>
                      {entry.assignees.join(', ') || '—'}
                      {entry.escalated && (
                        <>
                          {' '}
                          <Badge tone="warn">escalated</Badge>
                        </>
                      )}
                    </td>
                    <td>
                      {entry.approvals !== undefined ? `${entry.approvals} of ${entry.requiredApprovers}` : `${entry.requiredApprovers} needed`}
                    </td>
                    <td>
                      <Expiry at={entry.expiresAt} label="" />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Panel>
    </div>
  );
}
