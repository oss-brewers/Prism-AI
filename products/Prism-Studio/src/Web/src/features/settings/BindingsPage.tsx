// Context bindings (design 12, section 6.12; design 08, section 2.3): the workspace's connections to the context component with their
// state, each checked on demand.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { PlugConnectedRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useRequiredWorkspace } from '@/lib/session';
import { Badge, Button, Caption1, Card, makeStyles, Text, tokens } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS, maxWidth: '720px' },
  card: { display: 'flex', gap: tokens.spacingHorizontalM, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
});

/** A binding's state as the server words it (T10.1): its check's outcome, or unknown before the first. */
type BindingState = 'reachable' | 'unreachable' | 'unsupported' | 'unknown';

export default function BindingsPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const bindings = useQuery({ queryKey: key(ws, 'context', 'bindings'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/context-bindings', { signal, params: { path: { workspace: ws } } })).data! });
  const [checks, setChecks] = useState<Record<string, { ok: boolean; text: string }>>({});
  const check = useMutation({
    mutationFn: async (binding: string) => ({ binding, r: (await api.POST('/api/v1/workspaces/{workspace}/context-bindings/{binding}:check', { params: { path: { workspace: ws, binding } } })).data! }),
    onSuccess: ({ binding, r }) => {
      setChecks((c) => ({ ...c, [binding]: { ok: r.ok, text: r.ok ? t('settings.bindingsPage.ok', { version: r.version ?? '' }) : (r.message ?? t('settings.bindingsPage.failed')) } }));
      void client.invalidateQueries({ queryKey: key(ws, 'context', 'bindings') });
    },
  });
  if (bindings.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (bindings.error) return <ErrorState error={bindings.error} onRetry={() => void bindings.refetch()} />;
  if ((bindings.data?.items ?? []).length === 0) return <EmptyState title={t('context.noBinding')} body={t('context.noBindingBody')} compact />;
  return (
    <ul className={styles.list} aria-label={t('settings.bindings')}>
      {bindings.data!.items.map((b) => (
        <li key={b.id}>
          <Card className={styles.card} role="group" aria-label={b.name}>
            <span>
              <Text weight="semibold">{b.name}</Text>{' '}
              <Badge appearance="tint" color={b.state === 'reachable' ? 'success' : b.state === 'unknown' ? 'informative' : 'danger'}>{t(`settings.bindingsPage.state.${b.state as BindingState}`)}</Badge>
              <Caption1 block>{[b.url, b.version ? t('settings.bindingsPage.version', { version: b.version }) : ''].filter(Boolean).join(' · ')}</Caption1>
              {checks[b.id] && <Caption1 block role="status">{checks[b.id]!.text}</Caption1>}
            </span>
            <Button icon={<PlugConnectedRegular />} disabled={check.isPending} onClick={() => check.mutate(b.id)}>{t('settings.bindingsPage.check')}</Button>
          </Card>
        </li>
      ))}
    </ul>
  );
}
