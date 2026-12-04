import {
  Button,
  Card,
  Field,
  Spinner,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import { streamCompletion, useAssistant } from '@/api/assistants';
import { messageOf } from '@/api/hooks';
import { useDefaultModels, useUsableModels, type UsableModel } from '@/api/models';
import { ErrorState } from '@/components';
import { MarkdownView } from '@/components/MarkdownView';
import { ModelSelector } from '@/components/ModelSelector';

import { withoutMarkers } from './chatStore';
import type { CompletionStreamer } from './useCompletionStream';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  columns: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(16rem, 1fr))',
    columnGap: tokens.spacingHorizontalL,
  },
  column: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  problem: { color: tokens.colorPaletteRedForeground1 },
});

/** The most configurations compared side by side (FR-CHAT-018). */
export const maximumColumns = 3;

/** One column's answer as it streams. */
interface ColumnState {
  readonly text: string;
  readonly status: 'idle' | 'streaming' | 'completed' | 'failed';
  readonly problem?: string;
}

const idle: ColumnState = { text: '', status: 'idle' };

/**
 * One question sent to up to three chat models side by side (FR-CHAT-018): each column streams its own answer as its
 * events arrive, independently of the others, and none of them is stored as a conversation.
 */
export function ComparisonView({
  assistant,
  models,
  defaultModel,
  stream = streamCompletion,
}: {
  readonly assistant: string;
  readonly models: readonly UsableModel[];
  readonly defaultModel: string | null;
  readonly stream?: CompletionStreamer;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const [question, setQuestion] = useState('');
  const [chosen, setChosen] = useState<readonly (string | null)[]>([defaultModel, null, null]);
  const [columns, setColumns] = useState<readonly ColumnState[]>([idle, idle, idle]);
  const controllers = useRef<AbortController[]>([]);
  const running = columns.some((column) => column.status === 'streaming');

  const update = (index: number, change: (column: ColumnState) => ColumnState) => {
    setColumns((current) => current.map((column, at) => (at === index ? change(column) : column)));
  };

  const run = async (index: number, model: string, signal: AbortSignal) => {
    update(index, () => ({ text: '', status: 'streaming' }));
    let raw = '';
    try {
      for await (const event of stream(assistant, { question, chatModel: model, store: false }, { signal })) {
        if (event.event === 'content.delta') {
          raw += event.data.text ?? '';
          const text = withoutMarkers(raw);
          update(index, (column) => ({ ...column, text }));
        } else if (event.event === 'message.completed') {
          update(index, (column) => ({ ...column, status: 'completed' }));
        } else if (event.event === 'error') {
          update(index, (column) => ({
            ...column,
            status: 'failed',
            problem: event.data.detail ?? event.data.code ?? '',
          }));
        }
      }

      update(index, (column) => (column.status === 'streaming' ? { ...column, status: 'completed' } : column));
    } catch (error) {
      update(index, (column) => ({ ...column, status: 'failed', problem: messageOf(error) }));
    }
  };

  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!question.trim() || running) return;
    for (const controller of controllers.current) controller.abort();
    controllers.current = [];
    chosen.forEach((model, index) => {
      if (!model) return;
      const controller = new AbortController();
      controllers.current.push(controller);
      void run(index, model, controller.signal);
    });
  };

  return (
    <form className={styles.page} onSubmit={submit} aria-label={t('compare.title')}>
      <div className={styles.columns}>
        {chosen.slice(0, maximumColumns).map((model, index) => (
          <Card key={index} className={styles.column} aria-label={t('compare.column', { number: index + 1 })}>
            <Title3 as="h2">{t('compare.column', { number: index + 1 })}</Title3>
            <ModelSelector
              label={t('compare.model')}
              capability="chat"
              models={[...models]}
              value={model}
              defaultModel={defaultModel}
              onChange={(value) => {
                setChosen((current) => current.map((entry, at) => (at === index ? value : entry)));
              }}
            />
            <ColumnAnswer column={columns[index] ?? idle} />
          </Card>
        ))}
      </div>
      <Field label={t('chat.question')}>
        <Textarea
          value={question}
          onChange={(_, data) => {
            setQuestion(data.value);
          }}
        />
      </Field>
      <Button
        appearance="primary"
        type="submit"
        disabled={!question.trim() || running || chosen.every((model) => !model)}
      >
        {t('compare.send')}
      </Button>
    </form>
  );
}

/** One column's answer: a spinner until its first words, then its text, and its problem when it failed. */
function ColumnAnswer({ column }: { readonly column: ColumnState }) {
  const styles = useStyles();
  return (
    <>
      {column.status === 'streaming' && !column.text ? <Spinner size="tiny" /> : null}
      <MarkdownView text={column.text} />
      {column.problem ? <Text className={styles.problem}>{column.problem}</Text> : null}
    </>
  );
}

/** The page of a comparison: the assistant's models and defaults around the view. */
export function ComparisonPage() {
  const { t } = useTranslation('chat');
  const { assistantId = '' } = useParams();
  const assistant = useAssistant(assistantId);
  const models = useUsableModels();
  const defaults = useDefaultModels();
  if (assistant.error) return <ErrorState title={t('chat.failedToLoad')} message={messageOf(assistant.error)} />;
  if (!assistant.data || !models.data) return <Spinner />;
  return (
    <main>
      <Title2 as="h1">{t('compare.title')}</Title2>
      <Link to={`/chat/${assistantId}`}>{assistant.data.assistant.name}</Link>
      <ComparisonView
        assistant={assistantId}
        models={models.data}
        defaultModel={
          assistant.data.assistant.chatModel ||
          (defaults.data?.find((entry) => entry.capability === 'chat')?.model ?? null)
        }
      />
    </main>
  );
}
