import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import { streamPlaygroundChat, usePlaygroundEmbed, type InstanceModel, type PlaygroundUsage } from '@/api/models';
import { ErrorState } from '@/components';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  answer: { whiteSpace: 'pre-wrap' },
  values: { fontFamily: tokens.fontFamilyMonospace },
});

function seconds(usage: PlaygroundUsage): string {
  return (Number(usage.durationMilliseconds) / 1000).toFixed(1);
}

/**
 * The playground (FR-MOD-018): a test prompt to a chat model, its answer shown as it arrives, or texts to an embedding
 * model, with what the call used. The call is metered like any other.
 */
export function ModelPlaygroundDialog({
  model,
  onClose,
}: {
  readonly model: InstanceModel;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('models');
  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{t('playground.title', { name: model.name })}</DialogTitle>
          <DialogContent>
            {model.capabilities.includes('chat') ? (
              <ChatPlayground reference={model.reference} />
            ) : (
              <EmbedPlayground reference={model.reference} />
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>{t('playground.close')}</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function ChatPlayground({ reference }: { readonly reference: string }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const [prompt, setPrompt] = useState('');
  const [answer, setAnswer] = useState('');
  const [reasoning, setReasoning] = useState('');
  const [usage, setUsage] = useState<PlaygroundUsage | undefined>();
  const [failure, setFailure] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const abort = useRef<AbortController | undefined>(undefined);
  // A dialog closed while the answer streams stops it, as a generation stops when its client goes.
  useEffect(() => () => abort.current?.abort(), []);

  const send = async (event: SubmitEvent) => {
    event.preventDefault();
    abort.current?.abort();
    const controller = new AbortController();
    abort.current = controller;
    setAnswer('');
    setReasoning('');
    setUsage(undefined);
    setFailure(undefined);
    setBusy(true);
    try {
      for await (const { event: name, data } of streamPlaygroundChat({ model: reference, prompt }, controller.signal)) {
        if (name === 'content.delta') {
          setAnswer((current) => current + (data.text ?? ''));
        } else if (name === 'reasoning.delta') {
          setReasoning((current) => current + (data.text ?? ''));
        } else if (name === 'usage' && data.usage) {
          setUsage(data.usage);
        } else if (name === 'error') {
          setFailure(data.detail ?? data.code ?? '');
        }
      }
    } catch (error) {
      if (!controller.signal.aborted) {
        setFailure(messageOf(error));
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className={styles.form} onSubmit={(event) => void send(event)} noValidate>
      <Field label={t('playground.prompt')} required>
        <Textarea
          value={prompt}
          onChange={(_, data) => {
            setPrompt(data.value);
          }}
        />
      </Field>
      <div>
        <Button type="submit" appearance="primary" disabled={busy || prompt.trim().length === 0}>
          {t('playground.send')}
        </Button>
      </div>
      {failure ? <ErrorState title={t('playground.failed')} message={failure} /> : null}
      <section aria-live="polite" aria-label={t('playground.answer')}>
        {reasoning ? (
          <Text block italic>
            {t('playground.reasoning')}: {reasoning}
          </Text>
        ) : null}
        <Text block className={styles.answer}>
          {answer}
        </Text>
        {usage ? (
          <Text block size={200}>
            {t('playground.usage', { input: usage.inputTokens, output: usage.outputTokens, seconds: seconds(usage) })}
          </Text>
        ) : null}
      </section>
    </form>
  );
}

function EmbedPlayground({ reference }: { readonly reference: string }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const embed = usePlaygroundEmbed();
  const [texts, setTexts] = useState('');
  const inputs = texts
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
  const result = embed.data;
  return (
    <form
      className={styles.form}
      onSubmit={(event) => {
        event.preventDefault();
        embed.mutate({ model: reference, inputs });
      }}
      noValidate
    >
      <Field label={t('playground.texts')} required>
        <Textarea
          value={texts}
          onChange={(_, data) => {
            setTexts(data.value);
          }}
        />
      </Field>
      <div>
        <Button type="submit" appearance="primary" disabled={embed.isPending || inputs.length === 0}>
          {t('playground.embed')}
        </Button>
      </div>
      {embed.error ? <ErrorState title={t('playground.failed')} message={messageOf(embed.error)} /> : null}
      <section aria-live="polite" aria-label={t('playground.answer')}>
        {result ? (
          <>
            <Text block>
              {t('playground.vectors', { count: result.vectors.length, dimensions: result.dimensions })}
            </Text>
            {result.vectors.map((vector, index) => (
              <Text block key={index} className={styles.values}>
                {t('playground.firstValues', {
                  text: inputs[index] ?? '',
                  values: vector
                    .slice(0, 4)
                    .map((value) => Number(value).toFixed(4))
                    .join(', '),
                })}
              </Text>
            ))}
            <Text block size={200}>
              {t('playground.usage', { input: result.usage.inputTokens, output: 0, seconds: seconds(result.usage) })}
            </Text>
          </>
        ) : null}
      </section>
    </form>
  );
}
