import { Button, Field, Spinner, Text, Textarea, Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useQuery } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams, useSearchParams } from 'react-router';

import { messageOf } from '@/api/hooks';
import { readPublicAgent, streamPublicRun, type PublicRunRequest } from '@/api/publicAgent';
import { SchemaForm } from '@/components/SchemaForm';
import { beginFormSchema, inputsOf } from '@/lib/beginForm';
import { applyRunEvent, idleRun, type RunState } from '@/lib/runState';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
    minHeight: '100vh',
    boxSizing: 'border-box',
  },
  answer: { whiteSpace: 'pre-wrap' },
});

/**
 * The public page of an agent (FR-AGT-053): what a widget frames and a share link opens. The embed token in the address
 * opens it; a visitor sends a message, or the form the agent exposes, follows the answer as it streams and answers
 * the questions the run asks.
 */
export function PublicAgentPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const { agentId = '' } = useParams();
  const [search] = useSearchParams();
  const token = search.get('token') ?? '';
  const agent = useQuery({
    queryKey: ['public-agent', agentId, token],
    queryFn: () => readPublicAgent(agentId, token),
    retry: false,
    enabled: token.length > 0,
  });
  const [state, setState] = useState<RunState>(idleRun);
  const [message, setMessage] = useState('');
  const [reply, setReply] = useState('');
  const controller = useRef<AbortController | null>(null);

  if (token.length === 0 || agent.isError) {
    return (
      <main className={styles.page}>
        <Text role="alert">{t('public.unavailable')}</Text>
      </main>
    );
  }

  if (!agent.data) {
    return (
      <main className={styles.page}>
        <Spinner label={t('public.loading')} />
      </main>
    );
  }

  const follow = async (request: PublicRunRequest) => {
    const abort = new AbortController();
    controller.current = abort;
    setState((current) =>
      request.kind === 'start'
        ? { ...idleRun, status: 'running', session: current.session }
        : { ...current, status: 'running', pending: undefined },
    );
    try {
      for await (const event of streamPublicRun(agentId, token, request, abort.signal)) {
        setState((current) => applyRunEvent(current, event));
      }
    } catch (error) {
      setState((current) => ({ ...current, status: 'failed', error: messageOf(error) }));
    }
  };

  const inputs = inputsOf({ inputs: agent.data.inputs });
  const busy = state.status === 'running';
  const pending = state.pending;
  return (
    <main className={styles.page}>
      <Title2 as="h1">{agent.data.name}</Title2>
      {agent.data.description ? <Text>{agent.data.description}</Text> : null}
      {inputs.length > 0 ? (
        <SchemaForm
          schema={beginFormSchema(inputs)}
          submitLabel={t('public.send')}
          busy={busy}
          onSubmit={(values) => {
            void follow({ kind: 'start', inputs: values, ...(state.session ? { session: state.session } : {}) });
          }}
        />
      ) : (
        <>
          <Field label={t('public.message')}>
            <Textarea
              value={message}
              onChange={(_, data) => {
                setMessage(data.value);
              }}
            />
          </Field>
          <div>
            <Button
              appearance="primary"
              disabled={busy || message.trim().length === 0}
              onClick={() => {
                void follow({
                  kind: 'start',
                  query: message.trim(),
                  ...(state.session ? { session: state.session } : {}),
                });
                setMessage('');
              }}
            >
              {t('public.send')}
            </Button>
          </div>
        </>
      )}
      {busy ? <Spinner size="tiny" label={t('public.thinking')} /> : null}
      {state.content.length > 0 ? (
        <Text className={styles.answer} aria-live="polite">
          {state.content}
        </Text>
      ) : null}
      {state.status === 'failed' ? <Text role="alert">{t('public.failed')}</Text> : null}
      {pending?.kind === 'input' ? (
        <section aria-label={t('run.input')}>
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
      {pending?.kind === 'approval' ? <Text>{t('public.waiting')}</Text> : null}
    </main>
  );
}
