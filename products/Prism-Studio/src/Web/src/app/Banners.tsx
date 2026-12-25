// The banners under the top bar (design 12, sections 4.1 and 7): a degraded component, read every 60 s from the system's health; a workspace
// that is not active; the browser being offline. Dismissible unless it blocks work. The banner's own code loads only when one is shown.
import { useQuery } from '@tanstack/react-query';
import { lazy, Suspense, useState, useSyncExternalStore } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { SessionExpiry } from './SessionExpiry';
import type { CurrentWorkspace } from './session';

export const healthIntervalMs = 60_000;

const Banner = lazy(() => import('@/ui/Banner'));

interface Component {
  id: string;
  name?: string;
  status?: string;
}

function HealthBanner({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const [dismissed, setDismissed] = useState<string | null>(null);
  const health = useQuery({
    queryKey: key(workspace, 'system', 'health'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/system/health', { signal, params: { path: { workspace } } })).data,
    refetchInterval: healthIntervalMs,
    retry: false,
  });
  const data = health.data;
  if (!data || data.status === 'healthy') return null;
  const affected = (data.components as Component[]).filter((c) => c.status !== 'healthy').map((c) => c.name ?? c.id);
  const signature = `${data.status}:${affected.join(',')}`;
  if (dismissed === signature) return null;
  return (
    <Banner intent={data.status === 'unhealthy' ? 'error' : 'warning'} title={t('banner.degraded', { components: affected.join(', ') })}
      body={t('banner.degradedBody')} onDismiss={() => setDismissed(signature)} dismissLabel={t('common.dismiss')} />
  );
}

function subscribeOnline(onChange: () => void) {
  window.addEventListener('online', onChange);
  window.addEventListener('offline', onChange);
  return () => {
    window.removeEventListener('online', onChange);
    window.removeEventListener('offline', onChange);
  };
}

function OfflineBanner() {
  const { t } = useTranslation();
  const online = useSyncExternalStore(subscribeOnline, () => navigator.onLine, () => true);
  if (online) return null;
  return <Banner intent="warning" title={t('banner.offline')} body={t('banner.offlineBody')} />;
}

const stateText = {
  provisioning: 'banner.workspace.provisioning',
  suspended: 'banner.workspace.suspended',
  deleting: 'banner.workspace.deleting',
} as const;

function WorkspaceStateBanner({ workspace }: { workspace: CurrentWorkspace }) {
  const { t } = useTranslation();
  if (workspace.state === undefined || workspace.state === 'active') return null;
  return <Banner intent={workspace.state === 'provisioning' ? 'info' : 'warning'} title={t(stateText[workspace.state], { name: workspace.name })} />;
}

export function Banners({ workspace }: { workspace: CurrentWorkspace | null }) {
  return (
    <Suspense fallback={null}>
      <SessionExpiry />
      <OfflineBanner />
      {workspace && <WorkspaceStateBanner workspace={workspace} />}
      {workspace && <HealthBanner workspace={workspace.slug} />}
    </Suspense>
  );
}
