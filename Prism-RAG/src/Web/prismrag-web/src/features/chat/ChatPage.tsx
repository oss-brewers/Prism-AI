import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Menu,
  MenuItem,
  Select,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Spinner,
  Switch,
  Text,
  Textarea,
  Title2,
  ToggleButton,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowClockwise20Regular,
  Copy20Regular,
  Mic20Regular,
  RecordStop20Regular,
  Speaker220Regular,
  Edit20Regular,
  MoreHorizontal20Regular,
  Stop20Regular,
  ThumbDislike20Regular,
  ThumbLike20Regular,
} from '@fluentui/react-icons';
import { useEffect, useState, type KeyboardEvent, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, NavLink, useNavigate, useParams } from 'react-router';

import {
  useAssistant,
  useConversation,
  useConversations,
  useCreateConversation,
  useDeleteConversation,
  useRenameConversation,
  useSetFeedback,
  type Assistant,
  type CitationSpan,
  type Conversation,
  type Message,
  type SourceRef,
} from '@/api/assistants';
import { synthesize, transcribe } from '@/api/assistants';
import { messageOf } from '@/api/hooks';
import { ConfirmDialog, ErrorState } from '@/components';
import { CitationChips, SourceList } from '@/components/citations';
import { MarkdownView } from '@/components/MarkdownView';
import { SourceViewer } from '@/components/SourceViewer';
import { StreamingText } from '@/components/StreamingText';

import { AssistantAvatar } from './AssistantAvatar';
import { useChatStore, type AnswerRun } from './chatStore';
import { useCompletionStream, type Ask } from './useCompletionStream';

const useStyles = makeStyles({
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(200px, 260px) 1fr',
    minHeight: 'calc(100vh - 64px)',
    '@media (max-width: 720px)': { gridTemplateColumns: '1fr' },
  },
  aside: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    borderRight: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  conversations: { listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column' },
  conversation: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalXS,
  },
  current: { fontWeight: tokens.fontWeightSemibold },
  main: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
    minWidth: 0,
  },
  header: { display: 'flex', alignItems: 'center', columnGap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  messages: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, flexGrow: 1 },
  message: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    padding: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusLarge,
    maxWidth: '860px',
  },
  user: { backgroundColor: tokens.colorBrandBackground2, alignSelf: 'flex-end' },
  answer: { backgroundColor: tokens.colorNeutralBackground2, alignSelf: 'flex-start', width: '100%' },
  who: { fontWeight: tokens.fontWeightSemibold },
  actions: { display: 'flex', columnGap: tokens.spacingHorizontalXS, alignItems: 'center', flexWrap: 'wrap' },
  footer: { color: tokens.colorNeutralForeground3 },
  reasoning: { whiteSpace: 'pre-wrap', color: tokens.colorNeutralForeground2, fontStyle: 'italic' },
  progress: { margin: 0, paddingLeft: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground2 },
  composer: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  composerRow: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end' },
  // A text box is as wide as its twenty columns, in the system's font, unless it is told to shrink (D-R1-76).
  grow: { flexGrow: 1, minWidth: 0 },
  question: { width: '100%', minWidth: 0, '& textarea': { width: '100%', minWidth: 0 } },
  // A choice is as wide as its longest option unless it is told to shrink, and a translation's may be wider than a phone.
  choices: { flexWrap: 'wrap', rowGap: tokens.spacingVerticalS },
  choice: { minWidth: 0, maxWidth: '100%' },
  variables: { display: 'flex', columnGap: tokens.spacingHorizontalM, flexWrap: 'wrap' },
  problem: { color: tokens.colorPaletteRedForeground1 },
});

const number = (value: number | string | null | undefined) => (typeof value === 'number' ? value : Number(value ?? 0));

/**
 * A chat with an assistant (FR-CHAT-005…010, 014; design 08 §4.1): its conversations beside the messages of the one
 * open, a composer with stop, the last answer regenerated and the last question edited and sent again, reasoning,
 * usage, feedback and citations that open their source.
 */
export function ChatPage() {
  const { t } = useTranslation('chat');
  const { assistantId = '' } = useParams();
  const assistant = useAssistant(assistantId);
  if (assistant.error) {
    return <ErrorState title={t('chat.notFound')} error={assistant.error} />;
  }

  if (!assistant.data) {
    return <Spinner label={t('loading')} />;
  }

  return <Chat assistant={assistant.data.assistant} />;
}

function Chat({ assistant }: { readonly assistant: Assistant }) {
  const styles = useStyles();
  const { conversationId } = useParams();
  return (
    <div className={styles.layout}>
      <ConversationList assistant={assistant} current={conversationId} />
      <Thread assistant={assistant} conversation={conversationId} />
    </div>
  );
}

function ConversationList({
  assistant,
  current,
}: {
  readonly assistant: Assistant;
  readonly current: string | undefined;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const navigate = useNavigate();
  const conversations = useConversations(assistant.id);
  const rename = useRenameConversation(assistant.id);
  const remove = useDeleteConversation(assistant.id);
  const [renaming, setRenaming] = useState<Conversation | undefined>(undefined);
  const [title, setTitle] = useState('');
  const [deleting, setDeleting] = useState<Conversation | undefined>(undefined);

  return (
    <aside className={styles.aside} aria-label={t('chat.conversations')}>
      <Button
        appearance="primary"
        onClick={() => {
          void navigate(`/chat/${assistant.id}`);
        }}
      >
        {t('chat.newChat')}
      </Button>
      {conversations.isPending ? <Spinner size="tiny" /> : null}
      {conversations.data?.length === 0 ? <Text>{t('chat.noConversations')}</Text> : null}
      <ul className={styles.conversations}>
        {conversations.data?.map((conversation) => (
          <li key={conversation.id} className={styles.conversation}>
            <NavLink
              to={`/chat/${assistant.id}/${conversation.id}`}
              className={({ isActive }) => (isActive ? styles.current : '')}
            >
              {conversation.title}
            </NavLink>
            <Menu>
              <MenuTrigger disableButtonEnhancement>
                <Button
                  size="small"
                  appearance="subtle"
                  icon={<MoreHorizontal20Regular />}
                  aria-label={t('chat.actions', { title: conversation.title })}
                />
              </MenuTrigger>
              <MenuPopover>
                <MenuList>
                  <MenuItem
                    onClick={() => {
                      setTitle(conversation.title);
                      setRenaming(conversation);
                    }}
                  >
                    {t('chat.rename')}
                  </MenuItem>
                  <MenuItem
                    onClick={() => {
                      setDeleting(conversation);
                    }}
                  >
                    {t('chat.delete')}
                  </MenuItem>
                </MenuList>
              </MenuPopover>
            </Menu>
          </li>
        ))}
      </ul>
      <Dialog
        open={renaming !== undefined}
        onOpenChange={(_, data) => {
          if (!data.open) setRenaming(undefined);
        }}
      >
        <DialogSurface>
          <form
            onSubmit={(event: SubmitEvent<HTMLFormElement>) => {
              event.preventDefault();
              if (renaming) {
                rename.mutate(
                  { conversation: renaming.id, title },
                  {
                    onSuccess: () => {
                      setRenaming(undefined);
                    },
                  },
                );
              }
            }}
          >
            <DialogBody>
              <DialogTitle>{t('chat.renameTitle')}</DialogTitle>
              <DialogContent>
                <Field
                  label={t('chat.title')}
                  {...(rename.error ? { validationMessage: messageOf(rename.error) } : {})}
                >
                  <Input
                    value={title}
                    onChange={(_, data) => {
                      setTitle(data.value);
                    }}
                  />
                </Field>
              </DialogContent>
              <DialogActions>
                <Button
                  onClick={() => {
                    setRenaming(undefined);
                  }}
                >
                  {t('chat.cancelEdit')}
                </Button>
                <Button appearance="primary" type="submit" disabled={rename.isPending || title.trim().length === 0}>
                  {t('chat.save')}
                </Button>
              </DialogActions>
            </DialogBody>
          </form>
        </DialogSurface>
      </Dialog>
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('chat.deleteTitle', { title: deleting?.title ?? '' })}
        message={t('chat.deleteBody')}
        confirmLabel={t('chat.delete')}
        busy={remove.isPending}
        onCancel={() => {
          setDeleting(undefined);
        }}
        onConfirm={() => {
          if (!deleting) return;
          const gone = deleting.id;
          remove.mutate(gone, {
            onSettled: () => {
              setDeleting(undefined);
              if (gone === current) void navigate(`/chat/${assistant.id}`);
            },
          });
        }}
      />
    </aside>
  );
}

/** The exchanges the page shows: the stored ones, without the one a running regeneration or edit replaces. */
export function shownMessages(stored: readonly Message[], run: AnswerRun | undefined): readonly Message[] {
  const settled = run?.status === 'completed' && stored.some((message) => message.id === run.message);
  if (!run || settled || !run.replaceLast || run.status === 'failed' || run.status === 'stopped') {
    return stored;
  }

  // The last exchange is the last question and the answer after it, if any.
  const lastQuestion = stored.map((message) => message.role).lastIndexOf('user');
  return lastQuestion < 0 ? stored : stored.slice(0, lastQuestion);
}

function Thread({
  assistant,
  conversation,
}: {
  readonly assistant: Assistant;
  readonly conversation: string | undefined;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const navigate = useNavigate();
  const detail = useConversation(assistant.id, conversation);
  const run = useChatStore((state) => (conversation ? state.runs[conversation] : undefined));
  const clear = useChatStore((state) => state.clear);
  const { ask, stop } = useCompletionStream(assistant.id);
  const create = useCreateConversation(assistant.id);
  const [draft, setDraft] = useState('');
  const [values, setValues] = useState<Record<string, string>>({});
  const [editing, setEditing] = useState<string | undefined>(undefined);
  const [source, setSource] = useState<SourceRef | undefined>(undefined);
  const [mode, setMode] = useState<'naive' | 'agentic'>('naive');
  const [effort, setEffort] = useState<string | undefined>(undefined);
  const [web, setWeb] = useState(false);
  const suggestions = useChatStore((state) => (conversation ? state.suggestions[conversation] : undefined)) ?? [];
  // The agentic mode investigates the assistant's datasets (FR-CHAT-011); without them there is only the naive one.
  const defaultEffort = assistant.agentic?.effort ?? 'medium';
  const thinking: Pick<Ask, 'mode' | 'effort'> =
    mode === 'agentic' && assistant.datasets.length > 0 ? { mode: 'agentic', effort: effort ?? defaultEffort } : {};
  const stored = detail.data?.messages ?? [];
  const settled = run?.status === 'completed' && stored.some((message) => message.id === run.message);
  const streaming = run?.status === 'streaming';
  const shown = shownMessages(stored, run);
  const missing = assistant.variables.filter((variable) => !variable.optional && !values[variable.key]?.trim());

  // Once the answer is in the stored conversation, the stored one is shown.
  useEffect(() => {
    if (conversation && settled) clear(conversation);
  }, [clear, conversation, settled]);

  const variables = assistant.variables.length > 0 ? values : undefined;

  const send = async (question: string) => {
    let target = conversation;
    if (!target) {
      const created = await create.mutateAsync(undefined);
      target = created.id;
      void navigate(`/chat/${assistant.id}/${target}`);
    }

    await ask({
      conversation: target,
      question,
      send: question,
      ...thinking,
      ...(variables ? { variables } : {}),
      // The web is searched only when the assistant has a web search and the toggle is on (FR-CHAT-012).
      ...(web && assistant.webSearch && thinking.mode !== 'agentic' ? { webSearch: true } : {}),
    });
  };

  const submit = (event?: SubmitEvent<HTMLFormElement>) => {
    event?.preventDefault();
    const question = draft.trim();
    if (!question || streaming || missing.length > 0) return;
    setDraft('');
    void send(question);
  };

  const lastQuestion = [...shown].reverse().find((message) => message.role === 'user');
  const lastAnswer = shown.at(-1)?.role === 'assistant' ? shown.at(-1) : undefined;

  const regenerate = () => {
    if (!conversation || !lastQuestion) return;
    void ask({
      conversation,
      question: lastQuestion.content,
      replaceLast: true,
      ...thinking,
      ...(variables ? { variables } : {}),
    });
  };

  const resend = (question: string) => {
    if (!conversation) return;
    setEditing(undefined);
    void ask({
      conversation,
      question,
      send: question,
      replaceLast: true,
      ...thinking,
      ...(variables ? { variables } : {}),
    });
  };

  const retry = () => {
    if (!conversation || !run) return;
    void ask({
      conversation,
      question: run.question,
      // A failed regeneration is regenerated again, a failed edit sent again, and a failed question asked again.
      ...(run.replaceLast ? { replaceLast: true } : {}),
      ...(run.replaceLast && run.question === lastQuestion?.content ? {} : { send: run.question }),
      ...thinking,
      ...(variables ? { variables } : {}),
    });
  };

  return (
    <main className={styles.main}>
      <header className={styles.header}>
        <AssistantAvatar assistant={assistant} size={32} />
        <Title2 as="h1">{assistant.name}</Title2>
        <Link to={`/chat/${assistant.id}/settings`}>{t('chat.settings')}</Link>
        <Link to={`/chat/${assistant.id}/compare`}>{t('chat.compare')}</Link>
      </header>
      {detail.error ? <ErrorState title={t('chat.failedToLoad')} error={detail.error} /> : null}
      <section className={styles.messages} aria-label={t('chat.messages')}>
        {shown.length === 0 && !run && assistant.greeting ? (
          <article className={mergeClasses(styles.message, styles.answer)} aria-label={t('chat.assistant')}>
            <MarkdownView text={assistant.greeting} />
          </article>
        ) : null}
        {shown.map((message) =>
          message.role === 'user' ? (
            <UserMessage
              key={message.id}
              text={message.content}
              editable={!streaming && message.id === lastQuestion?.id}
              editing={editing === message.id}
              onEdit={() => {
                setEditing(message.id);
              }}
              onCancel={() => {
                setEditing(undefined);
              }}
              onResend={resend}
            />
          ) : (
            <StoredAnswer
              key={message.id}
              assistant={assistant.id}
              conversation={conversation ?? ''}
              message={message}
              last={message.id === lastAnswer?.id && !streaming}
              onRegenerate={regenerate}
              onOpen={setSource}
              speak={assistant.features.textToSpeech}
            />
          ),
        )}
        {run && !settled ? (
          <>
            {/* A regeneration that failed or stopped leaves the stored exchange, whose question is already shown. */}
            {run.replaceLast &&
            run.status !== 'streaming' &&
            run.status !== 'completed' &&
            run.question === lastQuestion?.content ? null : (
              <UserMessage text={run.question} editable={false} editing={false} />
            )}
            <RunAnswer run={run} onOpen={setSource} onRetry={retry} />
          </>
        ) : null}
        {!streaming && suggestions.length > 0 ? (
          <nav className={styles.actions} aria-label={t('chat.related')}>
            {suggestions.map((suggestion) => (
              <Button
                key={suggestion}
                size="small"
                onClick={() => {
                  void send(suggestion);
                }}
              >
                {suggestion}
              </Button>
            ))}
          </nav>
        ) : null}
      </section>
      <form className={styles.composer} onSubmit={submit}>
        {assistant.variables.length > 0 ? (
          <fieldset className={styles.variables}>
            <legend>{t('chat.variables')}</legend>
            {assistant.variables.map((variable) => (
              <Field key={variable.key} label={variable.key} required={!variable.optional}>
                <Input
                  value={values[variable.key] ?? ''}
                  onChange={(_, data) => {
                    setValues((current) => ({ ...current, [variable.key]: data.value }));
                  }}
                />
              </Field>
            ))}
          </fieldset>
        ) : null}
        {assistant.datasets.length > 0 ? (
          <div className={mergeClasses(styles.composerRow, styles.choices)}>
            <Field label={t('chat.thinking')} className={styles.choice}>
              <Select
                className={styles.choice}
                value={mode}
                onChange={(_, data) => {
                  setMode(data.value === 'agentic' ? 'agentic' : 'naive');
                }}
              >
                <option value="naive">{t('chat.naive')}</option>
                <option value="agentic">{t('chat.agentic')}</option>
              </Select>
            </Field>
            {mode === 'agentic' ? (
              <Field label={t('chat.effort')} className={styles.choice}>
                <Select
                  className={styles.choice}
                  value={effort ?? defaultEffort}
                  onChange={(_, data) => {
                    setEffort(data.value);
                  }}
                >
                  <option value="low">{t('chat.effortLow')}</option>
                  <option value="medium">{t('chat.effortMedium')}</option>
                  <option value="high">{t('chat.effortHigh')}</option>
                  <option value="ultra">{t('chat.effortUltra')}</option>
                </Select>
              </Field>
            ) : null}
          </div>
        ) : null}
        {assistant.webSearch ? (
          <Switch
            label={t('chat.webSearch')}
            checked={web}
            disabled={mode === 'agentic'}
            onChange={(_, data) => {
              setWeb(data.checked);
            }}
          />
        ) : null}
        <div className={styles.composerRow}>
          <Field label={t('chat.question')} className={styles.grow}>
            <Textarea
              className={styles.question}
              value={draft}
              resize="vertical"
              onChange={(_, data) => {
                setDraft(data.value);
              }}
              onKeyDown={(event: KeyboardEvent<HTMLTextAreaElement>) => {
                // Enter sends; Shift and Enter starts a new line.
                if (event.key === 'Enter' && !event.shiftKey) {
                  event.preventDefault();
                  submit();
                }
              }}
            />
          </Field>
          <VoiceInput
            onText={(text) => {
              setDraft((current) => (current.trim() ? `${current.trim()} ${text}` : text));
            }}
          />
          {streaming && conversation ? (
            <Button
              icon={<Stop20Regular />}
              onClick={() => {
                void stop(conversation);
              }}
            >
              {t('chat.stop')}
            </Button>
          ) : (
            <Button
              appearance="primary"
              type="submit"
              disabled={draft.trim().length === 0 || missing.length > 0 || create.isPending}
            >
              {t('chat.send')}
            </Button>
          )}
        </div>
        {create.error ? <Text className={styles.problem}>{messageOf(create.error)}</Text> : null}
      </form>
      <SourceViewer
        reference={source}
        onClose={() => {
          setSource(undefined);
        }}
      />
    </main>
  );
}

function UserMessage({
  text,
  editable,
  editing,
  onEdit,
  onCancel,
  onResend,
}: {
  readonly text: string;
  readonly editable: boolean;
  readonly editing: boolean;
  readonly onEdit?: () => void;
  readonly onCancel?: () => void;
  readonly onResend?: (question: string) => void;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const [edited, setEdited] = useState(text);
  return (
    <article className={mergeClasses(styles.message, styles.user)} aria-label={t('chat.you')}>
      {editing ? (
        <form
          className={styles.composer}
          onSubmit={(event: SubmitEvent<HTMLFormElement>) => {
            event.preventDefault();
            if (edited.trim()) onResend?.(edited.trim());
          }}
        >
          <Field label={t('chat.question')}>
            <Textarea
              value={edited}
              onChange={(_, data) => {
                setEdited(data.value);
              }}
            />
          </Field>
          <div className={styles.actions}>
            <Button appearance="primary" type="submit" disabled={edited.trim().length === 0}>
              {t('chat.resend')}
            </Button>
            <Button onClick={onCancel}>{t('chat.cancelEdit')}</Button>
          </div>
        </form>
      ) : (
        <>
          <Text style={{ whiteSpace: 'pre-wrap' }}>{text}</Text>
          {editable ? (
            <div className={styles.actions}>
              <Button size="small" appearance="subtle" icon={<Edit20Regular />} onClick={onEdit}>
                {t('chat.edit')}
              </Button>
            </div>
          ) : null}
        </>
      )}
    </article>
  );
}

function CopyButton({ text }: { readonly text: string }) {
  const { t } = useTranslation('chat');
  const [copied, setCopied] = useState(false);
  return (
    <Button
      size="small"
      appearance="subtle"
      icon={<Copy20Regular />}
      onClick={() => {
        void navigator.clipboard.writeText(text).then(() => {
          setCopied(true);
        });
      }}
    >
      {copied ? t('chat.copied') : t('chat.copy')}
    </Button>
  );
}

function Reasoning({ text, open }: { readonly text: string; readonly open: boolean }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  if (!text) return null;
  return (
    <Accordion collapsible {...(open ? { defaultOpenItems: ['reasoning'] } : {})}>
      <AccordionItem value="reasoning">
        <AccordionHeader size="small">{t('chat.reasoning')}</AccordionHeader>
        <AccordionPanel>
          <Text className={styles.reasoning}>{text}</Text>
        </AccordionPanel>
      </AccordionItem>
    </Accordion>
  );
}

/** An answer's text with its citation chips, and the list of its sources. */
function CitedText({
  text,
  citations,
  references,
  onOpen,
}: {
  readonly text: string;
  readonly citations: readonly CitationSpan[];
  readonly references: readonly SourceRef[];
  readonly onOpen: (reference: SourceRef) => void;
}) {
  const spans = citations.map((citation) => ({ end: number(citation.end), sources: citation.sources.map(number) }));
  return (
    <>
      <MarkdownView
        text={text}
        citations={spans}
        renderCitation={(sources) => <CitationChips sources={sources} references={references} onOpen={onOpen} />}
      />
      <SourceList references={references} onOpen={onOpen} />
    </>
  );
}

function StoredAnswer({
  assistant,
  conversation,
  message,
  last,
  onRegenerate,
  onOpen,
  speak = false,
}: {
  readonly assistant: string;
  readonly conversation: string;
  readonly message: Message;
  readonly last: boolean;
  readonly onRegenerate: () => void;
  readonly onOpen: (reference: SourceRef) => void;
  readonly speak?: boolean;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const feedback = useSetFeedback(assistant, conversation);
  const rating = message.feedback ? number(message.feedback.rating) : 0;
  const rate = (value: 1 | -1) => {
    feedback.mutate({ message: message.id, rating: rating === value ? null : value });
  };

  return (
    <article className={mergeClasses(styles.message, styles.answer)} aria-label={t('chat.assistant')}>
      <Reasoning text={message.reasoning ?? ''} open={false} />
      <CitedText text={message.content} citations={message.citations} references={message.references} onOpen={onOpen} />
      <div className={styles.actions}>
        <CopyButton text={message.content} />
        {speak ? <ReadAloud text={message.content} /> : null}
        <ToggleButton
          size="small"
          appearance="subtle"
          icon={<ThumbLike20Regular />}
          checked={rating === 1}
          aria-label={t('chat.good')}
          onClick={() => {
            rate(1);
          }}
        />
        <ToggleButton
          size="small"
          appearance="subtle"
          icon={<ThumbDislike20Regular />}
          checked={rating === -1}
          aria-label={t('chat.bad')}
          onClick={() => {
            rate(-1);
          }}
        />
        {last ? (
          <Button size="small" appearance="subtle" icon={<ArrowClockwise20Regular />} onClick={onRegenerate}>
            {t('chat.regenerate')}
          </Button>
        ) : null}
        {message.usage ? (
          <Text size={200} className={styles.footer}>
            {t('chat.usage', { input: number(message.usage.inputTokens), output: number(message.usage.outputTokens) })}
          </Text>
        ) : null}
      </div>
    </article>
  );
}

/**
 * Voice input (FR-CHAT-016): a recording made with the microphone is transcribed by the workspace's speech-to-text
 * model and added to the question. A browser without a microphone shows nothing.
 */
export function VoiceInput({ onText }: { readonly onText: (text: string) => void }) {
  const { t } = useTranslation('chat');
  const [recorder, setRecorder] = useState<MediaRecorder | undefined>(undefined);
  const [problem, setProblem] = useState<string | undefined>(undefined);
  const available = typeof MediaRecorder !== 'undefined' && 'mediaDevices' in navigator;
  if (!available) return null;

  const start = async () => {
    setProblem(undefined);
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const started = new MediaRecorder(stream);
      const parts: Blob[] = [];
      started.ondataavailable = (event) => {
        parts.push(event.data);
      };
      started.onstop = () => {
        for (const track of stream.getTracks()) track.stop();
        transcribe(new Blob(parts, { type: started.mimeType || 'audio/webm' }))
          .then((text) => {
            if (text.trim()) onText(text.trim());
          })
          .catch((error: unknown) => {
            setProblem(messageOf(error));
          });
      };
      started.start();
      setRecorder(started);
    } catch (error) {
      setProblem(messageOf(error));
    }
  };

  return (
    <>
      {recorder ? (
        <Button
          icon={<RecordStop20Regular />}
          onClick={() => {
            recorder.stop();
            setRecorder(undefined);
          }}
        >
          {t('chat.stopRecording')}
        </Button>
      ) : (
        <Button icon={<Mic20Regular />} aria-label={t('chat.record')} onClick={() => void start()} />
      )}
      {problem ? <Text role="alert">{problem}</Text> : null}
    </>
  );
}

/** Reads an answer aloud (FR-CHAT-016) with the workspace's text-to-speech model. */
function ReadAloud({ text }: { readonly text: string }) {
  const { t } = useTranslation('chat');
  const [playing, setPlaying] = useState(false);
  const [problem, setProblem] = useState<string | undefined>(undefined);
  const read = async () => {
    setProblem(undefined);
    setPlaying(true);
    try {
      const audio = new Audio(URL.createObjectURL(await synthesize(text)));
      audio.onended = () => {
        setPlaying(false);
      };
      await audio.play();
    } catch (error) {
      setPlaying(false);
      setProblem(messageOf(error));
    }
  };

  return (
    <>
      <Button
        size="small"
        appearance="subtle"
        icon={<Speaker220Regular />}
        disabled={playing}
        onClick={() => void read()}
      >
        {t('chat.readAloud')}
      </Button>
      {problem ? <Text role="alert">{problem}</Text> : null}
    </>
  );
}

/** The message of a failed answer: what to do about it, by its code. */
function useProblem(run: AnswerRun): string {
  const { t } = useTranslation('chat');
  const code = run.error?.code ?? 'completion.failed';
  const detail = run.error?.detail ?? '';
  const known: Readonly<Record<string, string>> = {
    'completion.model_failed': t('errors.completion.model_failed'),
    'completion.in_progress': t('errors.completion.in_progress'),
    'completion.invalid': t('errors.completion.invalid', { detail }),
    'completion.cancelled': t('errors.completion.cancelled'),
    'completion.interrupted': t('errors.completion.interrupted'),
    'completion.unreachable': t('errors.completion.unreachable'),
    'prompt.variable_missing': t('errors.prompt.variable_missing', { detail }),
    'retrieval.failed': t('errors.retrieval.failed'),
  };
  return known[code] ?? t('errors.fallback', { detail: detail || code });
}

function RunAnswer({
  run,
  onOpen,
  onRetry,
}: {
  readonly run: AnswerRun;
  readonly onOpen: (reference: SourceRef) => void;
  readonly onRetry: () => void;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const problem = useProblem(run);
  const streaming = run.status === 'streaming';
  return (
    <article
      className={mergeClasses(styles.message, styles.answer)}
      aria-label={t('chat.assistant')}
      aria-busy={streaming}
    >
      <Reasoning text={run.reasoning} open={streaming} />
      {run.status === 'completed' ? (
        <CitedText text={run.content} citations={run.citations} references={run.references} onOpen={onOpen} />
      ) : (
        <StreamingText text={run.content} streaming={streaming} />
      )}
      {streaming && run.progress.length > 0 ? (
        <ul className={styles.progress} aria-label={t('chat.progress')} aria-live="polite">
          {run.progress.map((step, index) => (
            <li key={`${String(index)}-${step}`}>
              <Text size={200}>{step}</Text>
            </li>
          ))}
        </ul>
      ) : null}
      {streaming && run.content.length === 0 ? <Spinner size="tiny" label={t('chat.answering')} /> : null}
      {streaming && run.retrieval ? (
        <Text size={200} className={styles.footer}>
          {t('chat.searched', { count: run.retrieval.supplied })}
        </Text>
      ) : null}
      {run.status === 'stopped' ? <Text className={styles.footer}>{t('chat.stopped')}</Text> : null}
      {run.status === 'failed' ? (
        <div role="alert" className={styles.actions}>
          <Text className={styles.problem}>{problem}</Text>
          <Button size="small" onClick={onRetry}>
            {t('chat.tryAgain')}
          </Button>
        </div>
      ) : null}
      {run.usage && run.status === 'completed' ? (
        <Text size={200} className={styles.footer}>
          {t('chat.usage', { input: run.usage.inputTokens, output: run.usage.outputTokens })}
        </Text>
      ) : null}
    </article>
  );
}
