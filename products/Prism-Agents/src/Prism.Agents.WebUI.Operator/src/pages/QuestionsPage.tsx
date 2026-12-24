import type { AgentsApi } from '../api/agents';
import type { PendingRequest, RunRecord } from '../api/types';
import { useApi } from '../auth';
import { AnswerForm } from '../components/AnswerForm';
import { ErrorMessage, Loading, Panel, useAsync } from '../components/common';
import { Link, runHref } from '../router';

interface Question {
  run: RunRecord;
  request: PendingRequest;
}

/** The questions the runs of the caller's tenant wait on: each run that waits for input, and what it asks. */
async function loadQuestions(api: AgentsApi, signal: AbortSignal): Promise<Question[]> {
  const page = await api.listRuns({ status: 'waitingForInput', limit: 100 }, signal);
  const questions: Question[] = [];
  for (const run of page.items) {
    for (const request of await api.pending(run.id, signal)) if (request.kind === 'input') questions.push({ run, request });
  }
  return questions;
}

export function QuestionsPage() {
  const api = useApi();
  const questions = useAsync((signal) => loadQuestions(api, signal), [api]);

  return (
    <div className="stack">
      <Panel
        title="Waiting for an answer"
        description="Questions agents asked the user they act for. Answering one needs the permission runs.answer, unless you are that user."
        actions={
          <button type="button" className="button" onClick={questions.reload} disabled={questions.loading}>
            Refresh
          </button>
        }
      >
        {questions.loading && !questions.data && <Loading />}
        <ErrorMessage error={questions.error} title="The questions could not be read" />
        {questions.data && questions.data.length === 0 && <p className="empty">No run waits for an answer.</p>}
      </Panel>
      {questions.data?.map(({ run, request }) => (
        <section key={`${run.id}|${request.requestId}`} className="panel" aria-label={`Question of run ${run.id}`}>
          <p className="muted small">
            {run.activeAgent ?? run.agentName} · run{' '}
            <Link to={runHref(run.id)}>
              <code>{run.id}</code>
            </Link>
            {run.user && <> · for {run.user}</>}
          </p>
          <AnswerForm run={run.id} request={request.requestId} question={request.question} schema={request.answerSchema} expiresAt={request.expiresAt} />
        </section>
      ))}
    </div>
  );
}
