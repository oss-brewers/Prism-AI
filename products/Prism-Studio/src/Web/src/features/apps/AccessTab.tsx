// An app's access (design 12, section 6.5): the people and groups that hold a role on it (L08, section 3.2), the keys that may call it and
// its embed tokens with the origins that may frame it. A new key or token is shown once, in its dialog alone, and dropped when the dialog
// closes (L10, section 12); Revoke asks first.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular, KeyRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { App } from '@/api/pending';
import { SharePanel } from '@/forms/SharePanel';
import { formatRelative } from '@/lib/format';
import { useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { Button, Caption1, Card, Field, Input, makeStyles, Subtitle2, Text, Textarea, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonRows } from '@/ui/States';
import { LauncherSnippet } from './LauncherSnippet';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
  muted: { color: tokens.colorNeutralForeground3 },
});

const originPattern = /^https?:\/\/[^\s/]+$/;

export function parseOrigins(text: string): { origins: string[]; invalid: string[] } {
  const lines = text.split(/[\n,]/).map((l) => l.trim().replace(/\/$/, '')).filter(Boolean);
  return { origins: lines.filter((l) => originPattern.test(l)), invalid: lines.filter((l) => !originPattern.test(l)) };
}

export function AccessTab({ app, canManage }: { app: App; canManage: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const keys = useQuery({
    queryKey: key(ws, 'keys', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/keys', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const tokens_ = useQuery({
    queryKey: key(ws, 'embed-tokens', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/embed-tokens', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const [making, setMaking] = useState<'key' | 'token' | null>(null);
  const [name, setName] = useState('');
  const [origins, setOrigins] = useState('');
  const [originError, setOriginError] = useState<string | undefined>(undefined);
  // The one-time value lives here until its dialog closes, and nowhere else.
  const [secret, setSecret] = useState<{ title: string; value: string; launcher?: boolean } | null>(null);
  const [revoking, setRevoking] = useState<{ kind: 'key' | 'token'; id: string; name: string } | null>(null);

  const makeKey = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/keys', { params: { path: { workspace: ws } }, body: { name: name.trim(), apps: [app.id] } })).data!,
    onSuccess: (made) => { setSecret({ title: t('apps.access.newKey'), value: made.value }); void client.invalidateQueries({ queryKey: key(ws, 'keys') }); },
  });
  const makeToken = useMutation({
    mutationFn: async (list: string[]) => (await api.POST('/api/v1/workspaces/{workspace}/embed-tokens', { params: { path: { workspace: ws } }, body: { name: name.trim(), app: app.id, origins: list } })).data!,
    onSuccess: (made) => { setSecret({ title: t('apps.access.newToken'), value: made.value, launcher: true }); void client.invalidateQueries({ queryKey: key(ws, 'embed-tokens') }); },
  });

  const appKeys = (keys.data ?? []).filter((k) => k.apps?.includes(app.id));
  const appTokens = (tokens_.data ?? []).filter((e) => e.app === app.id);
  const open = (kind: 'key' | 'token') => { setName(''); setOrigins(''); setOriginError(undefined); setMaking(kind); };

  return (
    <div className={styles.grid}>
      <Card className={styles.card} role="region" aria-label={t('sharing.heading')}>
        <Subtitle2 as="h2">{t('sharing.heading')}</Subtitle2>
        <SharePanel workspace={ws} resource={{ kind: 'app', id: app.id, name: app.name }} />
      </Card>
      <Card className={styles.card}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{t('apps.access.keys')}</Subtitle2>
          {canManage && <Button icon={<AddRegular />} onClick={() => open('key')}>{t('apps.access.makeKey')}</Button>}
        </div>
        {keys.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : keys.error ? <ErrorState error={keys.error} compact /> : appKeys.length === 0
          ? <Text className={styles.muted}>{t('apps.access.noKeys')}</Text> : (
            <ul className={styles.list} aria-label={t('apps.access.keys')}>
              {appKeys.map((k) => (
                <li key={k.id} className={styles.item}>
                  <span><Text weight="semibold"><KeyRegular aria-hidden /> {k.name}</Text><Caption1 block className={styles.muted}>{t('apps.access.keyLine', { prefix: k.prefix, name: k.createdBy, when: formatRelative(k.createdAt) })}</Caption1></span>
                  {canManage && <Button appearance="subtle" icon={<DeleteRegular />} aria-label={t('apps.access.revokeNamed', { name: k.name })} onClick={() => setRevoking({ kind: 'key', id: k.id, name: k.name })} />}
                </li>
              ))}
            </ul>
          )}
      </Card>
      <Card className={styles.card}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{t('apps.access.tokens')}</Subtitle2>
          {canManage && app.kind === 'chat' && <Button icon={<AddRegular />} onClick={() => open('token')}>{t('apps.access.makeToken')}</Button>}
        </div>
        {tokens_.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : tokens_.error ? <ErrorState error={tokens_.error} compact /> : appTokens.length === 0
          ? <Text className={styles.muted}>{t('apps.access.noTokens')}</Text> : (
            <ul className={styles.list} aria-label={t('apps.access.tokens')}>
              {appTokens.map((e) => (
                <li key={e.id} className={styles.item}>
                  <span><Text weight="semibold">{e.name}</Text><Caption1 block className={styles.muted}>{t('apps.access.origins', { origins: e.origins.join(', ') || '—' })}</Caption1></span>
                  {canManage && <Button appearance="subtle" icon={<DeleteRegular />} aria-label={t('apps.access.revokeNamed', { name: e.name })} onClick={() => setRevoking({ kind: 'token', id: e.id, name: e.name })} />}
                </li>
              ))}
            </ul>
          )}
        {app.kind === 'chat' && <LauncherSnippet title={app.name} />}
      </Card>
      <FormDialog open={making !== null} title={making === 'token' ? t('apps.access.makeToken') : t('apps.access.makeKey')} submitLabel={t('apps.access.make')}
        submitDisabled={name.trim() === ''} onClose={() => setMaking(null)}
        onSubmit={async () => {
          if (making === 'token') {
            const parsed = parseOrigins(origins);
            if (parsed.invalid.length > 0 || parsed.origins.length === 0) { setOriginError(t('apps.access.originsInvalid', { origins: parsed.invalid.join(', ') })); return false; }
            await makeToken.mutateAsync(parsed.origins);
          } else await makeKey.mutateAsync();
          return true;
        }}>
        <Field label={t('apps.access.name')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
        {making === 'token' && (
          <Field label={t('apps.access.originsLabel')} hint={t('apps.access.originsHint')} {...(originError ? { validationMessage: originError, validationState: 'error' as const } : {})}>
            <Textarea value={origins} onChange={(_, d) => { setOrigins(d.value); setOriginError(undefined); }} />
          </Field>
        )}
      </FormDialog>
      <OneTimeSecretDialog open={secret !== null} title={secret?.title ?? ''} value={secret?.value ?? ''} onClose={() => setSecret(null)}>
        {secret?.launcher && <LauncherSnippet title={app.name} token={secret.value} />}
      </OneTimeSecretDialog>
      <ConfirmDialog open={revoking !== null} title={t('apps.access.revokeTitle', { name: revoking?.name ?? '' })} confirmLabel={t('apps.access.revoke')} danger onClose={() => setRevoking(null)}
        onConfirm={async () => {
          if (!revoking) return;
          if (revoking.kind === 'key') await api.DELETE('/api/v1/workspaces/{workspace}/keys/{id}', { params: { path: { workspace: ws, id: revoking.id } } });
          else await api.DELETE('/api/v1/workspaces/{workspace}/embed-tokens/{id}', { params: { path: { workspace: ws, id: revoking.id } } });
          void client.invalidateQueries({ queryKey: key(ws, revoking.kind === 'key' ? 'keys' : 'embed-tokens') });
        }}>
        <Text>{t('apps.access.revokeBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}
