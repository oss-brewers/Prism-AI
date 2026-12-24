import { Button, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import { agentDraftSource, agentKeys, useAgent } from '@/api/agents';
import { useSessionStore } from '@/api/client';
import { CanvasEditor } from '@/canvas/CanvasEditor';
import { useCanvas } from '@/canvas/canvasStore';

import { DebugNodeDialog } from './DebugNodeDialog';
import { EmbedDialog } from './EmbedDialog';
import { RunPanel } from './RunPanel';
import { idleRun, type RunState } from '@/lib/runState';
import { TracePanel } from './TracePanel';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
});

/** The trace of the test run beside the canvas, and the debugging of the node in focus. */
function TraceTab({ agentId, run }: { readonly agentId: string; readonly run: RunState }) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const focused = useCanvas((state) => state.focusedId);
  const [debugging, setDebugging] = useState<string | null>(null);
  return (
    <section className={styles.stack}>
      <Button
        disabled={focused === null}
        onClick={() => {
          setDebugging(focused);
        }}
      >
        {focused === null ? t('debug.chooseNode') : t('debug.open', { node: focused })}
      </Button>
      <TracePanel events={run.events} />
      <DebugNodeDialog
        agentId={agentId}
        nodeId={debugging}
        onClose={() => {
          setDebugging(null);
        }}
      />
    </section>
  );
}

/** The canvas of an agent (FR-AGT-001, 003, 004, 040, 041): its draft, a test run with its trace, and its triggers. */
export function AgentEditorPage() {
  const { t } = useTranslation('canvas');
  const { t: tAgents } = useTranslation('agents');
  const { agentId = '' } = useParams();
  const workspace = useSessionStore((state) => state.workspace);
  const agent = useAgent(agentId);
  const source = useMemo(() => agentDraftSource(agentId), [agentId]);
  const [run, setRun] = useState<RunState>(idleRun);
  const [embedding, setEmbedding] = useState(false);
  if (agent.isError) {
    return <Text role="alert">{t('editor.notFound')}</Text>;
  }

  if (!agent.data) {
    return <Spinner label={t('editor.loading')} />;
  }

  return (
    <>
      <CanvasEditor
        source={source}
        title={agent.data.name}
        queryKey={agentKeys.agent(workspace, agentId)}
        extensions={{
          panels: [
            { value: 'run', label: tAgents('run.tab'), render: () => <RunPanel agentId={agentId} onState={setRun} /> },
            { value: 'trace', label: tAgents('trace.tab'), render: () => <TraceTab agentId={agentId} run={run} /> },
          ],
          actions: (
            <>
              <Link to={`/agents/${agentId}/runs`}>{tAgents('editor.runs')}</Link>
              <Link to={`/agents/${agentId}/triggers`}>{tAgents('editor.triggers')}</Link>
              <Button
                onClick={() => {
                  setEmbedding(true);
                }}
              >
                {tAgents('editor.embed')}
              </Button>
            </>
          ),
        }}
      />
      <EmbedDialog
        agentId={agentId}
        open={embedding}
        onClose={() => {
          setEmbedding(false);
        }}
      />
    </>
  );
}
