// An app's channels (design 06, section 7.4; L07, section 10): an app of kind channel answers on chat platforms. Each channel names its
// platform, the platform's settings (its secret ones write-only: set or replaced, never shown), how it answers in groups and who a sender is;
// it answers once it is enabled, which the platform checks first. Each shows where its connection stands and, for a platform that calls
// Studio, the address to give the platform. Builders see the channels; administrators and owners change them, since a channel holds the
// platform's credentials (the server's rules).
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ChatMultipleRegular, CopyRegular, DeleteRegular, EditRegular } from '@fluentui/react-icons';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { App } from '@/api/pending';
import { asChannel, asPlatform, secretSettings, withoutSecrets, type Channel, type ChannelPlatform } from '@/api/triggers';
import { fieldProblems } from '@/forms/serverErrors';
import { SchemaFields } from '@/forms/SchemaFields';
import { formatDateTime, formatRelative } from '@/lib/format';
import { useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { ActionMenu } from '@/ui/Menus';
import { Button, Caption1, Card, Field, Input, makeStyles, Select, Text, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fill, minmax(360px, 1fr))' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS, marginBlockEnd: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  grow: { flexGrow: 1 },
  muted: { color: tokens.colorNeutralForeground3 },
  warning: { color: tokens.colorPaletteRedForeground1 },
  issues: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

const runtimeStates = ['idle', 'connected', 'reconnecting', 'failed'] as const;
const isRuntimeState = (s: string): s is (typeof runtimeStates)[number] => (runtimeStates as readonly string[]).includes(s);

const titleOf = (schema: Record<string, unknown>, name: string): string => {
  const p = ((schema.properties ?? {}) as Record<string, { title?: unknown }>)[name];
  return typeof p?.title === 'string' ? p.title : name;
};

function useChannels(ws: string) {
  return useQuery({
    queryKey: key(ws, 'apps', 'channels'),
    queryFn: async ({ signal }) => ((await api.GET('/api/v1/workspaces/{workspace}/channels', { signal, params: { path: { workspace: ws } } })).data!.items ?? []).map(asChannel),
  });
}

function usePlatforms(ws: string) {
  return useQuery({
    queryKey: key(ws, 'apps', 'channel-platforms'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/channel-platforms', { signal, params: { path: { workspace: ws } } })).data!.map(asPlatform),
    staleTime: 5 * 60_000,
  });
}

function ChannelDialog({ app, channel, platforms, onClose }: { app: App; channel: Channel | null; platforms: readonly ChannelPlatform[]; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [name, setName] = useState(channel?.name ?? '');
  const [platformId, setPlatformId] = useState(channel?.platform ?? platforms[0]?.id ?? '');
  const [settings, setSettings] = useState<Record<string, unknown>>(channel?.settings ?? {});
  const [groupMode, setGroupMode] = useState(channel?.groupMode ?? 'mention');
  const [identity, setIdentity] = useState(channel?.identity ?? 'visitor');
  const [errors, setErrors] = useState<{ field: string; message: string }[]>([]);
  // The secret settings are read from their inputs when the form is sent and never held in state (L10, section 12).
  const secretInputs = useRef<Record<string, HTMLInputElement | null>>({});
  const platform = platforms.find((p) => p.id === platformId);
  const schema = platform?.configSchema ?? {};
  const secrets = secretSettings(schema);
  const save = useMutation({
    mutationFn: async () => {
      const given = Object.fromEntries(secrets.map((s) => [s, secretInputs.current[s]?.value ?? '']).filter(([, v]) => v !== ''));
      const body = { name: name.trim(), platform: platformId, app: app.id, settings: { ...settings, ...given }, groupMode, identity };
      return asChannel(channel
        ? (await api.PUT('/api/v1/workspaces/{workspace}/channels/{channel}', { params: { path: { workspace: ws, channel: channel.id } }, body })).data!
        : (await api.POST('/api/v1/workspaces/{workspace}/channels', { params: { path: { workspace: ws } }, body })).data!);
    },
    onSuccess: (saved) => {
      for (const input of Object.values(secretInputs.current)) if (input) input.value = '';
      void client.invalidateQueries({ queryKey: key(ws, 'apps', 'channels') });
      notify.success(channel ? t('apps.channels.saved', { name: saved.name }) : t('apps.channels.made', { name: saved.name }));
    },
  });
  const errorOf = (field: string) => errors.find((e) => e.field === field)?.message;
  const invalid = (field: string) => {
    const message = errorOf(field);
    return message ? { validationMessage: message, validationState: 'error' as const } : {};
  };
  const settingErrors = errors.filter((e) => e.field.startsWith('settings'));
  return (
    <FormDialog open title={channel ? t('apps.channels.editTitle', { name: channel.name }) : t('apps.channels.new')} submitLabel={channel ? t('apps.triggers.save') : t('apps.channels.add')}
      submitDisabled={name.trim() === '' || platformId === ''} onClose={onClose}
      onSubmit={async () => {
        try {
          await save.mutateAsync();
          return true;
        } catch (e) {
          const found = fieldProblems(e);
          if (found.length === 0) throw e;
          setErrors(found);
          return false;
        }
      }}>
      <Field label={t('apps.channels.name')} required {...invalid('name')}>
        <Input value={name} onChange={(_, d) => { setName(d.value); setErrors([]); }} />
      </Field>
      <Field label={t('apps.channels.platform')} {...(channel ? { hint: t('apps.channels.platformFixed') } : {})} {...invalid('platform')}>
        <Select value={platformId} disabled={channel !== null} onChange={(_, d) => { setPlatformId(d.value); setSettings({}); setErrors([]); }}>
          {platforms.map((p) => <option key={p.id} value={p.id}>{p.displayName}</option>)}
        </Select>
      </Field>
      {platform && <SchemaFields key={platform.id} schema={withoutSecrets(schema)} value={settings} onChange={(v) => { setSettings(v); setErrors([]); }} />}
      {secrets.map((s) => {
        const kept = channel?.secretSettings.includes(s) ?? false;
        const title = titleOf(schema, s);
        return (
          <Field key={`${platformId}-${s}`} label={kept ? t('form.secret.replace', { label: title }) : t('form.secret.set', { label: title })}
            hint={kept ? t('form.secret.isSet') : t('apps.channels.secretHint')} {...invalid(`settings.${s}`)}>
            <Input ref={(el: HTMLInputElement | null) => { secretInputs.current[s] = el; }} type="password" defaultValue="" autoComplete="new-password" spellCheck={false} />
          </Field>
        );
      })}
      {settingErrors.length > 0 && (
        <ul role="alert" aria-label={t('apps.channels.settingProblems')}>
          {settingErrors.map((e) => <li key={e.field}>{e.field.replace(/^settings\.?/, '') || t('apps.channels.settings')}: {e.message}</li>)}
        </ul>
      )}
      <Field label={t('apps.channels.groupMode')} {...invalid('groupMode')}>
        <Select value={groupMode} onChange={(_, d) => setGroupMode(d.value)}>
          <option value="mention">{t('apps.channels.groupMention')}</option>
          <option value="all">{t('apps.channels.groupAll')}</option>
        </Select>
      </Field>
      <Field label={t('apps.channels.identity')} {...invalid('identity')}>
        <Select value={identity} onChange={(_, d) => setIdentity(d.value)}>
          <option value="visitor">{t('apps.channels.identityVisitor')}</option>
          <option value="directory">{t('apps.channels.identityDirectory')}</option>
        </Select>
      </Field>
    </FormDialog>
  );
}

function ChannelItem({ channel, platform, canManage, onEdit, onDelete }: { channel: Channel; platform: ChannelPlatform | undefined; canManage: boolean; onEdit: () => void; onDelete: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const toggle = useMutation({
    mutationFn: async () => {
      const path = { workspace: ws, channel: channel.id };
      return asChannel(channel.enabled
        ? (await api.POST('/api/v1/workspaces/{workspace}/channels/{channel}:disable', { params: { path } })).data!
        : (await api.POST('/api/v1/workspaces/{workspace}/channels/{channel}:enable', { params: { path } })).data!);
    },
    onSuccess: (changed) => {
      void client.invalidateQueries({ queryKey: key(ws, 'apps', 'channels') });
      notify.success(changed.enabled ? t('apps.channels.enabledNote', { name: changed.name }) : t('apps.channels.disabledNote', { name: changed.name }));
    },
  });
  const r = channel.runtime;
  const address = `${window.location.origin}${channel.webhookPath}`;
  const issues = toggle.error ? fieldProblems(toggle.error) : [];
  return (
    <li>
      <Card className={styles.card} role="group" aria-label={channel.name}>
        <div className={styles.row}>
          <Text weight="semibold" size={400} className={styles.grow}>{channel.name}</Text>
          <StatusBadge status={channel.enabled ? 'enabled' : 'disabled'} />
          {canManage && (
            <ActionMenu label={t('apps.channels.actions', { name: channel.name })} actions={[
              { id: 'edit', label: t('apps.triggers.edit'), icon: <EditRegular />, onSelect: onEdit },
              { id: 'toggle', label: channel.enabled ? t('apps.channels.disable') : t('apps.channels.enable'), onSelect: () => toggle.mutate() },
              { id: 'delete', label: t('apps.triggers.delete'), icon: <DeleteRegular />, danger: true, onSelect: onDelete },
            ]} />
          )}
        </div>
        <Caption1>{platform?.displayName ?? channel.platform} · {channel.groupMode === 'all' ? t('apps.channels.groupAll') : t('apps.channels.groupMention')}</Caption1>
        <Text role="status" className={r.state === 'failed' ? styles.warning : undefined}>
          {isRuntimeState(r.state) ? t(`apps.channels.state.${r.state}`) : r.state}
          {r.connectedAt && r.state === 'connected' ? ` · ${t('apps.channels.since', { when: formatRelative(r.connectedAt) })}` : ''}
        </Text>
        {r.lastError && <Caption1 className={styles.warning}>{t('apps.channels.lastError', { error: r.lastError })}</Caption1>}
        {r.nextAttemptAt && <Caption1 className={styles.muted}>{t('apps.channels.nextAttempt', { when: formatDateTime(r.nextAttemptAt) })}</Caption1>}
        {platform?.transport !== 'long_lived' && (
          <Field label={t('apps.channels.webhookAddress')} hint={t('apps.channels.webhookAddressHint', { platform: platform?.displayName ?? channel.platform })}>
            <div className={styles.row}>
              <Input value={address} readOnly className={styles.grow} />
              <Button icon={<CopyRegular />} aria-label={t('apps.channels.copyAddress', { name: channel.name })}
                onClick={() => { void navigator.clipboard?.writeText(address); notify.success(t('common.copied')); }}>{t('common.copy')}</Button>
            </div>
          </Field>
        )}
        <Caption1 className={styles.muted}>
          {channel.secretSettings.length > 0 ? t('apps.channels.secretsKept', { names: channel.secretSettings.join(', ') }) : t('apps.channels.noSecrets')}
        </Caption1>
        {toggle.error && (
          <>
            <ErrorState error={toggle.error} compact />
            {issues.length > 0 && <ul className={styles.issues}>{issues.map((i) => <li key={i.field}><Caption1>{i.message}</Caption1></li>)}</ul>}
          </>
        )}
      </Card>
    </li>
  );
}

export function ChannelsTab({ app, canRead, canManage }: { app: App; canRead: boolean; canManage: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const channels = useChannels(ws);
  const platforms = usePlatforms(ws);
  const [editing, setEditing] = useState<Channel | 'new' | null>(null);
  const [deleting, setDeleting] = useState<Channel | null>(null);
  if (!canRead) return <Text className={styles.muted}>{t('apps.channels.readers')}</Text>;
  const mine = (channels.data ?? []).filter((c) => c.app === app.id);
  const list = platforms.data ?? [];
  const canAdd = canManage && list.length > 0;
  return (
    <>
      <div className={styles.head}>
        <Text>{t('apps.channels.intro')}</Text>
        {canAdd && mine.length > 0 && <Button icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.channels.new')}</Button>}
      </div>
      {channels.isPending || platforms.isPending ? <SkeletonRows rows={3} label={t('app.loading')} />
        : channels.error ? <ErrorState error={channels.error} onRetry={() => void channels.refetch()} />
          : platforms.error ? <ErrorState error={platforms.error} onRetry={() => void platforms.refetch()} />
            : mine.length === 0 ? (
              <EmptyState icon={ChatMultipleRegular} title={t('apps.channels.none')}
                body={list.length === 0 ? t('apps.channels.noPlatforms') : canManage ? t('apps.channels.noneBody') : t('apps.channels.noneAskAdmin')}
                action={canAdd ? <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.channels.new')}</Button> : undefined} />
            ) : (
              <ul className={styles.list} aria-label={t('apps.tab.channels')}>
                {mine.map((c) => (
                  <ChannelItem key={c.id} channel={c} platform={list.find((p) => p.id === c.platform)} canManage={canManage}
                    onEdit={() => setEditing(c)} onDelete={() => setDeleting(c)} />
                ))}
              </ul>
            )}
      {editing !== null && <ChannelDialog app={app} channel={editing === 'new' ? null : editing} platforms={list} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={deleting !== null} title={t('apps.channels.deleteTitle', { name: deleting?.name ?? '' })} confirmLabel={t('apps.triggers.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          if (!deleting) return;
          await api.DELETE('/api/v1/workspaces/{workspace}/channels/{channel}', { params: { path: { workspace: ws, channel: deleting.id } } });
          void client.invalidateQueries({ queryKey: key(ws, 'apps', 'channels') });
        }}>
        <Text>{t('apps.channels.deleteBody')}</Text>
      </ConfirmDialog>
    </>
  );
}
