import { Badge, Button, Field, Text, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { cancelRun, streamRun, type RunRequest, type RunStreamer } from '@/api/agentRuns';
import { messageOf } from '@/api/hooks';
import { useCanvas, useCanvasStoreApi } from '@/canvas/canvasStore';
import { SchemaForm } from '@/components/SchemaForm';
import { beginFormSchema, inputsOf } from '@/lib/beginForm';

import { applyRunEvent, idleRun, type RunState } from '@/lib/runState';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  answer: {
    whiteSpace: 'pre-wrap',
    padding: tokens.spacingHorizontalS,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  code: { fontFamily: tokens.fontFamilyMonospace, whiteSpace: 'pre-wrap', fontSize: tokens.fontSizeBase200 },
});

type Json = Record<string, unknown>;

interface RunPanelProps {
  readonly agentId: string;
  /** Follows a run; a test gives a scripted stream. */
  readonly streamer?: RunStreamer;
  /** Stops a run; a test records it. */
  readonly canceller?: (agent: string, run: string) => Promise<void>;
  /** Hears each change of the run, for the trace beside it. */
  readonly onState?: (state: RunState) => void;
}

/**
 * Runs the draft of an agent as a test (FR-AGT-040): Begin's message box or form; the answer as it streams; the
 * questions the run asks a person, as text or a form, and the tools it would call, to approve or reject; and stop. The
 * nodes' states go to the canvas, which shows them on the cards.
 */
export function RunPanel({ agentId, streamer = streamRun, canceller = cancelRun, onState }: RunPanelProps) {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const store = useCanvasStoreApi();
  const begin = useCanvas((state) => state.nodes.find((node) => node.data.nodeType === 'begin')?.data.config);
  const [state, setState] = useState<RunState>(idleRun);
  const [message, setMessage] = useState('');
  const [reply, setReply] = useState('');
  const [reason, setReason] = useState('');
  const controller = useRef<AbortController | null>(null);
  const mode = typeof begin?.mode === 'string' ? begin.mode : 'conversational';
  const inputs = inputsOf(begin);

  useEffect(() => {
    store.getState().setRunStates(state.nodes);
    onState?.(state);
  }, [onState, state, store]);

  const follow = async (request: RunRequest) => {
    const abort = new AbortController();
    controller.current = abort;
    setState((current) =>
      request.kind === 'start'
        ? { ...idleRun, status: 'running', session: current.session }
        : { ...current, status: 'running', pending: undefined },
    );
    try {
      for await (const event of streamer(agentId, request, abort.signal)) {
        setState((current) => applyRunEvent(current, event));
      }
    } catch (error) {
      if (!abort.signal.aborted) {
        setState((current) => ({ ...current, status: 'failed', error: messageOf(error) }));
      }
    }
  };

  const start = (body: { query?: string; inputs?: Json }) => {
    void follow({
      kind: 'start',
      body: { ...body, mode: 'test', stream: true, ...(state.session ? { session: state.session } : {}) },
    });
  };

  const stop = async () => {
    controller.current?.abort();
    if (state.run) {
      await canceller(agentId, state.run);
    }

    setState((current) => ({ ...current, status: 'cancelled', pending: undefined }));
  };

  const busy = state.status === 'running' || state.status === 'waiting';
  const pending = state.pending;
  return (
    <section className={styles.panel} aria-label={t('run.title')}>
      {mode === 'conversational' && typeof begin?.greeting === 'string' && begin.greeting.length > 0 ? (
        <Text>{begin.greeting}</Text>
      ) : null}
      {mode === 'conversational' ? (
        <>
          <Field label={t('run.message')}>
            <Textarea
              value={message}
              onChange={(_, data) => {
                setMessage(data.value);
              }}
            />
          </Field>
          <div className={styles.row}>
            <Button
              appearance="primary"
              disabled={busy || message.trim().length === 0}
              onClick={() => {
                start({ query: message.trim() });
                setMessage('');
              }}
            >
              {t('run.start')}
            </Button>
          </div>
        </>
      ) : (
        <SchemaForm
          schema={beginFormSchema(inputs)}
          submitLabel={t('run.start')}
          busy={busy}
          onSubmit={(values) => {
            start({ inputs: values });
          }}
        />
      )}
      {state.status === 'idle' ? null : (
        <div className={styles.row}>
          <Badge
            color={state.status === 'failed' ? 'danger' : state.status === 'succeeded' ? 'success' : 'informative'}
          >
            {t(`run.status.${state.status}`)}
          </Badge>
          {busy ? <Button onClick={() => void stop()}>{t('run.stop')}</Button> : null}
        </div>
      )}
      {state.content.length > 0 ? (
        <Text className={styles.answer} aria-live="polite">
          {state.content}
        </Text>
      ) : null}
      {state.error ? <Text role="alert">{state.error}</Text> : null}
      {pending?.kind === 'input' ? (
        <section className={styles.panel} aria-label={t('run.input')}>
          <Text weight="semibold">{pending.prompt ?? t('run.inputAsked')}</Text>
          {pending.schema ? (
            <SchemaForm
              schema={pending.schema}
              submitLabel={t('run.reply')}
              onSubmit={(values) => {
                void follow({ kind: 'respond', run: state.run ?? '', requestId: pending.requestId, payload: values });
              }}
            />
          ) : (
            <>
              <Field label={t('run.answer')}>
                <Textarea
                  value={reply}
                  onChange={(_, data) => {
                    setReply(data.value);
                  }}
                />
              </Field>
              <Button
                appearance="primary"
                disabled={reply.trim().length === 0}
                onClick={() => {
                  void follow({
                    kind: 'respond',
                    run: state.run ?? '',
                    requestId: pending.requestId,
                    payload: reply.trim(),
                  });
                  setReply('');
                }}
              >
                {t('run.reply')}
              </Button>
            </>
          )}
        </section>
      ) : null}
      {pending?.kind === 'approval' ? (
        <section className={styles.panel} aria-label={t('run.approval')}>
          <Text weight="semibold">{t('run.approvalAsked')}</Text>
          {(pending.tools ?? []).map((tool, index) => (
            <div key={`${tool.name}-${String(index)}`}>
              <Text weight="semibold">{tool.name}</Text>
              <pre className={styles.code}>{JSON.stringify(tool.arguments, null, 2)}</pre>
            </div>
          ))}
          <Field label={t('run.reason')}>
            <Textarea
              value={reason}
              onChange={(_, data) => {
                setReason(data.value);
              }}
            />
          </Field>
          <div className={styles.row}>
            <Button
              appearance="primary"
              onClick={() => {
                void follow({
                  kind: 'approve',
                  run: state.run ?? '',
                  requestId: pending.requestId,
                  approved: true,
                  ...(reason ? { reason } : {}),
                });
                setReason('');
              }}
            >
              {t('run.approve')}
            </Button>
            <Button
              onClick={() => {
                void follow({
                  kind: 'approve',
                  run: state.run ?? '',
                  requestId: pending.requestId,
                  approved: false,
                  ...(reason ? { reason } : {}),
                });
                setReason('');
              }}
            >
              {t('run.reject')}
            </Button>
          </div>
        </section>
      ) : null}
    </section>
  );
}
