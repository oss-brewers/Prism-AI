// Context bindings (design 12, section 6.12; design 08, section 2.3): the workspace's connections to the context component with their
// state, each checked on demand. An administrator or the owner connects the workspace: in process, where the deployment runs Prism-RAG in
// Studio's host, or over HTTP at an address on the operator's list, with a secret of the workspace holding the key Prism-RAG shares. Studio
// then makes the workspace's tenant there. An administrator changes a binding's name, address or credential (its identifier and how it
// connects stay; a new address or credential is checked again), and removes one after a confirmation that says what stays in Prism-RAG; a
// binding a draft, a version in use or an app still names is not removed, and the refusal names them. It is shared
// (L08, section 3.2): a person or a group given Editor or Owner on it changes the workspace's context whatever their role.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DeleteRegular, EditRegular, PlugConnectedAddRegular, PlugConnectedRegular, ShareRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { isApiError } from '@/api/problems';
import { key } from '@/api/keys';
import type { components } from '@/api/schema.gen';
import type { Shareable } from '@/api/sharing';
import { fieldProblems } from '@/forms/serverErrors';
import { ShareDialog } from '@/forms/SharePanel';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import {
  Badge, Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Radio, RadioGroup, Select, Text, tokens, Tooltip,
} from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { AppLinks, DesignLinks, namesOf } from '@/ui/UsedByLinks';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalM, maxWidth: '720px' },
  bar: { display: 'flex', justifyContent: 'flex-end' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  card: { display: 'flex', gap: tokens.spacingHorizontalM, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  modes: { display: 'grid', gap: tokens.spacingVerticalXS },
  users: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
});

type Binding = components['schemas']['ContextBindingView'];

/** A binding's state as the server words it (T10.1): its check's outcome, or unknown before the first. */
type BindingState = 'reachable' | 'unreachable' | 'unsupported' | 'unknown';

type Mode = 'http' | 'inprocess';
type FieldName = 'id' | 'name' | 'mode' | 'url' | 'credentialSecret';

// The server's rules (ContextBindingService.CreateAsync): a slug of at most 63 characters, a name of 1 to 100, an absolute web address.
const slugRule = /^[a-z][a-z0-9-]{0,62}$/;
const slugOf = (text: string) => text.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^[^a-z]+|-+$/g, '').slice(0, 63);

function isWebAddress(text: string): boolean {
  try {
    const url = new URL(text);
    return (url.protocol === 'http:' || url.protocol === 'https:') && url.username === '' && url.search === '' && url.hash === '';
  } catch {
    return false;
  }
}

/** The policy's refusal of a binding (the workspace's policy allows no context layer, or not this binding), in the server's words, which name
 *  the rule; nothing for another failure. */
function outsidePolicy(error: unknown): string | undefined {
  return isApiError(error, 'studio.catalogue.outside_policy') ? (error.problem.detail ?? error.problem.title) : undefined;
}

function AddBindingDialog({ workspace, open, taken, onClose }: { workspace: string; open: boolean; taken: readonly string[]; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [name, setName] = useState('');
  const [id, setId] = useState<string | null>(null);
  const [mode, setMode] = useState<Mode>('http');
  const [url, setUrl] = useState('');
  const [secret, setSecret] = useState('');
  const [tried, setTried] = useState(false);
  const [refused, setRefused] = useState<Partial<Record<FieldName, string>>>({});
  const [outside, setOutside] = useState<string | undefined>(undefined);
  const secrets = useQuery({
    queryKey: key(workspace, 'secrets', 'list'), enabled: open,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/secrets', { signal, params: { path: { workspace } } })).data!,
  });
  // The id follows the name until it is typed.
  const slug = (id ?? slugOf(name)).trim();
  const address = url.trim();
  const problems: Partial<Record<FieldName, string>> = {
    ...(name.trim() === '' ? { name: t('settings.bindingsPage.add.nameNeeded') } : name.trim().length > 100 ? { name: t('settings.bindingsPage.add.nameTooLong') } : {}),
    ...(!slugRule.test(slug) ? { id: t('settings.bindingsPage.add.idRule') } : taken.includes(slug) ? { id: t('settings.bindingsPage.add.idTaken') } : {}),
    ...(mode === 'http' && !isWebAddress(address) ? { url: address === '' ? t('settings.bindingsPage.add.urlNeeded') : t('settings.bindingsPage.add.urlRule') } : {}),
  };
  const shown = (field: FieldName) => (tried ? problems[field] : undefined) ?? refused[field] ?? null;
  const reset = () => { setName(''); setId(null); setMode('http'); setUrl(''); setSecret(''); setTried(false); setRefused({}); setOutside(undefined); };
  return (
    <FormDialog open={open} title={t('settings.bindingsPage.add.title')} submitLabel={t('settings.bindingsPage.add.submit')} onClose={() => { reset(); onClose(); }}
      onSubmit={async () => {
        setTried(true);
        setRefused({});
        setOutside(undefined);
        if (Object.keys(problems).length > 0) return false;
        try {
          const made = (await api.POST('/api/v1/workspaces/{workspace}/context-bindings', {
            params: { path: { workspace } },
            body: { id: slug, name: name.trim(), mode, ...(mode === 'http' ? { url: address, ...(secret ? { credentialSecret: secret } : {}) } : {}) },
          })).data!;
          await client.invalidateQueries({ queryKey: key(workspace, 'context', 'bindings') });
          notify.success(t('settings.bindingsPage.add.added', { name: made.name }));
          reset();
          return true;
        } catch (error) {
          // A binding the workspace has already is the id's problem; the server's field errors go on their fields; the rest is the dialog's.
          if (isApiError(error, 'studio.catalogue.in_use')) { setRefused({ id: t('settings.bindingsPage.add.idTaken') }); return false; }
          const policy = outsidePolicy(error);
          if (policy) { setOutside(policy); return false; }
          const placed = fieldProblems(error).filter((p): p is { field: FieldName; message: string } => ['id', 'name', 'mode', 'url', 'credentialSecret'].includes(p.field));
          if (placed.length === 0) throw error;
          setRefused(Object.fromEntries(placed.map((p) => [p.field, p.message])));
          return false;
        }
      }}>
      <Text block>{t('settings.bindingsPage.add.intro')}</Text>
      <Field label={t('settings.bindingsPage.add.name')} required validationMessage={shown('name')}>
        <Input value={name} onChange={(_, d) => setName(d.value)} />
      </Field>
      <Field label={t('settings.bindingsPage.add.id')} hint={t('settings.bindingsPage.add.idHint')} required validationMessage={shown('id')}>
        <Input value={slug} onChange={(_, d) => setId(d.value)} spellCheck={false} />
      </Field>
      <Field label={t('settings.bindingsPage.add.mode')} required validationMessage={shown('mode')}>
        <RadioGroup value={mode} onChange={(_, d) => setMode(d.value as Mode)} className={styles.modes}>
          <Radio value="http" label={t('settings.bindingsPage.add.http')} />
          <Radio value="inprocess" label={t('settings.bindingsPage.add.inprocess')} />
        </RadioGroup>
      </Field>
      {mode === 'http' && (
        <>
          <Field label={t('settings.bindingsPage.add.url')} hint={t('settings.bindingsPage.add.urlHint')} required validationMessage={shown('url')}>
            <Input type="url" value={url} onChange={(_, d) => setUrl(d.value)} spellCheck={false} />
          </Field>
          <Field label={t('form.optional', { label: t('settings.bindingsPage.add.credential') })} hint={t('settings.bindingsPage.add.credentialHint')} validationMessage={shown('credentialSecret')}>
            <Select value={secret} onChange={(_, d) => setSecret(d.value)}>
              <option value="">{t('settings.bindingsPage.add.noCredential')}</option>
              {(secrets.data ?? []).map((s) => <option key={s.name} value={s.name}>{s.name}</option>)}
            </Select>
          </Field>
        </>
      )}
      {outside && <MessageBar intent="error" layout="multiline"><MessageBarBody>{outside}</MessageBarBody></MessageBar>}
    </FormDialog>
  );
}

type EditField = 'name' | 'url' | 'credentialSecret';

/** Changes a binding: its name, and over HTTP its address and credential. Only what changed is sent, and what is left out stays; an empty
 *  credential takes it away. The identifier and the mode cannot change. */
function EditBindingDialog({ workspace, binding, onClose, onSaved }: { workspace: string; binding: Binding; onClose: () => void; onSaved: (saved: Binding, recheck: boolean) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const http = binding.mode !== 'inprocess';
  const [name, setName] = useState(binding.name);
  const [url, setUrl] = useState(binding.url ?? '');
  const [secret, setSecret] = useState(binding.credentialSecret ?? '');
  const [tried, setTried] = useState(false);
  const [refused, setRefused] = useState<Partial<Record<EditField, string>>>({});
  const [outside, setOutside] = useState<string | undefined>(undefined);
  const secrets = useQuery({
    queryKey: key(workspace, 'secrets', 'list'), enabled: http,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/secrets', { signal, params: { path: { workspace } } })).data!,
  });
  const address = url.trim();
  const changes: { name?: string; url?: string; credentialSecret?: string } = {
    ...(name.trim() !== binding.name ? { name: name.trim() } : {}),
    ...(http && address !== (binding.url ?? '') ? { url: address } : {}),
    ...(http && secret !== (binding.credentialSecret ?? '') ? { credentialSecret: secret } : {}),
  };
  // A new address or credential makes Studio forget what the last check found.
  const recheck = changes.url !== undefined || changes.credentialSecret !== undefined;
  const problems: Partial<Record<EditField, string>> = {
    ...(name.trim() === '' ? { name: t('settings.bindingsPage.add.nameNeeded') } : name.trim().length > 100 ? { name: t('settings.bindingsPage.add.nameTooLong') } : {}),
    ...(http && changes.url !== undefined && !isWebAddress(address) ? { url: address === '' ? t('settings.bindingsPage.add.urlNeeded') : t('settings.bindingsPage.add.urlRule') } : {}),
  };
  const shown = (field: EditField) => (tried ? problems[field] : undefined) ?? refused[field] ?? null;
  // The credential the binding names stays a choice even when the workspace's secrets no longer list it.
  const names = (secrets.data ?? []).map((s) => s.name);
  const options = binding.credentialSecret && !names.includes(binding.credentialSecret) ? [binding.credentialSecret, ...names] : names;
  return (
    <FormDialog open title={t('settings.bindingsPage.edit.title', { name: binding.name })} submitLabel={t('settings.bindingsPage.edit.submit')}
      submitDisabled={Object.keys(changes).length === 0} onClose={onClose}
      onSubmit={async () => {
        setTried(true);
        setRefused({});
        setOutside(undefined);
        if (Object.keys(problems).length > 0) return false;
        try {
          const saved = (await api.PATCH('/api/v1/workspaces/{workspace}/context-bindings/{binding}', { params: { path: { workspace, binding: binding.id } }, body: changes })).data!;
          await client.invalidateQueries({ queryKey: key(workspace, 'context', 'bindings') });
          onSaved(saved, recheck);
          return true;
        } catch (error) {
          // The server's field errors (an address off the operator's list among them) go on their fields; the policy's refusal is said in its
          // words; a binding removed meanwhile, and the rest, is the dialog's.
          const policy = outsidePolicy(error);
          if (policy) { setOutside(policy); return false; }
          const placed = fieldProblems(error).filter((p): p is { field: EditField; message: string } => ['name', 'url', 'credentialSecret'].includes(p.field));
          if (placed.length === 0) throw error;
          setRefused(Object.fromEntries(placed.map((p) => [p.field, p.message])));
          return false;
        }
      }}>
      <Text block>{http ? t('settings.bindingsPage.edit.intro', { id: binding.id }) : t('settings.bindingsPage.edit.introInprocess', { id: binding.id })}</Text>
      <Field label={t('settings.bindingsPage.add.name')} required validationMessage={shown('name')}>
        <Input value={name} onChange={(_, d) => setName(d.value)} />
      </Field>
      {http && (
        <>
          <Field label={t('settings.bindingsPage.add.url')} hint={t('settings.bindingsPage.add.urlHint')} required validationMessage={shown('url')}>
            <Input type="url" value={url} onChange={(_, d) => setUrl(d.value)} spellCheck={false} />
          </Field>
          <Field label={t('form.optional', { label: t('settings.bindingsPage.add.credential') })} hint={t('settings.bindingsPage.add.credentialHint')} validationMessage={shown('credentialSecret')}>
            <Select value={secret} onChange={(_, d) => setSecret(d.value)}>
              <option value="">{t('settings.bindingsPage.add.noCredential')}</option>
              {options.map((s) => <option key={s} value={s}>{s}</option>)}
            </Select>
          </Field>
          {recheck && <Caption1 role="status">{t('settings.bindingsPage.edit.recheck')}</Caption1>}
        </>
      )}
      {outside && <MessageBar intent="error" layout="multiline"><MessageBarBody>{outside}</MessageBarBody></MessageBar>}
    </FormDialog>
  );
}

/** What still uses a binding, from the refusal of its removal: the drafts that name it, the versions published through it that are in use,
 *  and the apps that run them. */
interface BindingUsers { drafts: string[]; versions: string[]; apps: string[] }

export default function BindingsPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  // Making, changing and removing a binding manages the catalogue: an administrator's or the owner's.
  const canManage = atLeast(workspace.role, 'admin');
  const notify = useNotify();
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<Binding | null>(null);
  const [removing, setRemoving] = useState<Binding | null>(null);
  const [users, setUsers] = useState<BindingUsers | null>(null);
  const [sharing, setSharing] = useState<Shareable | null>(null);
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
  const items = bindings.data?.items ?? [];
  const add = canManage ? <Button appearance="primary" icon={<PlugConnectedAddRegular />} onClick={() => setAdding(true)}>{t('settings.bindingsPage.add.action')}</Button> : undefined;
  return (
    <div className={styles.root}>
      {items.length === 0 ? <EmptyState title={t('context.noBinding')} body={t('context.noBindingBody')} compact action={add} /> : (
        <>
          {add && <div className={styles.bar}>{add}</div>}
          <ul className={styles.list} aria-label={t('settings.bindings')}>
            {items.map((b) => (
              <li key={b.id}>
                <Card className={styles.card} role="group" aria-label={b.name}>
                  <span>
                    <Text weight="semibold">{b.name}</Text>{' '}
                    <Badge appearance="tint" color={b.state === 'reachable' ? 'success' : b.state === 'unknown' ? 'informative' : 'danger'}>{t(`settings.bindingsPage.state.${b.state as BindingState}`)}</Badge>
                    <Caption1 block>{[b.mode === 'inprocess' ? t('settings.bindingsPage.inprocess') : b.url, b.version ? t('settings.bindingsPage.version', { version: b.version }) : ''].filter(Boolean).join(' · ')}</Caption1>
                    {b.message && !checks[b.id] && <Caption1 block>{b.message}</Caption1>}
                    {checks[b.id] && <Caption1 block role="status">{checks[b.id]!.text}</Caption1>}
                  </span>
                  <span className={styles.actions}>
                    <Button icon={<PlugConnectedRegular />} disabled={check.isPending} onClick={() => check.mutate(b.id)}>{t('settings.bindingsPage.check')}</Button>
                    {canManage && <Button icon={<ShareRegular />} aria-label={t('sharing.title', { name: b.name })} onClick={() => setSharing({ kind: 'context_binding', id: b.id, name: b.name })}>{t('sharing.share')}</Button>}
                    {canManage && (
                      <>
                        <Tooltip content={t('settings.bindingsPage.edit.action', { name: b.name })} relationship="label">
                          <Button appearance="subtle" icon={<EditRegular />} onClick={() => setEditing(b)} />
                        </Tooltip>
                        <Tooltip content={t('settings.bindingsPage.remove.action', { name: b.name })} relationship="label">
                          <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setUsers(null); setRemoving(b); }} />
                        </Tooltip>
                      </>
                    )}
                  </span>
                </Card>
              </li>
            ))}
          </ul>
        </>
      )}
      <AddBindingDialog workspace={ws} open={adding} taken={items.map((b) => b.id)} onClose={() => setAdding(false)} />
      {editing && (
        <EditBindingDialog key={editing.id} workspace={ws} binding={editing} onClose={() => setEditing(null)}
          onSaved={(saved, recheck) => {
            // What the last check here found no longer holds for a new address or credential.
            if (recheck) setChecks(({ [saved.id]: _stale, ...rest }) => rest);
            notify.success(recheck ? t('settings.bindingsPage.edit.savedRecheck', { name: saved.name }) : t('settings.bindingsPage.edit.saved', { name: saved.name }));
          }} />
      )}
      <ConfirmDialog open={removing !== null} title={t('settings.bindingsPage.remove.title', { name: removing?.name ?? '' })} confirmLabel={t('settings.bindingsPage.remove.confirm')} danger
        onClose={() => setRemoving(null)}
        onConfirm={async () => {
          if (!removing) return;
          try {
            await api.DELETE('/api/v1/workspaces/{workspace}/context-bindings/{binding}', { params: { path: { workspace: ws, binding: removing.id } } });
          } catch (error) {
            // Still in use: the refusal names the drafts, the versions and the apps, each list only when it has something. Gone already
            // (another administrator removed it): the list is read again.
            if (isApiError(error, 'studio.catalogue.in_use')) {
              const details = error.problem.details;
              setUsers({ drafts: namesOf(details?.drafts), versions: namesOf(details?.versions), apps: namesOf(details?.apps) });
            }
            if (isApiError(error, 'studio.not_found')) void client.invalidateQueries({ queryKey: key(ws, 'context', 'bindings') });
            throw error;
          }
          setChecks(({ [removing.id]: _gone, ...rest }) => rest);
          await client.invalidateQueries({ queryKey: key(ws, 'context', 'bindings') });
          notify.success(t('settings.bindingsPage.remove.removed', { name: removing.name }));
        }}>
        <Text block>{t('settings.bindingsPage.remove.body')}</Text>
        <Text block>{t('settings.bindingsPage.remove.kept')}</Text>
        {users && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              {t('settings.bindingsPage.remove.inUse')}
              <ul className={styles.users}>
                {users.drafts.length > 0 && <li>{t('settings.bindingsPage.remove.drafts')} <DesignLinks workspace={ws} items={users.drafts} /></li>}
                {users.versions.length > 0 && <li>{t('settings.bindingsPage.remove.versions')} <DesignLinks workspace={ws} items={users.versions} /></li>}
                {users.apps.length > 0 && <li>{t('settings.bindingsPage.remove.apps')} <AppLinks workspace={ws} items={users.apps} /></li>}
              </ul>
            </MessageBarBody>
          </MessageBar>
        )}
      </ConfirmDialog>
      <ShareDialog workspace={ws} resource={sharing} onClose={() => setSharing(null)} />
    </div>
  );
}
