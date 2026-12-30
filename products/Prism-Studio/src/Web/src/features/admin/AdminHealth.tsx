// Health in Admin (design 12, section 6.13): the deployment's components and the checks of the deployment as a whole, read by the operator's
// own routes, whether or not they belong to a workspace. A workspace's own checks are on that workspace's Operate page. A server from before
// those routes answers 404: health is then read through a workspace the operator belongs to, which is said, and an operator who belongs to
// none is told why there is nothing to read.
import { useTranslation } from 'react-i18next';
import { isMissingRoute, useOperatorComponents, useOperatorHealth } from '@/api/hooks/system';
import { useSignedIn, useWorkspace } from '@/lib/session';
import { Caption1, makeStyles, tokens } from '@/ui/primitives';
import { EmptyState } from '@/ui/States';
import { SystemHealth } from '@/ui/SystemHealth';

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3, display: 'block', marginBlockEnd: tokens.spacingVerticalL },
});

export function AdminHealth() {
  const { t } = useTranslation();
  const styles = useStyles();
  const mine = useSignedIn().workspaces;
  const last = useWorkspace()?.slug;
  // Only for a server without the operator's routes: the workspace of the last visit, or the first.
  const fallback = (mine.find((w) => w.slug === last) ?? mine[0])?.slug;
  const health = useOperatorHealth(fallback);
  const listed = useOperatorComponents(fallback);
  if (fallback === undefined && isMissingRoute(health.error)) return <EmptyState title={t('admin.health.noWorkspace')} body={t('admin.health.noWorkspaceBody')} />;
  const through = mine.find((w) => w.slug === health.data?.through);
  return (
    <div>
      {through !== undefined && <Caption1 className={styles.muted}>{t('admin.health.through', { name: through.name })}</Caption1>}
      <SystemHealth data={health.data?.health} isLoading={health.isPending} error={health.error ?? undefined} onRetry={() => void health.refetch()}
        refreshing={health.isFetching} onRefresh={() => { void health.refetch(); void listed.refetch(); }}
        nameOf={(id) => listed.data?.find((c) => c.id === id)?.name ?? id} namesError={listed.error ?? undefined} />
    </div>
  );
}
