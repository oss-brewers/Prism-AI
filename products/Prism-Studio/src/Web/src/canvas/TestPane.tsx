// The test pane (design 12, section 6.4; L10, section 14): a conversation with the saved draft, or for a flow a form of its inputs; the
// answer streams in; tool calls, approvals and questions show where they happen; and the timeline lists the run's events, each node's
// choosing its node on the canvas. The draft is read-only while its test runs (the editor derives that from the run's state).
import { CheckmarkRegular, DismissRegular, PersonClockRegular, PlayRegular, SendRegular, StopRegular, WrenchRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ServerEvent } from '@/api/sse';
import type { TextKey } from '@/i18n/i18n';
import { announce } from '@/lib/announce';
import { formatCurrency, formatDuration } from '@/lib/format';
import { isActive, totalCost, type PendingRequest, type RunEvent, type RunState } from '@/lib/runState';
import { Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Spinner, Text, Textarea, tokens } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';
import type { CanvasKind } from './document';
import type { DesignService } from './services';
import { useCanvas, useCanvasStore } from './store';
import type { RunStream } from '@/lib/useRunStream';

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateColumns: 'minmax(0, 3fr) minmax(0, 2fr)', gap: tokens.spacingHorizontalL, padding: tokens.spacingHorizontalM, minHeight: 0 },
  column: { display: 'grid', alignContent: 'start', gap: tokens.spacingVerticalS, minWidth: 0 },
  turns: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  user: { justifySelf: 'end', maxWidth: '85%', padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`, borderRadius: tokens.borderRadiusLarge, backgroundColor: tokens.colorBrandBackground2 },
  answer: { maxWidth: '95%', whiteSpace: 'pre-wrap' },
  tools: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  tool: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, color: tokens.colorNeutralForeground2 },
  card: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalM },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', alignItems: 'end' },
  composer: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  grow: { flexGrow: 1 },
  timeline: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: '2px', fontSize: tokens.fontSizeBase200 },
  event: { display: 'flex', gap: tokens.spacingHorizontalS, justifyContent: 'space-between' },
  muted: { color: tokens.colorNeutralForeground3 },
});

interface Turn { role: 'user' | 'assistant'; text: string }

const eventKeys = {
  'run.started': 'runStarted', 'run.resumed': 'runResumed', 'node.started': 'nodeStarted', 'node.completed': 'nodeCompleted', 'node.failed': 'nodeFailed',
  'tool.started': 'toolStarted', 'tool.completed': 'toolCompleted', 'retrieval.completed': 'retrievalCompleted', 'agent.delegated': 'agentDelegated',
  'agent.returned': 'agentReturned', 'agent.handoff': 'agentHandoff', 'guardrail.verdict': 'guardrailVerdict', 'approval.requested': 'approvalRequested',
  'approval.decided': 'approvalDecided', 'input.requested': 'inputRequested', 'input.received': 'inputReceived', 'attachment': 'attachment',
  'usage': 'usage', 'citations': 'citations', 'message.snapshot': 'messageSnapshot', 'message.completed': 'messageCompleted',
  'run.suspended': 'runSuspended', 'run.completed': 'runCompleted', 'run.failed': 'runFailed', 'run.cancelled': 'runCancelled',
  'events.dropped': 'eventsDropped', 'warning': 'warning',
} as const;

type EventKey = (typeof eventKeys)[keyof typeof eventKeys];

/** The run's events in order; a node's event selects its node on the canvas. */
export function Timeline({ state }: { state: RunState }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const store = useCanvasStore();
  const nameOf = (id: string) => state.nodes[id]?.name ?? store.getState().nodes.find((n) => n.id === id)?.data.node.name ?? id;
  if (state.events.length === 0) return <Text className={styles.muted}>{t('test.timeline.empty')}</Text>;
  const label = (e: ServerEvent<RunEvent>) => {
    const k: EventKey | undefined = (eventKeys as Record<string, EventKey>)[e.event];
    const node = typeof e.data.nodeId === 'string' ? nameOf(e.data.nodeId) : '';
    const name = typeof e.data.name === 'string' ? e.data.name : typeof e.data.title === 'string' ? e.data.title : '';
    return k ? t(`test.event.${k}` as TextKey, { node, name }) : e.event;
  };
  return (
    <ol className={styles.timeline} aria-label={t('test.timeline.title')}>
      {state.events.map((e, i) => {
        const nodeId = typeof e.data.nodeId === 'string' ? e.data.nodeId : undefined;
        const ms = typeof e.data.durationMs === 'number' ? formatDuration(e.data.durationMs) : '';
        return (
          <li key={`${e.id ?? 'e'}-${i}`} className={styles.event}>
            {nodeId ? (
              <Button appearance="transparent" size="small" onClick={() => { const s = store.getState(); s.select([nodeId]); s.focus(nodeId); s.openConfig(nodeId); }}>{label(e)}</Button>
            ) : <span>{label(e)}</span>}
            <span className={styles.muted}>{ms}</span>
          </li>
        );
      })}
    </ol>
  );
}

function RequestCard({ request, service }: { request: PendingRequest; service: DesignService }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [busy, setBusy] = useState<'approve' | 'reject' | null>(null);
  const [error, setError] = useState<unknown>(null);
  if (request.kind === 'input') {
    return (
      <Card className={styles.card} role="group" aria-label={t('test.input.title')}>
        <Text weight="semibold"><PersonClockRegular aria-hidden /> {t('test.input.title')}</Text>
        <Text>{request.prompt}</Text>
        <Caption1>{t('test.input.inInbox')}</Caption1>
      </Card>
    );
  }
  const decide = async (decision: 'approve' | 'reject') => {
    setBusy(decision);
    setError(null);
    try {
      await service.decide(request.inboxId, decision);
      announce(t(decision === 'approve' ? 'test.approval.approved' : 'test.approval.rejected'));
    } catch (e) {
      setError(e);
    } finally {
      setBusy(null);
    }
  };
  return (
    <Card className={styles.card} role="group" aria-label={t('test.approval.title')}>
      <Text weight="semibold"><PersonClockRegular aria-hidden /> {t('test.approval.title')}</Text>
      <Text>{request.title}</Text>
      {request.details && <Caption1>{request.details}</Caption1>}
      {request.canDecide ? (
        <div className={styles.actions}>
          <Button appearance="primary" icon={<CheckmarkRegular />} disabled={busy !== null} onClick={() => void decide('approve')}>{t('test.approval.approve')}</Button>
          <Button icon={<DismissRegular />} disabled={busy !== null} onClick={() => void decide('reject')}>{t('test.approval.reject')}</Button>
        </div>
      ) : <Caption1>{t('test.approval.waitingFor', { people: request.assignees.join(', ') })}</Caption1>}
      {error !== null && <ErrorState error={error} compact />}
    </Card>
  );
}

export interface TestPaneProps {
  service: DesignService;
  kind: CanvasKind;
  run: RunStream;
  /** Saves what is unsaved and gives the hash of the draft to test. */
  prepare: () => Promise<string>;
}

export function TestPane({ service, kind, run, prepare }: TestPaneProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [turns, setTurns] = useState<Turn[]>([]);
  const [text, setText] = useState('');
  const [fields, setFields] = useState<Record<string, string>>({});
  const [lastAnswer, setLastAnswer] = useState<string | undefined>(undefined);
  const variables = useCanvas((s) => s.base.variables?.conversation);
  const { state } = run;
  const active = isActive(state);
  const flow = kind === 'flow';

  // A finished answer joins the conversation once.
  if (!active && state.status !== 'idle' && state.content !== '' && lastAnswer !== `${state.runId}:${state.content}`) {
    setLastAnswer(`${state.runId}:${state.content}`);
    setTurns((ts) => [...ts, { role: 'assistant', text: state.content }]);
  }

  const send = async () => {
    const message = text.trim();
    if (!flow && message === '') return;
    const input = { text: message, ...(flow ? { fields } : {}) };
    setTurns((ts) => (message ? [...ts, { role: 'user', text: message }] : ts));
    setText('');
    const draftHash = await prepare();
    run.start(service.run({ draftHash, input }));
    announce(t('test.started'));
  };

  const cost = totalCost(state);
  return (
    <div className={styles.root}>
      <section className={styles.column} aria-label={t('test.conversation')}>
        {flow && (variables ?? []).map((v) => (
          <Field key={v.key} label={v.key}>
            <Input value={fields[v.key] ?? ''} disabled={active} onChange={(_, d) => setFields((f) => ({ ...f, [v.key]: d.value }))} />
          </Field>
        ))}
        <ol className={styles.turns}>
          {turns.map((turn, i) => (
            <li key={i} className={turn.role === 'user' ? styles.user : styles.answer}>
              <Text>{turn.text}</Text>
            </li>
          ))}
          {active && state.content !== '' && <li className={styles.answer} aria-live="off"><Text>{state.content}</Text></li>}
        </ol>
        {state.tools.length > 0 && (
          <ul className={styles.tools} aria-label={t('test.tools')}>
            {state.tools.map((call) => (
              <li key={call.toolCallId} className={styles.tool}>
                <WrenchRegular aria-hidden />
                <Text size={200}>{t(`test.tool.${call.status}`, { name: call.name })}{call.durationMs !== undefined ? ` · ${formatDuration(call.durationMs)}` : ''}</Text>
              </li>
            ))}
          </ul>
        )}
        {state.pending.map((request) => <RequestCard key={request.requestId} request={request} service={service} />)}
        {state.status === 'waiting' && state.pending.length === 0 && <MessageBar intent="info"><MessageBarBody>{t('test.parked')}</MessageBarBody></MessageBar>}
        {state.error && (
          <MessageBar intent="error"><MessageBarBody>{state.error.message || t('test.failed')}</MessageBarBody></MessageBar>
        )}
        <div className={styles.composer}>
          <Field label={flow ? t('test.flowMessage') : t('test.message')} className={styles.grow}>
            <Textarea value={text} resize="vertical" disabled={active}
              onChange={(_, d) => setText(d.value)}
              onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void send(); } }} />
          </Field>
          {active ? (
            <Button icon={<StopRegular />} onClick={run.stop}>{t('test.stop')}</Button>
          ) : (
            <Button appearance="primary" icon={flow ? <PlayRegular /> : <SendRegular />} disabled={!flow && text.trim() === ''} onClick={() => void send()}>
              {flow ? t('test.runFlow') : t('test.send')}
            </Button>
          )}
        </div>
      </section>
      <section className={styles.column} aria-label={t('test.timeline.title')}>
        <Text weight="semibold">
          {active && <Spinner size="extra-tiny" as="span" />} {t(`test.status.${state.status}`)}
          {cost !== undefined && ` · ${formatCurrency(cost, state.usage?.currency ?? 'GBP')}`}
        </Text>
        <Timeline state={state} />
      </section>
    </div>
  );
}
