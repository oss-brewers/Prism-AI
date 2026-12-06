import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Tab,
  TabList,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import {
  playgroundSynthesize,
  playgroundTranscribe,
  streamPlaygroundChat,
  usePlaygroundEmbed,
  usePlaygroundRerank,
  type InstanceModel,
  type PlaygroundUsage,
} from '@/api/models';
import { ErrorState } from '@/components';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  answer: { whiteSpace: 'pre-wrap' },
  values: { fontFamily: tokens.fontFamilyMonospace },
});

function seconds(usage: PlaygroundUsage): string {
  return (Number(usage.durationMilliseconds) / 1000).toFixed(1);
}

function lines(text: string): string[] {
  return text
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
}

/** The kinds of test the playground has, by the capability a model needs for each (FR-MOD-018). */
const kinds = [
  ['chat', 'chat'],
  ['embedding', 'embedding'],
  ['rerank', 'rerank'],
  ['speech-to-text', 'transcription'],
  ['text-to-speech', 'synthesis'],
] as const;

type Kind = (typeof kinds)[number][1];

/** The tests a model can take, by its capabilities. */
export function playgroundKinds(model: Pick<InstanceModel, 'capabilities'>): Kind[] {
  return kinds.filter(([capability]) => model.capabilities.includes(capability)).map(([, kind]) => kind);
}

/**
 * The playground (FR-MOD-018): a test prompt to a chat model, its answer shown as it arrives; texts to an embedding
 * model; documents to rank with a rerank model; a recording to transcribe; or a text to read aloud. Each shows what it
 * returned and what the call used, and is metered like any other.
 */
export function ModelPlaygroundDialog({
  model,
  onClose,
}: {
  readonly model: InstanceModel;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('models');
  const available = playgroundKinds(model);
  const [kind, setKind] = useState<Kind>(available[0] ?? 'chat');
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
            {available.length > 1 ? (
              <TabList
                selectedValue={kind}
                onTabSelect={(_, data) => {
                  setKind(data.value as Kind);
                }}
              >
                {available.map((value) => (
                  <Tab key={value} value={value}>
                    {t(`playground.tabs.${value}`)}
                  </Tab>
                ))}
              </TabList>
            ) : null}
            {kind === 'chat' ? <ChatPlayground reference={model.reference} /> : null}
            {kind === 'embedding' ? <EmbedPlayground reference={model.reference} /> : null}
            {kind === 'rerank' ? <RerankPlayground reference={model.reference} /> : null}
            {kind === 'transcription' ? <TranscriptionPlayground reference={model.reference} /> : null}
            {kind === 'synthesis' ? <SynthesisPlayground reference={model.reference} /> : null}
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
  const inputs = lines(texts);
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

function RerankPlayground({ reference }: { readonly reference: string }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const rerank = usePlaygroundRerank();
  const [query, setQuery] = useState('');
  const [documents, setDocuments] = useState('');
  const inputs = lines(documents);
  const result = rerank.data;
  return (
    <form
      className={styles.form}
      onSubmit={(event) => {
        event.preventDefault();
        rerank.mutate({ model: reference, query, documents: inputs });
      }}
      noValidate
    >
      <Field label={t('playground.query')} required>
        <Input
          value={query}
          onChange={(_, data) => {
            setQuery(data.value);
          }}
        />
      </Field>
      <Field label={t('playground.documents')} required>
        <Textarea
          value={documents}
          onChange={(_, data) => {
            setDocuments(data.value);
          }}
        />
      </Field>
      <div>
        <Button
          type="submit"
          appearance="primary"
          disabled={rerank.isPending || query.trim().length === 0 || inputs.length === 0}
        >
          {t('playground.rank')}
        </Button>
      </div>
      {rerank.error ? <ErrorState title={t('playground.failed')} message={messageOf(rerank.error)} /> : null}
      <section aria-live="polite" aria-label={t('playground.answer')}>
        {result ? (
          <>
            <ol>
              {result.results.map((item) => (
                <li key={String(item.index)}>
                  <Text className={styles.values}>
                    {t('playground.score', { score: Number(item.score).toFixed(3), document: item.document })}
                  </Text>
                </li>
              ))}
            </ol>
            <Text block size={200}>
              {t('playground.took', { seconds: seconds(result.usage) })}
            </Text>
          </>
        ) : null}
      </section>
    </form>
  );
}

/** How long a call took, measured here, as the speech routes answer without it. */
function useTimed() {
  const [took, setTook] = useState<string | undefined>();
  return {
    took,
    async time<T>(call: () => Promise<T>): Promise<T> {
      setTook(undefined);
      const started = performance.now();
      try {
        return await call();
      } finally {
        setTook(((performance.now() - started) / 1000).toFixed(1));
      }
    },
  };
}

function TranscriptionPlayground({ reference }: { readonly reference: string }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const [recording, setRecording] = useState<File | undefined>();
  const [result, setResult] = useState<{ readonly text: string; readonly language?: string | null } | undefined>();
  const [failure, setFailure] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const timing = useTimed();

  const send = async (event: SubmitEvent) => {
    event.preventDefault();
    if (!recording) return;
    setBusy(true);
    setFailure(undefined);
    setResult(undefined);
    try {
      setResult(await timing.time(() => playgroundTranscribe(reference, recording)));
    } catch (error) {
      setFailure(messageOf(error));
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className={styles.form} onSubmit={(event) => void send(event)} noValidate>
      <Field label={t('playground.recording')} required>
        {(field) => (
          <input
            {...field}
            type="file"
            accept="audio/*"
            onChange={(event) => {
              setRecording(event.target.files?.[0]);
            }}
          />
        )}
      </Field>
      <div>
        <Button type="submit" appearance="primary" disabled={busy || !recording}>
          {t('playground.transcribe')}
        </Button>
      </div>
      {failure ? <ErrorState title={t('playground.failed')} message={failure} /> : null}
      <section aria-live="polite" aria-label={t('playground.answer')}>
        {result ? (
          <>
            <Text block className={styles.answer}>
              {result.text}
            </Text>
            {result.language ? <Text block>{t('playground.language', { language: result.language })}</Text> : null}
          </>
        ) : null}
        {result && timing.took ? (
          <Text block size={200}>
            {t('playground.took', { seconds: timing.took })}
          </Text>
        ) : null}
      </section>
    </form>
  );
}

function SynthesisPlayground({ reference }: { readonly reference: string }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const [text, setText] = useState('');
  const [voice, setVoice] = useState('');
  const [audio, setAudio] = useState<{ readonly sound: string; readonly captions: string } | undefined>();
  const [failure, setFailure] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const timing = useTimed();
  // The addresses of the audio and its captions are let go when they are replaced, and when the dialog closes.
  useEffect(
    () => () => {
      if (audio) {
        URL.revokeObjectURL(audio.sound);
        URL.revokeObjectURL(audio.captions);
      }
    },
    [audio],
  );

  const send = async (event: SubmitEvent) => {
    event.preventDefault();
    setBusy(true);
    setFailure(undefined);
    try {
      const spoken = await timing.time(() =>
        playgroundSynthesize({ model: reference, text, ...(voice.trim() ? { voice: voice.trim() } : {}) }),
      );
      // The text read aloud is its own caption, shown for the whole of the audio.
      const captions = new Blob(
        [
          `WEBVTT

00:00.000 --> 99:59:59.000
${text.trim()}
`,
        ],
        { type: 'text/vtt' },
      );
      setAudio({ sound: URL.createObjectURL(spoken), captions: URL.createObjectURL(captions) });
    } catch (error) {
      setFailure(messageOf(error));
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className={styles.form} onSubmit={(event) => void send(event)} noValidate>
      <Field label={t('playground.text')} required>
        <Textarea
          value={text}
          onChange={(_, data) => {
            setText(data.value);
          }}
        />
      </Field>
      <Field label={t('playground.voice')}>
        <Input
          value={voice}
          onChange={(_, data) => {
            setVoice(data.value);
          }}
        />
      </Field>
      <div>
        <Button type="submit" appearance="primary" disabled={busy || text.trim().length === 0}>
          {t('playground.speak')}
        </Button>
      </div>
      {failure ? <ErrorState title={t('playground.failed')} message={failure} /> : null}
      <section aria-live="polite" aria-label={t('playground.answer')}>
        {audio ? (
          <>
            <audio controls src={audio.sound} aria-label={t('playground.audio')}>
              <track kind="captions" src={audio.captions} srcLang="en" label={t('playground.captions')} default />
            </audio>
            {timing.took ? (
              <Text block size={200}>
                {t('playground.took', { seconds: timing.took })}
              </Text>
            ) : null}
          </>
        ) : null}
      </section>
    </form>
  );
}
