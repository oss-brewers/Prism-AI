import { Button, Spinner, Text, Textarea, Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useQuery } from '@tanstack/react-query';
import { useMemo, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams, useSearchParams } from 'react-router';

import { readPublicAssistant, streamPublicCompletion, visitorId, type PublicAccess } from '@/api/publicAssistant';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
    height: '100vh',
    boxSizing: 'border-box',
  },
  messages: { flexGrow: 1, overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  message: { whiteSpace: 'pre-wrap' },
  form: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'flex-end' },
  input: { flexGrow: 1 },
});

interface Exchange {
  readonly role: 'user' | 'assistant';
  readonly text: string;
}

/** Plays one answer's stream into the last assistant message; answers the conversation it belongs to. */
async function play(
  events: AsyncIterable<{ event: string; data: { text?: string | null; conversation?: string } }>,
  append: (text: string) => void,
): Promise<string | undefined> {
  let conversation: string | undefined;
  for await (const item of events) {
    if (item.event === 'message.started' && item.data.conversation) {
      conversation = item.data.conversation;
    } else if (item.event === 'content.delta' && item.data.text) {
      append(item.data.text);
    } else if (item.event === 'error') {
      throw new Error('completion failed');
    }
  }

  return conversation;
}

/**
 * The public page of an assistant (FR-CHAT-019): what a widget frames and a share link opens. The embed token in the
 * address opens it; the visitor asks questions in a conversation of their own, and nothing else of the platform is
 * reached.
 */
export function PublicChatPage() {
  const styles = useStyles();
  const { t } = useTranslation('chat');
  const { assistantId = '' } = useParams();
  const [search] = useSearchParams();
  const access = useMemo<PublicAccess>(() => ({ token: search.get('token') ?? '', visitor: visitorId() }), [search]);
  const assistant = useQuery({
    queryKey: ['public-assistant', assistantId, access.token],
    queryFn: () => readPublicAssistant(assistantId, access),
    retry: false,
    enabled: access.token.length > 0,
  });
  const [exchanges, setExchanges] = useState<readonly Exchange[]>([]);
  const [question, setQuestion] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const conversation = useRef<string | undefined>(undefined);

  if (access.token.length === 0 || assistant.isError) {
    return (
      <main className={styles.page}>
        <Text role="alert">{t('public.unavailable')}</Text>
      </main>
    );
  }

  if (!assistant.data) {
    return (
      <main className={styles.page}>
        <Spinner label={t('public.loading')} />
      </main>
    );
  }

  const ask = async (event: SyntheticEvent) => {
    event.preventDefault();
    const asked = question.trim();
    if (asked.length === 0 || busy) {
      return;
    }

    setQuestion('');
    setFailed(false);
    setBusy(true);
    setExchanges((current) => [...current, { role: 'user', text: asked }, { role: 'assistant', text: '' }]);
    const append = (text: string) => {
      setExchanges((current) => [
        ...current.slice(0, -1),
        { role: 'assistant', text: (current.at(-1)?.text ?? '') + text },
      ]);
    };
    try {
      const request = conversation.current
        ? { question: asked, conversation: conversation.current }
        : { question: asked };
      conversation.current =
        (await play(streamPublicCompletion(assistantId, access, request), append)) ?? conversation.current;
    } catch {
      setFailed(true);
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('public.title', { name: assistant.data.name })}</Title2>
      <section className={styles.messages} aria-live="polite">
        {assistant.data.greeting ? <Text className={styles.message}>{assistant.data.greeting}</Text> : null}
        {exchanges.map((exchange, index) => (
          <Text
            key={index}
            className={styles.message}
            aria-label={exchange.role === 'user' ? t('public.you') : t('public.assistant')}
          >
            {exchange.text}
          </Text>
        ))}
        {busy ? <Spinner size="tiny" label={t('public.thinking')} /> : null}
        {failed ? <Text role="alert">{t('public.failed')}</Text> : null}
      </section>
      <form className={styles.form} onSubmit={(event) => void ask(event)}>
        <Textarea
          className={styles.input}
          aria-label={t('public.questionLabel')}
          value={question}
          onChange={(_, data) => {
            setQuestion(data.value);
          }}
        />
        <Button appearance="primary" type="submit" disabled={busy || question.trim().length === 0}>
          {t('public.send')}
        </Button>
      </form>
    </main>
  );
}
