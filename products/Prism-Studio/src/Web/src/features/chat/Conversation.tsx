// A conversation with an app (design 12, section 6.6; L10, sections 12 and 14): the messages at a reading width, the answer streaming as it
// is written and rendered inert once per frame, reasoning collapsed, tool calls for those who may see content, citations as numbered chips,
// feedback, an approval or a question inline as a card, Stop and Retry, and a refusal said in words with when to try again. The composer
// sends on Enter, breaks a line on Shift+Enter, takes files dropped anywhere on the conversation, pasted or chosen, each a chip with its
// upload's progress, and ↑ in an empty composer brings back the last message. It knows nothing of where it runs: Studio's chat and the
// embedded page each give it their transport.
import {
  AttachRegular, BrainCircuitRegular, CheckmarkRegular, DismissRegular, PersonClockRegular, SendRegular, StopRegular, ThumbDislikeRegular,
  ThumbLikeRegular, WrenchRegular,
} from '@fluentui/react-icons';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Attachment, ChatMessage, ChatTurn } from '@/api/pending';
import { announce } from '@/lib/announce';
import { formatBytes } from '@/lib/format';
import { isActive, type CitationSource, type Citations, type PendingRequest } from '@/lib/runState';
import { useRunStream, type Resume } from '@/lib/useRunStream';
import { MarkdownView } from '@/ui/MarkdownView';
import { Button, Caption1, Card, Input, Link, makeStyles, ProgressBar, Text, Textarea, tokens, Tooltip } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';

export interface ChatTransport {
  /** The request that streams a turn's run; `session` is undefined for a new conversation. */
  send(turn: ChatTurn, session: string | undefined): () => Request;
  resume?: Resume;
  cancel?(session: string): Promise<void>;
  feedback?(session: string, messageId: string, rating: 'up' | 'down', comment?: string): Promise<void>;
  decide?(inboxId: string, decision: 'approve' | 'reject'): Promise<void>;
  upload?(file: File, onProgress: (fraction: number) => void, signal: AbortSignal): Promise<Attachment>;
}

export interface ConversationProps {
  transport: ChatTransport;
  session?: string | undefined;
  history?: readonly ChatMessage[];
  greeting?: string | undefined;
  /** Whether this person may read a run's content: tool calls and their arguments. */
  showContent?: boolean;
  onSession?: (id: string) => void;
  /** Where a cited source opens, in the host's own viewer (T10.5): Studio's chat opens the Context area's document at the passage; the embedded
   * page has no viewer and gives none. */
  sourceLink?: (source: CitationSource) => string | undefined;
  /** Opens a source's viewer within the host, such as by the router; a plain link's navigation when not given. */
  openSource?: (href: string) => void;
}

interface Turn {
  role: 'user' | 'assistant';
  text: string;
  messageId?: string;
  citations?: Citations;
  attachments?: { name: string }[];
}

interface Upload { id: string; file: File; progress: number; done?: Attachment; failed?: unknown; controller: AbortController }

const useStyles = makeStyles({
  root: { display: 'grid', gridTemplateRows: '1fr auto', height: '100%', minHeight: 0, position: 'relative' },
  scroll: { overflowY: 'auto', minHeight: 0, padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}` },
  log: { listStyleType: 'none', margin: '0 auto', padding: 0, maxWidth: '72ch', display: 'grid', gap: tokens.spacingVerticalL },
  user: { justifySelf: 'end', maxWidth: '85%', padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, borderRadius: tokens.borderRadiusXLarge, backgroundColor: tokens.colorBrandBackground2, whiteSpace: 'pre-wrap' },
  answer: { display: 'grid', gap: tokens.spacingVerticalS, minWidth: 0 },
  row: { display: 'flex', gap: tokens.spacingHorizontalXS, alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  chip: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, padding: `0 ${tokens.spacingHorizontalS}`, borderRadius: tokens.borderRadiusCircular, border: `1px solid ${tokens.colorNeutralStroke2}`, fontSize: tokens.fontSizeBase200 },
  reasoning: { whiteSpace: 'pre-wrap', color: tokens.colorNeutralForeground3, borderLeft: `2px solid ${tokens.colorNeutralStroke2}`, paddingInlineStart: tokens.spacingHorizontalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalM },
  composer: { borderTop: `1px solid ${tokens.colorNeutralStroke2}`, padding: tokens.spacingHorizontalM },
  composerInner: { maxWidth: '72ch', margin: '0 auto', display: 'grid', gap: tokens.spacingVerticalS },
  inputRow: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end' },
  grow: { flexGrow: 1 },
  uploads: { listStyleType: 'none', margin: 0, padding: 0, display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  upload: { display: 'grid', gap: '2px', minWidth: '140px', padding: tokens.spacingHorizontalXS, border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium },
  dropping: { position: 'absolute', inset: 0, display: 'grid', placeItems: 'center', backgroundColor: tokens.colorNeutralBackgroundAlpha2, border: `2px dashed ${tokens.colorBrandStroke1}`, zIndex: 3, pointerEvents: 'none' },
});

interface ChipsProps {
  citations: Citations;
  sourceLink?: ((source: CitationSource) => string | undefined) | undefined;
  openSource?: ((href: string) => void) | undefined;
}

function CitationChips({ citations, sourceLink, openSource }: ChipsProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  if (citations.sources.length === 0) return null;
  return (
    <ul className={styles.row} aria-label={t('chat.sources')} style={{ listStyleType: 'none', margin: 0, padding: 0 }}>
      {citations.sources.map((s, i) => {
        const label = <>{t('chat.source', { n: i + 1, name: s.documentName })}{s.pages?.length ? ` · ${t('chat.pages', { pages: s.pages.join(', ') })}` : ''}</>;
        const viewer = sourceLink?.(s);
        return (
          <li key={s.id}>
            {viewer ? (
              // The host's own viewer, in the same window: the document at the cited passage and its page.
              <Link href={viewer} className={styles.chip} onClick={(e) => {
                if (openSource) {
                  e.preventDefault();
                  openSource(viewer);
                }
              }}>{label}</Link>
            ) : s.link ? (
              <Link href={s.link} target="_blank" rel="noopener noreferrer" className={styles.chip}>{label}</Link>
            ) : <span className={styles.chip}>{t('chat.source', { n: i + 1, name: s.documentName })}</span>}
          </li>
        );
      })}
    </ul>
  );
}

// A transcript row's citations, as the end of its turn stored them: spans and their sources.
function isCitations(value: unknown): value is Citations {
  return typeof value === 'object' && value !== null && Array.isArray((value as Citations).sources) && Array.isArray((value as Citations).citations);
}

/** Where a cited passage opens in the Context area (T10.5): its document, at the chunk and the page the passage comes from; none for a source
 * that is not a passage of a context binding. */
export function contextSourceLink(ws: string, source: CitationSource): string | undefined {
  if (!source.binding || !source.dataset || !source.document) return undefined;
  const query = new URLSearchParams({ binding: source.binding });
  if (source.chunkId) query.set('passage', source.chunkId);
  if (source.pages?.length) query.set('page', String(source.pages[0]));
  return `/w/${ws}/context/datasets/${encodeURIComponent(source.dataset)}/documents/${encodeURIComponent(source.document)}?${query.toString()}`;
}

function Feedback({ onRate }: { onRate: (rating: 'up' | 'down', comment?: string) => Promise<void> }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [state, setState] = useState<'idle' | 'commenting' | 'sent'>('idle');
  const [comment, setComment] = useState('');
  if (state === 'sent') return <Caption1 className={styles.muted}>{t('chat.feedback.thanks')}</Caption1>;
  return (
    <div className={styles.row} role="group" aria-label={t('chat.feedback.title')}>
      <Tooltip content={t('chat.feedback.helpful')} relationship="label">
        <Button size="small" appearance="subtle" icon={<ThumbLikeRegular />} onClick={() => void onRate('up').then(() => setState('sent'))} />
      </Tooltip>
      <Tooltip content={t('chat.feedback.notHelpful')} relationship="label">
        <Button size="small" appearance="subtle" icon={<ThumbDislikeRegular />} onClick={() => setState('commenting')} />
      </Tooltip>
      {state === 'commenting' && (
        <>
          <Input size="small" value={comment} onChange={(_, d) => setComment(d.value)} aria-label={t('chat.feedback.comment')} placeholder={t('chat.feedback.comment')} />
          <Button size="small" onClick={() => void onRate('down', comment.trim() || undefined).then(() => setState('sent'))}>{t('chat.feedback.send')}</Button>
        </>
      )}
    </div>
  );
}

function RequestCard({ request, decide }: { request: PendingRequest; decide?: ((inboxId: string, decision: 'approve' | 'reject') => Promise<void>) | undefined }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const title = request.kind === 'approval' ? t('chat.approval.title') : t('chat.question.title');
  const act = async (decision: 'approve' | 'reject') => {
    if (!decide) return;
    setBusy(true);
    setError(null);
    try { await decide(request.inboxId, decision); } catch (e) { setError(e); } finally { setBusy(false); }
  };
  return (
    <Card className={styles.card} role="group" aria-label={title}>
      <Text weight="semibold"><PersonClockRegular aria-hidden /> {title}</Text>
      <Text>{request.kind === 'approval' ? request.title : request.prompt}</Text>
      {request.kind === 'approval' && request.details && <Caption1>{request.details}</Caption1>}
      {request.kind === 'approval' && (request.canDecide && decide ? (
        <div className={styles.row}>
          <Button appearance="primary" icon={<CheckmarkRegular />} disabled={busy} onClick={() => void act('approve')}>{t('chat.approval.approve')}</Button>
          <Button icon={<DismissRegular />} disabled={busy} onClick={() => void act('reject')}>{t('chat.approval.reject')}</Button>
        </div>
      ) : <Caption1>{t('chat.approval.waitingFor', { people: request.assignees.join(', ') })}</Caption1>)}
      {request.kind === 'input' && <Caption1>{t('chat.question.inInbox')}</Caption1>}
      {error !== null && <ErrorState error={error} compact />}
    </Card>
  );
}

let uploadSeq = 0;

export function Conversation({ transport, session: initialSession, history = [], greeting, showContent = false, onSession, sourceLink, openSource }: ConversationProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const stream = useRunStream(transport.resume);
  const { state } = stream;
  const [session, setSession] = useState(initialSession);
  const [turns, setTurns] = useState<Turn[]>(() => history.map((m) => ({
    role: m.role === 'user' ? 'user' : 'assistant', text: m.text, messageId: m.id, ...(m.attachments ? { attachments: m.attachments } : {}),
    ...(isCitations(m.citations) ? { citations: m.citations } : {}),
  })));
  const [text, setText] = useState('');
  const [uploads, setUploads] = useState<Upload[]>([]);
  const [lastTurn, setLastTurn] = useState<ChatTurn | null>(null);
  const [showReasoning, setShowReasoning] = useState(false);
  const [dragging, setDragging] = useState(false);
  const [kept, setKept] = useState<string | undefined>(undefined);
  const fileInput = useRef<HTMLInputElement>(null);
  const end = useRef<HTMLLIElement>(null);
  const active = isActive(state);

  // A new conversation learns its identifier from the run's first event.
  const started = state.events.find((e) => e.event === 'run.started');
  const startedSession = typeof started?.data.sessionId === 'string' ? started.data.sessionId : undefined;
  if (startedSession && startedSession !== session) setSession(startedSession);
  useEffect(() => {
    if (session && session !== initialSession) onSession?.(session);
  }, [session, initialSession, onSession]);

  // A finished answer joins the conversation once.
  const finished = !active && state.status !== 'idle' && state.content !== '' ? `${state.runId}:${state.messageId ?? ''}` : undefined;
  if (finished && finished !== kept) {
    setKept(finished);
    setTurns((ts) => [...ts, { role: 'assistant', text: state.content, ...(state.messageId ? { messageId: state.messageId } : {}), ...(state.citations ? { citations: state.citations } : {}) }]);
    announce(t('chat.answered'));
  }

  useEffect(() => { end.current?.scrollIntoView?.({ block: 'end' }); }, [turns.length, state.content]);

  const addFiles = (files: readonly File[]) => {
    if (!transport.upload || files.length === 0) return;
    for (const file of files) {
      const id = `u${(uploadSeq += 1)}`;
      const controller = new AbortController();
      setUploads((u) => [...u, { id, file, progress: 0, controller }]);
      transport.upload(file, (progress) => setUploads((u) => u.map((x) => (x.id === id ? { ...x, progress } : x))), controller.signal).then(
        (done) => setUploads((u) => u.map((x) => (x.id === id ? { ...x, progress: 1, done } : x))),
        (failed: unknown) => setUploads((u) => u.map((x) => (x.id === id ? { ...x, failed } : x))),
      );
    }
  };
  const uploading = uploads.some((u) => !u.done && !u.failed);

  const run = (turn: ChatTurn) => {
    setLastTurn(turn);
    stream.start(transport.send(turn, session));
  };
  const send = () => {
    const message = text.trim();
    if (message === '' || active || uploading) return;
    const attachments = uploads.filter((u) => u.done).map((u) => ({ blob: u.done!.blob, name: u.done!.name }));
    setTurns((ts) => [...ts, { role: 'user', text: message, ...(attachments.length ? { attachments } : {}) }]);
    setText('');
    setUploads([]);
    run({ text: message, ...(attachments.length ? { attachments } : {}) });
  };
  const stop = () => {
    stream.stop();
    if (session && transport.cancel) void transport.cancel(session).catch(() => undefined);
    announce(t('chat.stopped'));
  };
  const retry = () => {
    if (lastTurn) run(lastTurn);
  };

  return (
    <div className={styles.root}
      onDragOver={(e) => { if (transport.upload && e.dataTransfer?.types?.includes('Files')) { e.preventDefault(); setDragging(true); } }}
      onDragLeave={(e) => { if (e.currentTarget === e.target) setDragging(false); }}
      onDrop={(e) => { if (!transport.upload) return; e.preventDefault(); setDragging(false); addFiles([...(e.dataTransfer?.files ?? [])]); }}>
      <div className={styles.scroll}>
        <ol className={styles.log} aria-label={t('chat.messages')}>
          {turns.length === 0 && greeting && <li className={styles.answer}><MarkdownView>{greeting}</MarkdownView></li>}
          {turns.map((turn, i) => (turn.role === 'user' ? (
            <li key={i} className={styles.user}>
              <Text>{turn.text}</Text>
              {turn.attachments?.map((a) => <Caption1 key={a.name} block><AttachRegular aria-hidden /> {a.name}</Caption1>)}
            </li>
          ) : (
            <li key={i} className={styles.answer}>
              <MarkdownView>{turn.text}</MarkdownView>
              {turn.citations && <CitationChips citations={turn.citations} sourceLink={sourceLink} openSource={openSource} />}
              {turn.messageId && session && transport.feedback && (
                <Feedback onRate={(rating, comment) => transport.feedback!(session, turn.messageId!, rating, comment)} />
              )}
            </li>
          )))}
          {active && (
            <li className={styles.answer} aria-busy="true">
              {state.reasoning && (
                <div>
                  <Button size="small" appearance="subtle" icon={<BrainCircuitRegular />} aria-expanded={showReasoning} onClick={() => setShowReasoning((s) => !s)}>
                    {showReasoning ? t('chat.hideReasoning') : t('chat.showReasoning')}
                  </Button>
                  {showReasoning && <div className={styles.reasoning}>{state.reasoning}</div>}
                </div>
              )}
              {showContent && state.tools.length > 0 && (
                <ul className={styles.row} aria-label={t('chat.tools')} style={{ listStyleType: 'none', margin: 0, padding: 0 }}>
                  {state.tools.map((c) => <li key={c.toolCallId} className={styles.chip}><WrenchRegular aria-hidden />{t(`chat.tool.${c.status}`, { name: c.name })}</li>)}
                </ul>
              )}
              {state.content !== '' ? <MarkdownView>{state.content}</MarkdownView> : state.pending.length === 0 && <Caption1 className={styles.muted}>{t('chat.thinking')}</Caption1>}
              {state.pending.map((r) => <RequestCard key={r.requestId} request={r} decide={transport.decide} />)}
              {state.status === 'waiting' && state.pending.length === 0 && <Caption1>{t('chat.waiting')}</Caption1>}
            </li>
          )}
          {!active && (stream.failure !== null || state.status === 'failed' || state.status === 'expired') && (
            <li>
              {stream.failure !== null ? <ErrorState error={stream.failure} onRetry={retry} compact /> : (
                <div className={styles.row} role="alert">
                  <Text>{state.error?.message || t('chat.failed')}</Text>
                  {lastTurn && <Button size="small" onClick={retry}>{t('chat.retry')}</Button>}
                </div>
              )}
            </li>
          )}
          {state.status === 'cancelled' && <li><Caption1 className={styles.muted}>{t('chat.stoppedNote')}</Caption1></li>}
          <li ref={end} aria-hidden />
        </ol>
      </div>
      <div className={styles.composer}>
        <div className={styles.composerInner}>
          {uploads.length > 0 && (
            <ul className={styles.uploads} aria-label={t('chat.attachments')}>
              {uploads.map((u) => (
                <li key={u.id} className={styles.upload}>
                  <div className={styles.row}>
                    <Text size={200} truncate wrap={false} style={{ maxWidth: '160px' }}>{u.file.name}</Text>
                    <Caption1 className={styles.muted}>{formatBytes(u.file.size)}</Caption1>
                    <Tooltip content={t('chat.removeAttachment', { name: u.file.name })} relationship="label">
                      <Button size="small" appearance="transparent" icon={<DismissRegular />} onClick={() => { u.controller.abort(); setUploads((x) => x.filter((y) => y.id !== u.id)); }} />
                    </Tooltip>
                  </div>
                  {u.failed ? <Caption1 role="alert">{t('chat.uploadFailed')}</Caption1>
                    : <ProgressBar value={u.progress} max={1} aria-label={t('chat.uploading', { name: u.file.name })} />}
                </li>
              ))}
            </ul>
          )}
          <div className={styles.inputRow}>
            {transport.upload && (
              <>
                <Tooltip content={t('chat.attach')} relationship="label">
                  <Button appearance="subtle" icon={<AttachRegular />} onClick={() => fileInput.current?.click()} />
                </Tooltip>
                <input ref={fileInput} type="file" multiple hidden onChange={(e) => { addFiles([...(e.target.files ?? [])]); e.target.value = ''; }} />
              </>
            )}
            <Textarea className={styles.grow} value={text} resize="vertical" aria-label={t('chat.composer')} placeholder={t('chat.placeholder')}
              onChange={(_, d) => setText(d.value)}
              onPaste={(e) => { const files = [...(e.clipboardData?.files ?? [])]; if (files.length > 0 && transport.upload) { e.preventDefault(); addFiles(files); } }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); }
                if (e.key === 'ArrowUp' && text === '') {
                  const last = [...turns].reverse().find((x) => x.role === 'user');
                  if (last) { e.preventDefault(); setText(last.text); }
                }
              }} />
            {active ? (
              <Button icon={<StopRegular />} onClick={stop}>{t('chat.stop')}</Button>
            ) : (
              <Button appearance="primary" icon={<SendRegular />} disabled={text.trim() === '' || uploading} onClick={send}>{t('chat.send')}</Button>
            )}
          </div>
        </div>
      </div>
      {dragging && <div className={styles.dropping}><Text weight="semibold">{t('chat.dropHere')}</Text></div>}
    </div>
  );
}
