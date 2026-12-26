// Keys and embed tokens (design 12, section 6.12): a key's name, prefix, scope, last use, expiry, and "Stale" when unused for 90 days; an
// embed token's app and origins. Make shows the value once, in its dialog alone, and it is dropped when the dialog closes (L10, section 12);
// Revoke asks first.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { useApps } from '@/api/hooks/solutions';
import { formatDate, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { Badge, Button, Caption1, Card, Checkbox, Field, Input, makeStyles, Select, Subtitle2, Text, Textarea, tokens, Tooltip } from '@/ui/primitives';
import { ErrorState, SkeletonRows } from '@/ui/States';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(360px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  muted: { color: tokens.colorNeutralForeground3 },
});

export const staleAfterDays = 90;

/** A key unused for 90 days, or never used and made more than 90 days ago, is stale. */
export function isStale(k: { lastUsedAt?: string | null; createdAt: string }, now: number = Date.now()): boolean {
  const last = new Date(k.lastUsedAt ?? k.createdAt).getTime();
  return now - last > staleAfterDays * 86_400_000;
}

const origin = /^https?:\/\/[^\s/]+$/;

export default function KeysPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const keys = useQuery({ queryKey: key(ws, 'keys', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/keys', { signal, params: { path: { workspace: ws } } })).data! });
  const tokens_ = useQuery({ queryKey: key(ws, 'embed-tokens', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/embed-tokens', { signal, params: { path: { workspace: ws } } })).data! });
  const apps = useApps(ws);
  const appName = (id: string) => apps.data?.items.find((a) => a.id === id)?.name ?? id;
  const [making, setMaking] = useState<'key' | 'token' | null>(null);
  const [name, setName] = useState('');
  const [scope, setScope] = useState<Set<string>>(new Set());
  const [app, setApp] = useState('');
  const [origins, setOrigins] = useState('');
  const [problem, setProblem] = useState<string | undefined>(undefined);
  // The one-time value lives only here, until its dialog closes.
  const [secret, setSecret] = useState<{ title: string; value: string } | null>(null);
  const [revoking, setRevoking] = useState<{ kind: 'key' | 'token'; id: string; name: string } | null>(null);
  const [now] = useState(() => Date.now());

  const make = useMutation({
    mutationFn: async () => {
      if (making === 'key') {
        const made = (await api.POST('/api/v1/workspaces/{workspace}/keys', { params: { path: { workspace: ws } }, body: { name: name.trim(), apps: [...scope] } })).data!;
        return { title: t('settings.keysPage.newKey'), value: made.value, area: 'keys' as const };
      }
      const list = origins.split(/[\n,]/).map((o) => o.trim().replace(/\/$/, '')).filter(Boolean);
      const made = (await api.POST('/api/v1/workspaces/{workspace}/embed-tokens', { params: { path: { workspace: ws } }, body: { name: name.trim(), app, origins: list } })).data!;
      return { title: t('settings.keysPage.newToken'), value: made.value, area: 'embed-tokens' as const };
    },
    onSuccess: (made) => { setSecret({ title: made.title, value: made.value }); void client.invalidateQueries({ queryKey: key(ws, made.area) }); },
  });
  const open = (kind: 'key' | 'token') => { setName(''); setScope(new Set()); setApp(apps.data?.items.find((a) => a.kind === 'chat')?.id ?? ''); setOrigins(''); setProblem(undefined); setMaking(kind); };

  return (
    <div className={styles.grid}>
      <Card className={styles.card}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{t('settings.keysPage.keys')}</Subtitle2>
          {canChange && <Button icon={<AddRegular />} onClick={() => open('key')}>{t('settings.keysPage.makeKey')}</Button>}
        </div>
        {keys.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : keys.error ? <ErrorState error={keys.error} compact /> : (
          <ul className={styles.list} aria-label={t('settings.keysPage.keys')}>
            {(keys.data ?? []).map((k) => (
              <li key={k.id} className={styles.head}>
                <span>
                  <Text weight="semibold">{k.name}</Text> {isStale(k, now) && <Badge appearance="tint" color="warning">{t('settings.keysPage.stale')}</Badge>}
                  <Caption1 block className={styles.muted}>
                    {[`${k.prefix}…`, (k.apps ?? []).length > 0 ? t('settings.keysPage.scopeApps', { apps: (k.apps ?? []).map(appName).join(', ') }) : t('settings.keysPage.scopeWorkspace'),
                      k.lastUsedAt ? t('settings.keysPage.lastUsed', { when: formatRelative(k.lastUsedAt) }) : t('settings.keysPage.neverUsed'),
                      k.expiresAt ? t('settings.keysPage.expires', { when: formatDate(k.expiresAt) }) : t('settings.keysPage.noExpiry')].join(' · ')}
                  </Caption1>
                </span>
                {canChange && <Tooltip content={t('settings.keysPage.revokeNamed', { name: k.name })} relationship="label"><Button appearance="subtle" icon={<DeleteRegular />} onClick={() => setRevoking({ kind: 'key', id: k.id, name: k.name })} /></Tooltip>}
              </li>
            ))}
          </ul>
        )}
      </Card>
      <Card className={styles.card}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{t('settings.keysPage.tokens')}</Subtitle2>
          {canChange && <Button icon={<AddRegular />} onClick={() => open('token')}>{t('settings.keysPage.makeToken')}</Button>}
        </div>
        {tokens_.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : tokens_.error ? <ErrorState error={tokens_.error} compact /> : (
          <ul className={styles.list} aria-label={t('settings.keysPage.tokens')}>
            {(tokens_.data ?? []).map((e) => (
              <li key={e.id} className={styles.head}>
                <span><Text weight="semibold">{e.name}</Text><Caption1 block className={styles.muted}>{t('settings.keysPage.tokenLine', { app: appName(e.app), origins: e.origins.join(', ') })}</Caption1></span>
                {canChange && <Tooltip content={t('settings.keysPage.revokeNamed', { name: e.name })} relationship="label"><Button appearance="subtle" icon={<DeleteRegular />} onClick={() => setRevoking({ kind: 'token', id: e.id, name: e.name })} /></Tooltip>}
              </li>
            ))}
          </ul>
        )}
      </Card>
      <FormDialog open={making !== null} title={making === 'token' ? t('settings.keysPage.makeToken') : t('settings.keysPage.makeKey')} submitLabel={t('settings.keysPage.make')}
        submitDisabled={name.trim() === '' || (making === 'token' && app === '')} onClose={() => setMaking(null)}
        onSubmit={async () => {
          if (making === 'token') {
            const list = origins.split(/[\n,]/).map((o) => o.trim().replace(/\/$/, '')).filter(Boolean);
            if (list.length === 0 || list.some((o) => !origin.test(o))) { setProblem(t('settings.keysPage.originsInvalid')); return false; }
          }
          await make.mutateAsync();
          return true;
        }}>
        <Field label={t('settings.keysPage.name')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
        {making === 'key' ? (
          <fieldset style={{ border: 0, padding: 0, margin: 0 }}>
            <legend><Text weight="semibold">{t('settings.keysPage.scope')}</Text></legend>
            <Caption1 block>{t('settings.keysPage.scopeHint')}</Caption1>
            {(apps.data?.items ?? []).map((a) => (
              <Checkbox key={a.id} label={a.name} checked={scope.has(a.id)} onChange={(_, d) => setScope((s) => { const n = new Set(s); if (d.checked === true) n.add(a.id); else n.delete(a.id); return n; })} />
            ))}
          </fieldset>
        ) : (
          <>
            <Field label={t('settings.keysPage.app')}>
              <Select value={app} onChange={(_, d) => setApp(d.value)}>{(apps.data?.items ?? []).filter((a) => a.kind === 'chat').map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</Select>
            </Field>
            <Field label={t('settings.keysPage.origins')} hint={t('settings.keysPage.originsHint')} {...(problem ? { validationState: 'error' as const, validationMessage: problem } : {})}>
              <Textarea value={origins} onChange={(_, d) => { setOrigins(d.value); setProblem(undefined); }} />
            </Field>
          </>
        )}
      </FormDialog>
      <OneTimeSecretDialog open={secret !== null} title={secret?.title ?? ''} value={secret?.value ?? ''} onClose={() => setSecret(null)} />
      <ConfirmDialog open={revoking !== null} title={t('settings.keysPage.revokeTitle', { name: revoking?.name ?? '' })} confirmLabel={t('settings.keysPage.revoke')} danger onClose={() => setRevoking(null)}
        onConfirm={async () => {
          if (!revoking) return;
          if (revoking.kind === 'key') await api.DELETE('/api/v1/workspaces/{workspace}/keys/{id}', { params: { path: { workspace: ws, id: revoking.id } } });
          else await api.DELETE('/api/v1/workspaces/{workspace}/embed-tokens/{id}', { params: { path: { workspace: ws, id: revoking.id } } });
          void client.invalidateQueries({ queryKey: key(ws, revoking.kind === 'key' ? 'keys' : 'embed-tokens') });
        }}>
        <Text>{t('settings.keysPage.revokeBody')}</Text>
      </ConfirmDialog>
    </div>
  );
}
