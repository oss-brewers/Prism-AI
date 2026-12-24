import { useId, useState } from 'react';
import { terminalStatuses, type FileRecord, type RunRecord } from '../api/types';
import { useApi } from '../auth';
import { AnswerForm } from '../components/AnswerForm';
import { ErrorMessage, Expiry, Facts, Loading, MoreButton, Panel, RunStatusBadge, useAsync } from '../components/common';
import { EventStream } from '../components/EventStream';
import { formatBytes, formatCost, formatDateTime, formatDuration, formatInteger, saveBlob, words } from '../format';
import { approvalHref, Link } from '../router';

/** A run of the caller's tenant: its record, what it waits for, its live events, its result and files, and cancel, suspend and resume. */
export function RunPage({ run }: { run: string }) {
  const api = useApi();
  const record = useAsync((signal) => api.getRun(run, signal), [api, run]);

  if (record.loading && !record.data) return <Loading />;
  if (!record.data) {
    return (
      <div className="stack">
        <ErrorMessage error={record.error} title="The run could not be read" />
        <p>
          <Link to="/runs">Back to the runs</Link>
        </p>
      </div>
    );
  }

  const r = record.data;
  const ended = terminalStatuses.includes(r.status);
  return (
    <div className="stack">
      <p>
        <Link to="/runs">← All runs</Link>
      </p>
      <Panel
        title="The run"
        actions={
          <>
            <RunStatusBadge status={r.status} />
            <button type="button" className="button button-quiet" onClick={record.reload}>
              Refresh
            </button>
          </>
        }
      >
        <Facts
          items={[
            ['Run', <code key="id">{r.id}</code>],
            ['Agent', `${r.activeAgent ?? r.agentName} (version ${r.agentVersion})${r.activeAgent && r.activeAgent !== r.agentName ? `, started as ${r.agentName}` : ''}`],
            ['Session', <code key="s">{r.session}</code>],
            ['Acting for', r.user ?? 'no user'],
            ['Parent run', r.parentRun ? <code key="p">{r.parentRun}</code> : 'none (a root run)'],
            ['Created', formatDateTime(r.createdAt)],
            ['Status since', formatDateTime(r.statusAt)],
            ['Steps', formatInteger(r.stepCount ?? 0)],
            ['Tokens', `${formatInteger(r.inputTokens ?? 0)} in, ${formatInteger(r.outputTokens ?? 0)} out`],
            ['Cost', formatCost(r.cost, r.currency)],
            ['Running time', formatDuration(r.activeTime)],
            ['Ended', r.finishedAt ? `${formatDateTime(r.finishedAt)} (${words(r.endReason)})` : 'not yet'],
          ]}
        />
        {r.dryRun && <p className="notice notice-warn">A dry run: tools with side effects were not executed.</p>}
        {r.error && <ErrorMessage error={new Error(`${r.error.code}: ${r.error.message}`)} title="The run's error" />}
      </Panel>

      {!ended && <Controls run={r} onDone={record.reload} />}
      {(r.status === 'waitingForApproval' || r.status === 'waitingForInput') && <Waiting run={r} onAnswered={record.reload} />}

      <Panel title="Events" description="The run's event stream. It resumes from the last event when the connection drops; leaving the page does not cancel the run.">
        <EventStream run={r.id} follow={!ended} onEnded={record.reload} />
      </Panel>

      {ended && <Result run={r.id} />}
      <Files run={r.id} />
    </div>
  );
}

function Controls({ run, onDone }: { run: RunRecord; onDone: () => void }) {
  const api = useApi();
  const reasonId = useId();
  const [reason, setReason] = useState('');
  const [confirming, setConfirming] = useState(false);
  const [state, setState] = useState<{ busy: boolean; error: unknown; done: string | null }>({ busy: false, error: null, done: null });

  const act = async (label: string, action: () => Promise<void>) => {
    setState({ busy: true, error: null, done: null });
    try {
      await action();
      setConfirming(false);
      setReason('');
      setState({ busy: false, error: null, done: label });
      onDone();
    } catch (error) {
      setState({ busy: false, error, done: null });
    }
  };

  return (
    <Panel title="Control" description="Suspend lets the step in flight finish and starts no other until the run is resumed. Cancel ends the run; it cannot be undone.">
      <div className="field">
        <label htmlFor={reasonId}>Reason, for the record</label>
        <input id={reasonId} value={reason} onChange={(e) => setReason(e.target.value)} />
      </div>
      <div className="button-row">
        {run.status === 'suspended' ? (
          <button type="button" className="button" disabled={state.busy} onClick={() => void act('Resumed.', () => api.resume(run.id, reason))}>
            Resume
          </button>
        ) : (
          <button type="button" className="button" disabled={state.busy} onClick={() => void act('Suspension requested.', () => api.suspend(run.id, reason))}>
            Suspend
          </button>
        )}
        {confirming ? (
          <span className="confirm" role="group" aria-label="Confirm the cancellation">
            <span>Cancel this run?</span>
            <button type="button" className="button button-danger" disabled={state.busy} onClick={() => void act('Cancellation requested.', () => api.cancel(run.id, reason))}>
              Yes, cancel the run
            </button>
            <button type="button" className="button button-quiet" onClick={() => setConfirming(false)}>
              Keep it running
            </button>
          </span>
        ) : (
          <button type="button" className="button button-danger" disabled={state.busy} onClick={() => setConfirming(true)}>
            Cancel the run
          </button>
        )}
      </div>
      {state.done && (
        <p className="notice notice-ok" role="status">
          {state.done}
        </p>
      )}
      <ErrorMessage error={state.error} title="The run did not take it" />
    </Panel>
  );
}

function Waiting({ run, onAnswered }: { run: RunRecord; onAnswered: () => void }) {
  const api = useApi();
  const pending = useAsync((signal) => api.pending(run.id, signal), [api, run.id, run.status]);
  return (
    <Panel title="What the run waits for">
      {pending.loading && !pending.data && <Loading />}
      <ErrorMessage error={pending.error} title="What the run waits for could not be read" />
      {pending.data?.length === 0 && <p className="empty">Nothing, now.</p>}
      {pending.data?.map((p) =>
        p.kind === 'approval' ? (
          <div key={p.requestId} className="pending-item">
            <p>
              The call of <code>{p.tool}</code> waits for approval by {p.approval?.approvers.assignees.join(', ') ?? '—'}. <Expiry at={p.approval?.expiresAt} />
            </p>
            <Link to={approvalHref(run.id, p.requestId)} className="button">
              Review the call
            </Link>
          </div>
        ) : (
          <AnswerForm key={p.requestId} run={run.id} request={p.requestId} question={p.question} schema={p.answerSchema} expiresAt={p.expiresAt} onAnswered={onAnswered} />
        ),
      )}
    </Panel>
  );
}

function Result({ run }: { run: string }) {
  const api = useApi();
  const result = useAsync((signal) => api.getResult(run, signal), [api, run]);
  return (
    <Panel title="Result">
      {result.loading && !result.data && <Loading />}
      <ErrorMessage error={result.error} title="The result could not be read" />
      {result.data && (
        <>
          <Facts
            items={[
              ['Ended', `${words(result.data.status)}: ${words(result.data.endReason)}`],
              ['Steps', formatInteger(result.data.steps ?? 0)],
              ['Model calls', formatInteger(result.data.usage?.modelCalls ?? 0)],
              ['Tokens', `${formatInteger(result.data.usage?.inputTokens ?? 0)} in, ${formatInteger(result.data.usage?.outputTokens ?? 0)} out`],
              ['Estimated cost', formatCost(result.data.estimatedCost, result.data.currency)],
            ]}
          />
          <h3>Output</h3>
          {result.data.output !== undefined ? (
            <div className="output">{result.data.output}</div>
          ) : (
            <p className="muted">No output in the result. Reading a run's output needs the permission runs.read_content.</p>
          )}
          {result.data.error && <ErrorMessage error={new Error(`${result.data.error.code}: ${result.data.error.message}`)} title="Why it did not complete" />}
        </>
      )}
    </Panel>
  );
}

function Files({ run }: { run: string }) {
  const api = useApi();
  const [extra, setExtra] = useState<{ items: FileRecord[]; next: string | null | undefined }>({ items: [], next: undefined });
  const first = useAsync((signal) => api.listFiles(run, null, signal), [api, run]);
  const [download, setDownload] = useState<{ busy: string | null; error: unknown }>({ busy: null, error: null });
  const items = [...(first.data?.items ?? []), ...extra.items];
  const next = extra.next === undefined ? first.data?.nextCursor : extra.next;

  const more = async () => {
    const page = await api.listFiles(run, next ?? null);
    setExtra((e) => ({ items: [...e.items, ...page.items], next: page.nextCursor ?? null }));
  };

  const save = async (file: FileRecord) => {
    setDownload({ busy: file.id, error: null });
    try {
      saveBlob(await api.readFile(run, file.id), file.name);
      setDownload({ busy: null, error: null });
    } catch (error) {
      setDownload({ busy: null, error });
    }
  };

  return (
    <Panel title="Files" description="Files the run received or produced. Reading them needs the permission runs.read_content.">
      {first.loading && !first.data && <Loading />}
      <ErrorMessage error={first.error} title="The files could not be listed" />
      {first.data && items.length === 0 && <p className="empty">The run has no files.</p>}
      {items.length > 0 && (
        <div className="table-wrap">
          <table className="data-table">
            <caption className="visually-hidden">The run's files</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Type</th>
                <th scope="col">From</th>
                <th scope="col" className="num">
                  Size
                </th>
                <th scope="col">
                  <span className="visually-hidden">Download</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((file) => (
                <tr key={file.id}>
                  <td>{file.name}</td>
                  <td>
                    <code>{file.mediaType}</code>
                  </td>
                  <td>{words(file.origin)}</td>
                  <td className="num">{formatBytes(file.sizeBytes)}</td>
                  <td>
                    <button type="button" className="button button-quiet" onClick={() => void save(file)} disabled={download.busy === file.id} aria-label={`Download ${file.name}`}>
                      Download
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <MoreButton cursor={next} loading={false} onMore={() => void more()} />
      <ErrorMessage error={download.error} title="The file could not be downloaded" />
    </Panel>
  );
}
