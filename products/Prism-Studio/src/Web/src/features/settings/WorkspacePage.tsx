// The workspace (design 12, section 6.12): its name; its state and provisioning by component, a component not yet in effect with its reason
// and Retry; the workspace as a package, exported and imported by an administrator or the owner (WorkspacePackage); and, for the owner, Delete:
// a dialog that names what goes, asks for the workspace's name, and then follows the deletion as an operation until the workspace is gone.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowClockwiseRegular, DeleteRegular } from '@fluentui/react-icons';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { api, request } from '@/api/client';
import type { Workspace } from '@/api/pending';
import { key } from '@/api/keys';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { TypeToConfirmDialog } from '@/ui/Dialogs';
import { Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, ProgressBar, Subtitle2, Text, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { WorkspacePackage } from './WorkspacePackage';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const deletionSteps = 5;

/** How often a deletion is read while it runs; tests shorten it. */
export const deletionTiming = { pollMs: 1500 };

function Deletion({ ws, onDone }: { ws: string; onDone: () => void }) {
  const { t } = useTranslation();
  const progress = useQuery({
    queryKey: key(ws, 'provisioning', 'deletion'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/provisioning', { signal, params: { path: { workspace: ws } } })).data!,
    refetchInterval: (q) => (q.state.data?.operation?.state === 'completed' ? false : deletionTiming.pollMs),
  });
  const operation = progress.data?.operation;
  const finished = operation?.state === 'completed';
  useEffect(() => { if (finished) onDone(); }, [finished, onDone]);
  return (
    <MessageBar intent={finished ? 'success' : 'warning'} layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>{finished ? t('settings.workspacePage.deleted') : t('settings.workspacePage.deleting')}</MessageBarTitle>
        <ProgressBar value={(operation?.steps.length ?? 0) / deletionSteps} max={1} aria-label={t('settings.workspacePage.deletionProgress')} />
        <Caption1 role="status">{(operation?.steps ?? []).map((s) => t(`settings.workspacePage.step.${['apps', 'runs', 'components', 'data', 'deleted'].includes(s.step) ? (s.step as 'apps') : 'other'}`)).join(' · ')}</Caption1>
      </MessageBarBody>
    </MessageBar>
  );
}

export default function WorkspacePage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const isOwner = atLeast(workspace.role, 'owner');
  const canChange = atLeast(workspace.role, 'admin');
  // The workspace's own route is served for DELETE and pending for GET and PATCH, so its types do not combine: it is called directly.
  const path = `/api/v1/workspaces/${encodeURIComponent(ws)}`;
  const item = useQuery({
    queryKey: key(ws, 'workspaces', 'item'),
    queryFn: async ({ signal }) => (await (await request(path, { signal })).json()) as Workspace,
  });
  const provisioning = useQuery({
    queryKey: key(ws, 'provisioning', 'state'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/provisioning', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const [name, setName] = useState<string | null>(null);
  const [deleting, setDeleting] = useState(false);
  const [followed, setFollowed] = useState(false);
  const rename = useMutation({
    mutationFn: async (next: string) => (await (await request(path, { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: next }) })).json()) as Workspace,
    onSuccess: () => { setName(null); void client.invalidateQueries({ queryKey: key(ws, 'workspaces') }); notify.success(t('settings.workspacePage.renamed')); },
  });
  const retry = useMutation({
    mutationFn: async () => { await api.POST('/api/v1/workspaces/{workspace}/provisioning:retry', { params: { path: { workspace: ws } } }); },
    onSuccess: () => { void provisioning.refetch(); },
  });

  if (item.error) return <ErrorState error={item.error} onRetry={() => void item.refetch()} />;
  if (!item.data) return <SkeletonBlock lines={4} label={t('app.loading')} />;
  const current = name ?? item.data.name;
  const targets = provisioning.data?.targets ?? [];
  const pending = targets.filter((x) => x.state !== 'applied');

  return (
    <div className={styles.grid}>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('settings.workspacePage.title')}</Subtitle2>
        <form className={styles.row} onSubmit={(e) => { e.preventDefault(); if (current.trim() && current !== item.data.name) rename.mutate(current.trim()); }}>
          <Field label={t('settings.workspacePage.name')} style={{ flexGrow: 1 }}><Input value={current} disabled={!canChange} onChange={(_, d) => setName(d.value)} /></Field>
          {canChange && <Button type="submit" disabled={rename.isPending || current.trim() === '' || current === item.data.name}>{t('settings.workspacePage.save')}</Button>}
        </form>
        {rename.error && <ErrorState error={rename.error} compact />}
        <div className={styles.item}><Text>{t('settings.workspacePage.state')}</Text>{asStatus(String(item.data.state)) && <StatusBadge status={asStatus(String(item.data.state))!} />}</div>
      </Card>
      <Card className={styles.card} role="region" aria-label={t('settings.workspacePage.provisioning')}>
        <Subtitle2 as="h2">{t('settings.workspacePage.provisioning')}</Subtitle2>
        {provisioning.isPending ? <SkeletonBlock lines={2} label={t('app.loading')} /> : targets.length === 0 ? <Text className={styles.muted}>{t('settings.workspacePage.allInEffect')}</Text> : (
          <ul className={styles.list}>
            {targets.map((x) => (
              <li key={x.target} className={styles.item}>
                <Text weight="semibold">{x.target}</Text>
                {x.state === 'applied' ? <StatusBadge status="active" label={t('settings.workspacePage.inEffect')} />
                  : <span><StatusBadge status="notInEffect" /> <Caption1 className={styles.muted}>{x.lastError ?? t('settings.workspacePage.waiting')}{x.nextAttemptAt ? ` · ${t('settings.workspacePage.nextAttempt', { when: formatRelative(x.nextAttemptAt) })}` : ''}</Caption1></span>}
              </li>
            ))}
          </ul>
        )}
        {canChange && pending.length > 0 && <span><Button icon={<ArrowClockwiseRegular />} disabled={retry.isPending} onClick={() => retry.mutate()}>{t('settings.workspacePage.retry')}</Button></span>}
      </Card>
      {canChange && <WorkspacePackage workspace={ws} />}
      {isOwner && (
        <Card className={styles.card}>
          <Subtitle2 as="h2">{t('settings.workspacePage.danger')}</Subtitle2>
          {followed ? <Deletion ws={ws} onDone={() => { notify.success(t('settings.workspacePage.deleted')); navigate('/workspaces'); }} /> : (
            <>
              <Text>{t('settings.workspacePage.deleteIntro')}</Text>
              <span><Button icon={<DeleteRegular />} onClick={() => setDeleting(true)}>{t('settings.workspacePage.delete')}</Button></span>
            </>
          )}
        </Card>
      )}
      <TypeToConfirmDialog open={deleting} expected={item.data.name} title={t('settings.workspacePage.deleteTitle', { name: item.data.name })} confirmLabel={t('settings.workspacePage.delete')}
        onClose={() => setDeleting(false)}
        onConfirm={async () => {
          await request(path, { method: 'DELETE' });
          setFollowed(true);
        }}>
        <Text>{t('settings.workspacePage.deleteBody')}</Text>
        <ul>
          {(['apps', 'runs', 'data', 'members'] as const).map((k) => <li key={k}><Text>{t(`settings.workspacePage.goes.${k}`)}</Text></li>)}
        </ul>
      </TypeToConfirmDialog>
    </div>
  );
}
