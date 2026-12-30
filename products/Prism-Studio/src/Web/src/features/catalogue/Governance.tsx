// Guardrails and secrets (design 12, section 6.9; STU-CAT-8, STU-CAT-11). A guardrail: its type, stage, settings from the type's schema,
// what a finding does, and "Required of every agent" for an administrator. Secrets: names, kinds and when set; Set and Replace write a value
// that is never shown; Delete says, in the server's words, what still names the secret. A secret Studio made for an app's webhook, an outbound
// webhook or a channel is that owner's: it is marked "Managed by", with a link to where it is rotated and deleted, and is neither replaced nor
// deleted here. Sandbox profiles are in SandboxProfiles.tsx.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular, EditRegular } from '@fluentui/react-icons';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { useApps } from '@/api/hooks/solutions';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import type { components } from '@/api/schema.gen';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { SchemaFields } from '@/forms/SchemaFields';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { Badge, Button, Caption1, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Switch, Text, tokens, Tooltip } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  muted: { color: tokens.colorNeutralForeground3 },
  pre: { margin: 0, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, whiteSpace: 'pre-wrap', backgroundColor: tokens.colorNeutralBackground3, padding: tokens.spacingHorizontalS, borderRadius: tokens.borderRadiusMedium },
  toolbar: { display: 'flex', gap: tokens.spacingHorizontalS, marginBlockEnd: tokens.spacingVerticalM },
});

const findingActions = ['block', 'redact', 'flag', 'escalate'] as const;

interface GuardrailForm { slug: string; guardrail: string; stage: string; settings: Record<string, unknown>; onFinding: string; required: boolean }

export function Guardrails() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const types = useQuery({ queryKey: key(ws, 'guardrails', 'types'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/guardrails/types', { signal, params: { path: { workspace: ws } } })).data! });
  const choices = useQuery({ queryKey: key(ws, 'guardrails', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/guardrails', { signal, params: { path: { workspace: ws } } })).data! });
  const [form, setForm] = useState<GuardrailForm | null>(null);
  const type = types.data?.find((x) => x.id === form?.guardrail);
  if (choices.isPending || types.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (choices.error ?? types.error) return <ErrorState error={choices.error ?? types.error} />;
  return (
    <div>
      {canChange && <div className={styles.toolbar}><Button icon={<AddRegular />} onClick={() => setForm({ slug: '', guardrail: types.data![0]?.id ?? '', stage: types.data![0]?.stages[0] ?? 'input', settings: {}, onFinding: 'block', required: false })}>{t('catalogue.guardrails.add')}</Button></div>}
      {(choices.data ?? []).length === 0 ? <EmptyState title={t('catalogue.guardrails.none')} compact /> : (
        <ul className={styles.list} aria-label={t('catalogue.tab.guardrails')}>
          {choices.data!.map((g) => (
            <li key={g.slug} className={styles.head}>
              <span><Text weight="semibold">{g.slug}</Text> <Caption1 className={styles.muted}>{t('catalogue.guardrails.line', { type: g.guardrail, stage: g.stage, action: t(`catalogue.guardrails.action.${(findingActions as readonly string[]).includes(g.onFinding) ? (g.onFinding as (typeof findingActions)[number]) : 'block'}`) })}</Caption1></span>
              <span className={styles.head}>
                {g.required && <Badge appearance="tint" color="important">{t('catalogue.guardrails.required')}</Badge>}
                {canChange && <Tooltip content={t('catalogue.guardrails.edit', { name: g.slug })} relationship="label"><Button appearance="subtle" icon={<EditRegular />}
                  onClick={() => setForm({ slug: g.slug, guardrail: g.guardrail, stage: g.stage, settings: (g.settings ?? {}) as Record<string, unknown>, onFinding: g.onFinding, required: g.required })} /></Tooltip>}
              </span>
            </li>
          ))}
        </ul>
      )}
      <FormDialog open={form !== null} title={form?.slug && choices.data?.some((g) => g.slug === form.slug) ? t('catalogue.guardrails.editTitle', { name: form.slug }) : t('catalogue.guardrails.add')}
        submitLabel={t('catalogue.guardrails.save')} submitDisabled={!form?.slug.trim() || !form.guardrail} onClose={() => setForm(null)}
        onSubmit={async () => {
          const f = form!;
          await api.PUT('/api/v1/workspaces/{workspace}/guardrails/{slug}', { params: { path: { workspace: ws, slug: f.slug.trim() } }, body: { guardrail: f.guardrail, stage: f.stage, settings: f.settings, onFinding: f.onFinding, required: f.required } });
          void client.invalidateQueries({ queryKey: key(ws, 'guardrails') });
        }}>
        {form && (
          <>
            <Field label={t('catalogue.guardrails.name')} required><Input value={form.slug} onChange={(_, d) => setForm({ ...form, slug: d.value })} /></Field>
            <Field label={t('catalogue.guardrails.type')}>
              <Select value={form.guardrail} onChange={(_, d) => { const next = types.data!.find((x) => x.id === d.value); setForm({ ...form, guardrail: d.value, stage: next?.stages[0] ?? form.stage, settings: {} }); }}>
                {types.data!.map((x) => <option key={x.id} value={x.id}>{x.id}</option>)}
              </Select>
            </Field>
            <Field label={t('catalogue.guardrails.stage')}>
              <Select value={form.stage} onChange={(_, d) => setForm({ ...form, stage: d.value })}>{(type?.stages ?? []).map((s) => <option key={s} value={s}>{s}</option>)}</Select>
            </Field>
            <SchemaFields schema={type?.settingsSchema as Record<string, unknown> | undefined} value={form.settings} onChange={(settings) => setForm({ ...form, settings })} />
            <Field label={t('catalogue.guardrails.onFinding')}>
              <Select value={form.onFinding} onChange={(_, d) => setForm({ ...form, onFinding: d.value })}>{findingActions.map((a) => <option key={a} value={a}>{t(`catalogue.guardrails.action.${a}`)}</option>)}</Select>
            </Field>
            <Switch checked={form.required} onChange={(_, d) => setForm({ ...form, required: d.checked })} label={t('catalogue.guardrails.requiredOfEvery')} />
          </>
        )}
      </FormDialog>
    </div>
  );
}

/** What keeps a secret for itself: an app's webhook, an outbound webhook of the workspace, or a channel (SecretManager on the server). */
type SecretManager = NonNullable<components['schemas']['SecretView']['managedBy']>;

/** "Managed by", with a link to the owner: an app's Triggers tab for its webhook, its Channels tab for a channel, Settings for an outbound
 *  webhook. A kind this client does not know is named as the server names it, without a link. */
function ManagedBy({ ws, manager }: { ws: string; manager: SecretManager }) {
  const { t } = useTranslation();
  const apps = useApps(ws);
  // A webhook's identifier is its app's; a channel names its app. The app's page is opened by its slug, or by its identifier until the apps load.
  const appId = manager.app ?? (manager.kind === 'webhook' ? manager.id : undefined);
  const app = apps.data?.items.find((a) => a.id === appId);
  const name = manager.name ?? app?.name ?? manager.id;
  const owner = manager.kind === 'webhook' ? { text: t('catalogue.secrets.manager.webhook', { name }), to: appId ? `/w/${ws}/apps/${app?.slug ?? appId}/triggers` : undefined }
    : manager.kind === 'channel' ? { text: t('catalogue.secrets.manager.channel', { name }), to: appId ? `/w/${ws}/apps/${app?.slug ?? appId}/channels` : undefined }
      : manager.kind === 'webhook_subscription' ? { text: manager.name ? t('catalogue.secrets.manager.outbound', { name: manager.name }) : t('catalogue.secrets.manager.outboundUnnamed'), to: `/w/${ws}/settings/webhooks` }
        : { text: `${manager.kind} ${name}`, to: undefined };
  return (
    <Caption1 block>
      {t('catalogue.secrets.managedBy')} {owner.to ? <RouterLink to={owner.to}>{owner.text}</RouterLink> : owner.text}{t('catalogue.secrets.managedThere')}
    </Caption1>
  );
}

export function Secrets() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const secrets = useQuery({ queryKey: key(ws, 'secrets', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/secrets', { signal, params: { path: { workspace: ws } } })).data! });
  const [setting, setSetting] = useState<{ name: string; isNew: boolean } | null>(null);
  const [name, setName] = useState('');
  const [kind, setKind] = useState('api-key');
  const [deleting, setDeleting] = useState<string | null>(null);
  const [inUse, setInUse] = useState<string | null>(null);
  // Why a value was not written: the name is a secret a webhook, an outbound webhook or a channel keeps for itself.
  const [refused, setRefused] = useState<string | null>(null);
  // The value is typed into an uncontrolled field and read once on submit; it is never held in state.
  const value = useRef<HTMLInputElement | null>(null);
  const remove = useMutation({
    mutationFn: async (secret: string) => { await api.DELETE('/api/v1/workspaces/{workspace}/secrets/{name}', { params: { path: { workspace: ws, name: secret } } }); },
    onSuccess: () => { void client.invalidateQueries({ queryKey: key(ws, 'secrets') }); },
  });
  if (secrets.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (secrets.error) return <ErrorState error={secrets.error} />;
  return (
    <div>
      {canChange && <div className={styles.toolbar}><Button icon={<AddRegular />} onClick={() => { setName(''); setKind('api-key'); setRefused(null); setSetting({ name: '', isNew: true }); }}>{t('catalogue.secrets.add')}</Button></div>}
      {(secrets.data ?? []).length === 0 ? <EmptyState title={t('catalogue.secrets.none')} compact /> : (
        <ul className={styles.list} aria-label={t('catalogue.tab.secrets')}>
          {secrets.data!.map((s) => (
            <li key={s.name} className={styles.head}>
              <span>
                <Text weight="semibold">{s.name}</Text> <Caption1 className={styles.muted}>{t('catalogue.secrets.line', { kind: s.kind, when: formatRelative(s.updatedAt ?? s.createdAt), version: String(s.version) })}</Caption1>
                {s.managedBy && <ManagedBy ws={ws} manager={s.managedBy} />}
              </span>
              {canChange && !s.managedBy && (
                <span className={styles.head}>
                  <Button size="small" onClick={() => { setRefused(null); setSetting({ name: s.name, isNew: false }); }}>{t('catalogue.secrets.replace')}</Button>
                  <Tooltip content={t('catalogue.secrets.deleteNamed', { name: s.name })} relationship="label"><Button size="small" appearance="subtle" icon={<DeleteRegular />} onClick={() => { setInUse(null); setDeleting(s.name); }} /></Tooltip>
                </span>
              )}
            </li>
          ))}
        </ul>
      )}
      <FormDialog open={setting !== null} title={setting?.isNew ? t('catalogue.secrets.add') : t('catalogue.secrets.replaceTitle', { name: setting?.name ?? '' })} submitLabel={setting?.isNew ? t('catalogue.secrets.set') : t('catalogue.secrets.replace')}
        submitDisabled={setting?.isNew === true && !/^[a-z0-9][a-z0-9-]*$/.test(name)} onClose={() => setSetting(null)}
        onSubmit={async () => {
          const typed = value.current?.value ?? '';
          if (!typed) return false;
          const target = setting!.isNew ? name : setting!.name;
          setRefused(null);
          try {
            await api.PUT('/api/v1/workspaces/{workspace}/secrets/{name}', { params: { path: { workspace: ws, name: target } }, body: { value: typed, ...(setting!.isNew ? { kind } : {}) } });
          } catch (error) {
            // The name is a managed secret's (a new secret given its name, or one that became managed since the list was read): the server
            // says whose it is, and the list is read again so that it is marked.
            if (!isApiError(error, 'studio.catalogue.in_use')) throw error;
            setRefused(error.problem.detail ?? t('catalogue.secrets.managedRefused'));
            void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
            return false;
          }
          if (value.current) value.current.value = '';
          void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
          notify.success(t('catalogue.secrets.saved', { name: target }));
        }}>
        {setting?.isNew && (
          <>
            <Field label={t('catalogue.secrets.name')} hint={t('catalogue.secrets.nameHint')} required><Input value={name} onChange={(_, d) => setName(d.value)} /></Field>
            <Field label={t('catalogue.secrets.kind')}><Select value={kind} onChange={(_, d) => setKind(d.value)}>{['api-key', 'bearer', 'password', 'certificate'].map((k) => <option key={k} value={k}>{k}</option>)}</Select></Field>
          </>
        )}
        <Field label={t('catalogue.secrets.value')} hint={t('catalogue.secrets.valueHint')} required>
          <input ref={value} type="password" autoComplete="off" aria-label={t('catalogue.secrets.value')} style={{ padding: '6px 8px', border: `1px solid ${tokens.colorNeutralStroke1}`, borderRadius: 4 }} />
        </Field>
        {refused && <MessageBar intent="error" layout="multiline"><MessageBarBody>{refused}</MessageBarBody></MessageBar>}
      </FormDialog>
      <ConfirmDialog open={deleting !== null} title={t('catalogue.secrets.deleteTitle', { name: deleting ?? '' })} confirmLabel={t('catalogue.secrets.delete')} danger onClose={() => setDeleting(null)}
        onConfirm={async () => {
          try { await remove.mutateAsync(deleting!); } catch (error) {
            // What stops the deletion is said in the server's words: a tool credential that names the secret (a sentence, with no list), or
            // the webhook or channel that keeps it for itself, which the list then marks.
            if (isApiError(error, 'studio.catalogue.in_use')) {
              setInUse(error.problem.detail ?? t('catalogue.secrets.inUse'));
              if (error.problem.details?.managedBy) void client.invalidateQueries({ queryKey: key(ws, 'secrets') });
            }
            throw error;
          }
        }}>
        <Text>{t('catalogue.secrets.deleteBody')}</Text>
        {inUse && <MessageBar intent="warning" layout="multiline"><MessageBarBody>{inUse}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
    </div>
  );
}
