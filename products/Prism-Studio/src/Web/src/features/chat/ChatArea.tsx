// An app's chat in Studio (design 12, section 6.6): the person's conversations on the left, collapsible, and the conversation in the centre.
// A new conversation takes its identifier from its first answer, and the address follows it. Each conversation of the person's can be
// renamed, pinned (pinned ones come first) or deleted with its transcript, after asking.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ChatRegular, DeleteRegular, EditRegular, PanelLeftContractRegular, PanelLeftExpandRegular, PinOffRegular, PinRegular } from '@fluentui/react-icons';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Route, Routes, useNavigate, useParams } from 'react-router';
import { api, buildRequest, upload } from '@/api/client';
import { key } from '@/api/keys';
import type { Attachment } from '@/api/pending';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { ActionMenu } from '@/ui/Menus';
import { Page } from '@/ui/Page';
import { Button, Field, Input, makeStyles, Text, tokens, Tooltip } from '@/ui/primitives';
import { ErrorState, SkeletonBlock, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { contextSourceLink, Conversation, type ChatTransport } from './Conversation';

const useStyles = makeStyles({
  root: { display: 'grid', height: '100%', minHeight: 0 },
  sessions: { borderRight: `1px solid ${tokens.colorNeutralStroke2}`, display: 'grid', gridTemplateRows: 'auto 1fr', minHeight: 0 },
  head: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, padding: tokens.spacingHorizontalS },
  grow: { flexGrow: 1, minWidth: 0 },
  list: { listStyleType: 'none', margin: 0, padding: tokens.spacingHorizontalXS, overflowY: 'auto', display: 'grid', alignContent: 'start', gap: '2px' },
  item: { width: '100%', justifyContent: 'start', textAlign: 'start', display: 'grid', justifyItems: 'start' },
  entry: { display: 'flex', alignItems: 'center', gap: '2px', minWidth: 0 },
  // The page's heading for assistive technology; the conversation is what is seen.
  hidden: { position: 'absolute', width: '1px', height: '1px', overflow: 'hidden', clipPath: 'inset(50%)', whiteSpace: 'nowrap', margin: 0 },
});

export function chatTransport(workspace: string, app: string): ChatTransport {
  const base = `/api/v1/workspaces/${encodeURIComponent(workspace)}/apps/${encodeURIComponent(app)}`;
  return {
    send: (turn, session) => () => buildRequest(`${base}/sessions/${encodeURIComponent(session ?? 'new')}/messages`, {
      method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' }, body: JSON.stringify(turn),
    }),
    resume: (runId, lastEventId) => buildRequest(`/api/v1/workspaces/${encodeURIComponent(workspace)}/runs/${encodeURIComponent(runId)}/events`, {
      headers: { Accept: 'text/event-stream', ...(lastEventId ? { 'Last-Event-ID': lastEventId } : {}) },
    }),
    cancel: async (session) => {
      await api.POST('/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}:cancel', { params: { path: { workspace, app, session } } });
    },
    feedback: async (session, messageId, rating, comment) => {
      await api.POST('/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/feedback', {
        params: { path: { workspace, app, session } }, body: { messageId, rating, ...(comment ? { comment } : {}) },
      });
    },
    decide: async (inboxId, decision) => {
      await api.POST('/api/v1/workspaces/{workspace}/inbox/{id}/decision', { params: { path: { workspace, id: inboxId } }, body: { decision } });
    },
    upload: (file, onProgress, signal) => upload<Attachment>(`${base}/attachments`, file, onProgress, signal),
  };
}

function Chat() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const { app = '', session } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const [collapsed, setCollapsed] = useState(false);
  const [renaming, setRenaming] = useState<{ id: string; title: string } | null>(null);
  const [title, setTitle] = useState('');
  const [deleting, setDeleting] = useState<{ id: string; title: string } | null>(null);
  const notify = useNotify();
  const transport = useMemo(() => chatTransport(ws, app), [ws, app]);
  const item = useQuery({
    queryKey: key(ws, 'apps', 'item', app),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}', { signal, params: { path: { workspace: ws, app } } })).data!,
  });
  const sessions = useQuery({
    queryKey: key(ws, 'sessions', app),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/sessions', { signal, params: { path: { workspace: ws, app }, query: { limit: 100 } } })).data!,
  });
  const history = useQuery({
    queryKey: key(ws, 'sessions', app, session ?? 'new', 'messages'),
    enabled: session !== undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}/messages', {
      signal, params: { path: { workspace: ws, app, session: session! }, query: { limit: 200 } },
    })).data!,
    staleTime: Infinity,
  });

  const sessionPath = (id: string) => ({ workspace: ws, app, session: id });
  const change = async (id: string, body: { title?: string; pinned?: boolean }) => {
    await api.PATCH('/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}', { params: { path: sessionPath(id) }, body });
    await client.invalidateQueries({ queryKey: key(ws, 'sessions', app) });
  };

  if (item.error) return <Page title={t('area.apps.title')}><ErrorState error={item.error} onRetry={() => void item.refetch()} /></Page>;
  const name = item.data?.name ?? app;
  return (
    <div className={styles.root} style={{ gridTemplateColumns: collapsed ? 'auto 1fr' : '280px 1fr' }}>
      <nav className={styles.sessions} aria-label={t('chat.conversations')}>
        <div className={styles.head}>
          {!collapsed && <Text weight="semibold" className={styles.grow} truncate wrap={false}>{name}</Text>}
          <Tooltip content={collapsed ? t('chat.showConversations') : t('chat.hideConversations')} relationship="label">
            <Button appearance="subtle" icon={collapsed ? <PanelLeftExpandRegular /> : <PanelLeftContractRegular />} onClick={() => setCollapsed((c) => !c)} />
          </Tooltip>
        </div>
        {!collapsed && (
          <ul className={styles.list}>
            <li><Button className={styles.item} icon={<AddRegular />} onClick={() => navigate(`/w/${ws}/apps/${app}/chat`)}>{t('chat.new')}</Button></li>
            {sessions.isPending ? <li><SkeletonRows rows={3} label={t('app.loading')} /></li> : (sessions.data?.items ?? []).map((s) => (
              <li key={s.id} className={styles.entry}>
                <Button className={styles.item} appearance={s.id === session ? 'secondary' : 'subtle'} icon={s.pinned ? <PinRegular /> : <ChatRegular />} aria-current={s.id === session ? 'page' : undefined}
                  onClick={() => navigate(`/w/${ws}/apps/${app}/chat/${s.id}`)}>
                  <Text truncate wrap={false}>{s.title}</Text>
                  <Text size={200}>{s.pinned ? `${t('apps.sessions.pinned')} · ` : ''}{formatRelative(s.lastMessageAt)}</Text>
                </Button>
                <ActionMenu label={t('apps.sessions.actions')} actions={[
                  { id: 'rename', label: t('apps.sessions.rename'), icon: <EditRegular />, onSelect: () => { setTitle(s.title); setRenaming({ id: s.id, title: s.title }); } },
                  { id: 'pin', label: s.pinned ? t('apps.sessions.unpin') : t('apps.sessions.pin'), icon: s.pinned ? <PinOffRegular /> : <PinRegular />,
                    onSelect: () => { change(s.id, { pinned: !s.pinned }).catch((e: unknown) => notify.error(e)); } },
                  { id: 'delete', label: t('apps.sessions.delete'), icon: <DeleteRegular />, danger: true, onSelect: () => setDeleting({ id: s.id, title: s.title }) },
                ]} />
              </li>
            ))}
          </ul>
        )}
      </nav>
      <section aria-label={t('chat.title', { name })} style={{ minHeight: 0, position: 'relative' }}>
        <h1 className={styles.hidden}>{t('chat.title', { name })}</h1>
        {session !== undefined && history.isPending ? <SkeletonBlock lines={6} label={t('app.loading')} /> : history.error ? <ErrorState error={history.error} /> : (
          <Conversation key={session ?? 'new'} transport={transport} session={session} history={history.data?.items ?? []}
            showContent={atLeast(workspace.role, 'builder')}
            sourceLink={(source) => contextSourceLink(ws, source)}
            openSource={(href) => void navigate(href)}
            onSession={(id) => {
              void client.invalidateQueries({ queryKey: key(ws, 'sessions', app) });
              // The conversation keeps its state; the address records it for a reload or a link.
              window.history.replaceState(window.history.state, '', `/w/${ws}/apps/${app}/chat/${id}`);
            }} />
        )}
      </section>
      <FormDialog open={renaming !== null} title={t('apps.sessions.renameTitle')} submitLabel={t('apps.sessions.rename')}
        submitDisabled={title.trim() === '' || title.trim() === renaming?.title} onClose={() => setRenaming(null)}
        onSubmit={async () => { if (renaming) await change(renaming.id, { title: title.trim() }); }}>
        <Field label={t('apps.sessions.title')} required><Input value={title} maxLength={200} onChange={(_, d) => setTitle(d.value)} /></Field>
      </FormDialog>
      <ConfirmDialog open={deleting !== null} title={t('apps.sessions.deleteTitle', { title: deleting?.title ?? '' })} confirmLabel={t('apps.sessions.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          if (!deleting) return;
          await api.DELETE('/api/v1/workspaces/{workspace}/apps/{app}/sessions/{session}', { params: { path: sessionPath(deleting.id) } });
          client.removeQueries({ queryKey: key(ws, 'sessions', app, deleting.id, 'messages') });
          await client.invalidateQueries({ queryKey: key(ws, 'sessions', app) });
          if (deleting.id === session) navigate(`/w/${ws}/apps/${app}/chat`, { replace: true });
        }}>
        <Text>{t('apps.sessions.deleteBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}

export default function ChatArea() {
  return (
    <Routes>
      <Route index element={<Chat />} />
      <Route path=":session" element={<Chat />} />
    </Routes>
  );
}
