// An app (design 12, section 6.5): its tabs. Overview: what it runs and how to reach it (the link, the embed snippet, an API example with a
// key placeholder) and its recent runs. Runs and Sessions: its own. Triggers: its schedules, its webhook or its event, as its kind and
// design have them. Channels: the chat platforms an app of kind channel answers on. Access: keys and embed tokens. Settings: its name, and
// Disable. Set live picks a version of its design with the difference from the live one and the history, and rolls back to an earlier one
// the same way. Run starts it with an input and follows the run; Delete asks first, naming what goes with it.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ChatRegular, CopyRegular, LiveRegular, PlayRegular } from '@fluentui/react-icons';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Link as RouterLink, Route, Routes, useLocation, useNavigate, useParams } from 'react-router';
import { asApp } from '@/api/apps';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import type { App, Page as Paged, RunSummary } from '@/api/pending';
import { formatDateTime, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { CodeBlock } from '@/ui/CodeBlock';
import { DesignKindLabel } from '@/ui/DesignKind';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Button, Caption1, Card, Field, Input, makeStyles, Subtitle2, Tab, TabList, Text, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { AccessTab } from './AccessTab';
import { ChannelsTab } from './ChannelsTab';
import { canRunFromPage, RunAppDialog } from './RunAppDialog';
import { SetLiveDialog } from './SetLiveDialog';
import { hasTriggers, TriggersTab } from './TriggersTab';

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXS },
  item: { display: 'flex', gap: tokens.spacingHorizontalM, alignItems: 'center', justifyContent: 'space-between' },
  muted: { color: tokens.colorNeutralForeground3 },
  form: { display: 'grid', gap: tokens.spacingVerticalM, maxWidth: '480px' },
});

const tabs = ['overview', 'runs', 'sessions', 'triggers', 'channels', 'access', 'settings'] as const;
type TabId = (typeof tabs)[number];

/** The tabs an app has: sessions for a chat, triggers where its kind or design has one, channels for kind channel. */
export function tabsOf(app: App): readonly TabId[] {
  return tabs.filter((tab) => (tab !== 'sessions' || app.kind === 'chat') && (tab !== 'triggers' || hasTriggers(app)) && (tab !== 'channels' || app.kind === 'channel'));
}

type AppView = ReturnType<typeof asApp>;

/** The answer of a change of the app carries no form (`input`): the one read with the app stays until the app is read again. */
function keepInput(updated: AppView): (old: AppView | undefined) => AppView {
  return (old) => (old?.input && old.liveVersion === updated.liveVersion ? { ...updated, input: old.input } : updated);
}

function useApp(ws: string, app: string) {
  return useQuery({
    queryKey: key(ws, 'apps', 'item', app),
    queryFn: async ({ signal }) => asApp((await api.GET('/api/v1/workspaces/{workspace}/apps/{app}', { signal, params: { path: { workspace: ws, app } } })).data!),
  });
}

function useRuns(ws: string, app: string) {
  return useQuery({
    queryKey: key(ws, 'runs', 'list', { app }),
    // The served list's shape, read as the refined one the screens are written against (T11.1).
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/runs', { signal, params: { path: { workspace: ws }, query: { app, limit: 50 } } })).data! as unknown as Paged<RunSummary>,
  });
}

function RunList({ runs, ws }: { runs: readonly RunSummary[]; ws: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  if (runs.length === 0) return <Text className={styles.muted}>{t('apps.runs.none')}</Text>;
  return (
    <ul className={styles.list} aria-label={t('apps.tab.runs')}>
      {runs.map((r) => (
        <li key={r.id} className={styles.item}>
          <RouterLink to={`/w/${ws}/runs/${r.id}`}>{t('apps.runs.run', { id: r.id })}</RouterLink>
          <span className={styles.row}>
            {asStatus(r.status) && <StatusBadge status={asStatus(r.status)!} />}
            <Caption1 className={styles.muted}>{t('apps.runs.version', { version: r.version ?? '—' })} · {formatRelative(r.startedAt)}</Caption1>
          </span>
        </li>
      ))}
    </ul>
  );
}

/** How to reach the app: its address in Studio, an embed snippet, and a call by API with a key's placeholder. */
export function reachOf(app: App, ws: string, origin: string): { link: string; embed: string; api: string } {
  const link = `${origin}/w/${ws}/apps/${app.slug}${app.kind === 'chat' ? '/chat' : ''}`;
  const embed = `<iframe src="${origin}/embed.html?token=<embed-token>" title="${app.name}" style="width:100%;height:640px;border:0"></iframe>`;
  const api = [
    `curl -X POST ${origin}/api/v1/workspaces/${ws}/apps/${app.slug}/runs \\`,
    '  -H "Authorization: Bearer <api-key>" \\',
    '  -H "Content-Type: application/json" \\',
    `  -d '{ "input": { "text": "Hello" }, "wait": "PT30S" }'`,
  ].join('\n');
  return { link, embed, api };
}

function Overview({ app, ws }: { app: App; ws: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const notify = useNotify();
  const runs = useRuns(ws, app.slug);
  const reach = reachOf(app, ws, window.location.origin);
  return (
    <div className={styles.grid}>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('apps.overview.runsWhat')}</Subtitle2>
        <div className={styles.row}>
          <DesignKindLabel kind={app.design.kind} />
          <RouterLink to={`/w/${ws}/solutions/${app.design.solution}/designs/${app.design.slug}`}>{app.design.slug}</RouterLink>
        </div>
        <Text>{app.liveVersion !== undefined ? t('apps.liveVersion', { version: app.liveVersion }) : t('apps.notLive')}</Text>
        <Text>{t(`apps.kind.${app.kind}`)} · {app.enabled ? t('status.enabled') : t('status.disabled')}</Text>
      </Card>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('apps.overview.reach')}</Subtitle2>
        <Field label={t('apps.overview.link')}>
          <div className={styles.row}>
            <Input value={reach.link} readOnly style={{ flexGrow: 1 }} />
            <Button icon={<CopyRegular />} onClick={() => { void navigator.clipboard?.writeText(reach.link); notify.success(t('common.copied')); }}>{t('common.copy')}</Button>
          </div>
        </Field>
        {app.kind === 'chat' && <><Caption1>{t('apps.overview.embed')}</Caption1><CodeBlock code={reach.embed} language="html" /></>}
        <Caption1>{t('apps.overview.api')}</Caption1>
        <CodeBlock code={reach.api} language="bash" />
      </Card>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('apps.overview.recent')}</Subtitle2>
        {runs.isPending ? <SkeletonRows rows={3} label={t('app.loading')} /> : runs.error ? <ErrorState error={runs.error} compact /> : <RunList runs={(runs.data?.items ?? []).slice(0, 5)} ws={ws} />}
      </Card>
    </div>
  );
}

function Sessions({ app, ws }: { app: App; ws: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const sessions = useQuery({
    queryKey: key(ws, 'sessions', app.slug),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/sessions', { signal, params: { path: { workspace: ws, app: app.slug }, query: { limit: 100 } } })).data!,
  });
  if (sessions.isPending) return <SkeletonRows rows={3} label={t('app.loading')} />;
  if (sessions.error) return <ErrorState error={sessions.error} onRetry={() => void sessions.refetch()} />;
  const items = sessions.data?.items ?? [];
  if (items.length === 0) return <EmptyState icon={ChatRegular} title={t('apps.sessions.none')} compact />;
  return (
    <ul className={styles.list} aria-label={t('apps.tab.sessions')}>
      {items.map((s) => (
        <li key={s.id} className={styles.item}>
          <RouterLink to={`/w/${ws}/apps/${app.slug}/chat/${s.id}`}>{s.title}</RouterLink>
          <Caption1 className={styles.muted}>{formatDateTime(s.lastMessageAt)}</Caption1>
        </li>
      ))}
    </ul>
  );
}

function Settings({ app, ws, canBuild }: { app: App; ws: string; canBuild: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [name, setName] = useState(app.name);
  const patch = useMutation({
    mutationFn: async (changes: { name?: string; enabled?: boolean }) => asApp((await api.PATCH('/api/v1/workspaces/{workspace}/apps/{app}', { params: { path: { workspace: ws, app: app.slug } }, body: changes })).data!),
    onSuccess: (updated) => {
      client.setQueryData(key(ws, 'apps', 'item', app.slug), keepInput(updated));
      void client.invalidateQueries({ queryKey: areaKey(ws, 'apps') });
      notify.success(t('apps.settings.saved'));
    },
  });
  return (
    <form className={styles.form} onSubmit={(e) => { e.preventDefault(); if (name.trim()) patch.mutate({ name: name.trim() }); }}>
      <Field label={t('apps.settings.name')}>
        <Input value={name} disabled={!canBuild} onChange={(_, d) => setName(d.value)} />
      </Field>
      {canBuild && <span><Button type="submit" appearance="primary" disabled={patch.isPending || name.trim() === '' || name.trim() === app.name}>{t('apps.settings.save')}</Button></span>}
      {patch.error && <ErrorState error={patch.error} compact />}
    </form>
  );
}

export function AppPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const client = useQueryClient();
  const { app: slug = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canBuild = atLeast(workspace.role, 'builder');
  const app = useApp(ws, slug);
  const runs = useRuns(ws, slug);
  const [settingLive, setSettingLive] = useState(false);
  const [disabling, setDisabling] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [running, setRunning] = useState(false);
  const notify = useNotify();
  const current: TabId = useMemo(() => tabs.find((tab) => location.pathname.endsWith(`/${tab}`)) ?? 'overview', [location.pathname]);

  if (app.error) return <Page title={t('area.apps.title')}><ErrorState error={app.error} onRetry={() => void app.refetch()} /></Page>;
  if (!app.data) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  const a = app.data;
  const toggle = async () => {
    const updated = asApp((await api.PATCH('/api/v1/workspaces/{workspace}/apps/{app}', { params: { path: { workspace: ws, app: a.slug } }, body: { enabled: !a.enabled } })).data!);
    client.setQueryData(key(ws, 'apps', 'item', a.slug), keepInput(updated));
    void client.invalidateQueries({ queryKey: areaKey(ws, 'apps') });
  };
  const remove = async () => {
    await api.DELETE('/api/v1/workspaces/{workspace}/apps/{app}', { params: { path: { workspace: ws, app: a.slug } } });
    notify.success(t('apps.delete.done', { name: a.name }));
    navigate(`/w/${ws}/apps`, { replace: true });
    client.removeQueries({ queryKey: key(ws, 'apps', 'item', a.slug) });
    void client.invalidateQueries({ queryKey: areaKey(ws, 'apps') });
  };
  const runnable = canRunFromPage(a) && a.enabled && a.liveVersion !== undefined;
  const shown = tabsOf(a);

  return (
    <Page title={a.name} breadcrumbs={[{ label: t('area.apps.title'), to: `/w/${ws}/apps` }]}
      state={<StatusBadge status={a.enabled ? 'enabled' : 'disabled'} />}
      primary={canBuild ? <Button appearance="primary" icon={<LiveRegular />} onClick={() => setSettingLive(true)}>{t('apps.setLive.action')}</Button> : undefined}
      secondary={a.kind === 'chat' && a.enabled ? <Button icon={<ChatRegular />} onClick={() => navigate(`/w/${ws}/apps/${a.slug}/chat`)}>{t('apps.chat')}</Button>
        : runnable ? <Button icon={<PlayRegular />} onClick={() => setRunning(true)}>{t('apps.run.action')}</Button> : undefined}
      more={canBuild ? [
        { id: 'toggle', label: a.enabled ? t('apps.disable') : t('apps.enable'), danger: a.enabled, onSelect: () => { if (a.enabled) setDisabling(true); else void toggle(); } },
        { id: 'delete', label: t('apps.delete.action'), danger: true, onSelect: () => setDeleting(true) },
      ] : []}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`/w/${ws}/apps/${a.slug}${d.value === 'overview' ? '' : `/${String(d.value)}`}`)}>
        {shown.map((tab) => <Tab key={tab} value={tab}>{t(`apps.tab.${tab}`)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Overview app={a} ws={ws} />} />
        <Route path="runs" element={runs.isPending ? <SkeletonRows rows={4} label={t('app.loading')} /> : runs.error ? <ErrorState error={runs.error} /> : <RunList runs={runs.data?.items ?? []} ws={ws} />} />
        <Route path="sessions" element={<Sessions app={a} ws={ws} />} />
        <Route path="triggers" element={hasTriggers(a) ? <TriggersTab app={a} canBuild={canBuild} /> : <Navigate to=".." replace />} />
        <Route path="channels" element={a.kind === 'channel' ? <ChannelsTab app={a} canRead={canBuild} canManage={atLeast(workspace.role, 'admin')} /> : <Navigate to=".." replace />} />
        <Route path="access" element={<AccessTab app={a} canManage={canBuild} />} />
        <Route path="settings" element={<Settings app={a} ws={ws} canBuild={canBuild} />} />
      </Routes>
      {settingLive && <SetLiveDialog app={a} onClose={() => setSettingLive(false)} />}
      {running && <RunAppDialog app={a} onClose={() => setRunning(false)} />}
      <ConfirmDialog open={deleting} title={t('apps.delete.title', { name: a.name })} confirmLabel={t('apps.delete.action')} danger onClose={() => setDeleting(false)} onConfirm={remove}>
        <Text>{t('apps.delete.body')}</Text>
        <Text>{t('apps.delete.runsStay')}</Text>
      </ConfirmDialog>
      <ConfirmDialog open={disabling} title={t('apps.disableTitle', { name: a.name })} confirmLabel={t('apps.disable')} danger onClose={() => setDisabling(false)} onConfirm={toggle}>
        <Text>{t('apps.disableBody')}</Text>
      </ConfirmDialog>
    </Page>
  );
}
