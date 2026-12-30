// Admin (design 12, section 6.13), for an operator only (the area's guard): every workspace with its state, owners, members and use, with
// Suspend, Resume and Delete; every account, and one account's page; the deployment's policy, read-only because it is configuration; use
// across workspaces, an unknown cost shown as such; health; and the directory (L08, section 3.2): the groups the identity providers sent,
// and the provisioning tokens they call Studio with.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes, useLocation, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { AdminWorkspace, UsageSum } from '@/api/pending';
import { asUsageSum } from '@/api/usage';
import { formatNumber } from '@/lib/format';
import { CodeBlock } from '@/ui/CodeBlock';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog, TypeToConfirmDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Button, Caption1, makeStyles, Tab, TabList, Text, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { AdminHealth } from './AdminHealth';
import { AdminUserPage, AdminUsers } from './AdminUsers';
import { DirectoryGroups } from './DirectoryGroups';
import { ProvisioningTokens } from './ProvisioningTokens';

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
  actions: { display: 'flex', gap: tokens.spacingHorizontalXS },
});

const cost = (u: { cost?: string | null; currency?: string } | undefined, unpriced = 0, t?: (k: 'admin.unknownCost', v: { calls: string }) => string) => {
  if (u?.cost === null || u?.cost === undefined || u.cost === '') return unpriced > 0 && t ? t('admin.unknownCost', { calls: formatNumber(unpriced) }) : '—';
  return formatNumber(Number(u.cost), { style: 'currency', currency: u.currency ?? 'GBP' });
};

function Workspaces() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const list = useQuery({ queryKey: key(outsideWorkspace, 'workspaces', 'admin'), queryFn: async ({ signal }) => {
    const page = (await api.GET('/api/v1/admin/workspaces', { signal, params: { query: { limit: 200 } } })).data!;
    return { ...page, items: page.items.map((w): AdminWorkspace => ({
      slug: w.slug, name: w.name, state: w.state, owners: w.owners, members: Number(w.members),
      // T11.3: this month's use from the gateway's ledger; an unknown cost stays null and its unpriced calls are counted.
      ...(w.usage ? { usage: { cost: w.usage.cost ?? null, currency: w.usage.currency, unpricedCalls: Number(w.usage.unpricedCalls ?? 0) } } : {}),
    })) };
  } });
  const [acting, setActing] = useState<{ kind: 'suspend' | 'delete'; ws: AdminWorkspace } | null>(null);
  const act = useMutation({
    mutationFn: async ({ kind, ws }: { kind: 'suspend' | 'resume' | 'delete'; ws: AdminWorkspace }) => {
      const path = { params: { path: { workspace: ws.slug } } };
      if (kind === 'suspend') await api.POST('/api/v1/admin/workspaces/{workspace}:suspend', { ...path, body: {} });
      else if (kind === 'resume') await api.POST('/api/v1/admin/workspaces/{workspace}:resume', path);
      else await api.DELETE('/api/v1/admin/workspaces/{workspace}', path);
      return { kind, ws };
    },
    onSuccess: ({ kind, ws }) => { void client.invalidateQueries({ queryKey: key(outsideWorkspace, 'workspaces') }); notify.success(t(`admin.done.${kind}`, { name: ws.name })); },
    onError: (e) => notify.error(e),
  });
  const columns: DataColumn<AdminWorkspace>[] = [
    { id: 'name', header: t('admin.column.name'), cell: (w) => <><Text weight="semibold">{w.name}</Text><Caption1 block>{w.slug}</Caption1></>, sortValue: (w) => w.name },
    { id: 'state', header: t('admin.column.state'), cell: (w) => (asStatus(w.state) ? <StatusBadge status={asStatus(w.state)!} /> : w.state), sortValue: (w) => w.state },
    { id: 'owners', header: t('admin.column.owners'), cell: (w) => w.owners.join(', ') },
    { id: 'members', header: t('admin.column.members'), cell: (w) => formatNumber(w.members), align: 'end', sortValue: (w) => w.members },
    { id: 'usage', header: t('admin.column.usage'), cell: (w) => cost(w.usage, w.usage?.unpricedCalls ?? 0, t as never), align: 'end', sortValue: (w) => Number(w.usage?.cost ?? -1) },
    {
      id: 'actions', header: t('admin.column.actions'), cell: (w) => (
        <span className={styles.actions}>
          {w.state === 'suspended'
            ? <Button size="small" disabled={act.isPending} onClick={() => act.mutate({ kind: 'resume', ws: w })} aria-label={t('admin.resumeNamed', { name: w.name })}>{t('admin.resume')}</Button>
            : <Button size="small" disabled={w.state !== 'active'} onClick={() => setActing({ kind: 'suspend', ws: w })} aria-label={t('admin.suspendNamed', { name: w.name })}>{t('admin.suspend')}</Button>}
          <Button size="small" disabled={w.state === 'deleting'} onClick={() => setActing({ kind: 'delete', ws: w })} aria-label={t('admin.deleteNamed', { name: w.name })}>{t('admin.delete')}</Button>
        </span>
      ),
    },
  ];
  return (
    <>
      <DataTable label={t('admin.workspaces')} columns={columns} rows={list.data?.items} getRowId={(w) => w.slug} isLoading={list.isPending} error={list.error}
        onRetry={() => void list.refetch()} empty={<EmptyState title={t('admin.none')} compact />} />
      <ConfirmDialog open={acting?.kind === 'suspend'} title={t('admin.suspendTitle', { name: acting?.ws.name ?? '' })} confirmLabel={t('admin.suspend')} danger
        onClose={() => setActing(null)} onConfirm={() => act.mutateAsync({ kind: 'suspend', ws: acting!.ws })}>
        <Text>{t('admin.suspendBody')}</Text>
      </ConfirmDialog>
      <TypeToConfirmDialog open={acting?.kind === 'delete'} expected={acting?.ws.slug ?? ''} title={t('admin.deleteTitle', { name: acting?.ws.name ?? '' })} confirmLabel={t('admin.delete')}
        onClose={() => setActing(null)} onConfirm={() => act.mutateAsync({ kind: 'delete', ws: acting!.ws })}>
        <Text>{t('admin.deleteBody')}</Text>
      </TypeToConfirmDialog>
    </>
  );
}

function DeploymentPolicy() {
  const { t } = useTranslation();
  const policy = useQuery({ queryKey: key(outsideWorkspace, 'policy', 'deployment'), queryFn: async ({ signal }) => (await api.GET('/api/v1/admin/policy', { signal })).data! });
  if (policy.error) return <ErrorState error={policy.error} />;
  if (!policy.data) return <SkeletonBlock lines={4} label={t('app.loading')} />;
  return (
    <section aria-label={t('admin.policy')}>
      <Text block>{t('admin.policyIntro')}</Text>
      <CodeBlock code={JSON.stringify(policy.data, null, 2)} language="json" />
    </section>
  );
}

function UsageAcross() {
  const { t } = useTranslation();
  // Each sum in the currency the gateway's ledger gave it; the calls and tokens beside the cost, so that a cost that is not known still says how much was used.
  const usage = useQuery({ queryKey: key(outsideWorkspace, 'usage', 'admin'), queryFn: async ({ signal }) => (await api.GET('/api/v1/admin/usage', { signal })).data!.items.map((sum): UsageSum & { currency: string } => ({ ...asUsageSum(sum), currency: sum.currency ?? 'USD' })) });
  const columns: DataColumn<UsageSum & { currency: string }>[] = [
    { id: 'workspace', header: t('admin.column.name'), cell: (r) => r.label, sortValue: (r) => r.label },
    { id: 'calls', header: t('admin.column.calls'), cell: (r) => formatNumber(r.calls), align: 'end', sortValue: (r) => r.calls },
    { id: 'tokens', header: t('admin.column.tokens'), cell: (r) => formatNumber(r.inputTokens + r.outputTokens), align: 'end', sortValue: (r) => r.inputTokens + r.outputTokens },
    { id: 'cost', header: t('admin.column.usage'), cell: (r) => cost({ cost: r.cost ?? null, currency: r.currency }, r.unpricedCalls, t as never), align: 'end', sortValue: (r) => Number(r.cost ?? -1) },
  ];
  return <DataTable label={t('admin.usage')} columns={columns} rows={usage.data} getRowId={(r) => r.key} isLoading={usage.isPending} error={usage.error} onRetry={() => void usage.refetch()} empty={<EmptyState title={t('admin.none')} compact />} />;
}

const tabs = ['workspaces', 'users', 'policy', 'usage', 'health', 'groups', 'provisioning'] as const;

export default function AdminArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const current = tabs.find((tab) => location.pathname.startsWith(`/admin/${tab}`)) ?? 'workspaces';
  return (
    <Page title={t('area.admin.title')}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`/admin/${String(d.value)}`)}>
        {tabs.map((tab) => <Tab key={tab} value={tab}>{t(`admin.tab.${tab}`)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Navigate to="workspaces" replace />} />
        <Route path="workspaces" element={<Workspaces />} />
        <Route path="users" element={<AdminUsers />} />
        <Route path="users/:user" element={<AdminUserPage />} />
        <Route path="policy" element={<DeploymentPolicy />} />
        <Route path="usage" element={<UsageAcross />} />
        <Route path="health" element={<AdminHealth />} />
        <Route path="groups" element={<DirectoryGroups />} />
        <Route path="provisioning" element={<ProvisioningTokens />} />
      </Routes>
    </Page>
  );
}
