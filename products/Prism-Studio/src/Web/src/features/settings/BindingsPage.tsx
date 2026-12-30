// Context bindings (design 12, section 6.12; design 08, section 2.3): the workspace's connections to the context component with their
// state, each checked on demand. An administrator or the owner connects the workspace: in process, where the deployment runs Prism-RAG in
// Studio's host, or over HTTP at an address on the operator's list, with a secret of the workspace holding the key Prism-RAG shares. Studio
// then makes the workspace's tenant there. A binding is neither changed nor removed here: Studio has no route for either.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { PlugConnectedAddRegular, PlugConnectedRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { isApiError } from '@/api/problems';
import { key } from '@/api/keys';
import { fieldProblems } from '@/forms/serverErrors';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { FormDialog } from '@/ui/Dialogs';
import { Badge, Button, Caption1, Card, Field, Input, makeStyles, Radio, RadioGroup, Select, Text, tokens } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalM, maxWidth: '720px' },
  bar: { display: 'flex', justifyContent: 'flex-end' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  card: { display: 'flex', gap: tokens.spacingHorizontalM, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  modes: { display: 'grid', gap: tokens.spacingVerticalXS },
});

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
  const reset = () => { setName(''); setId(null); setMode('http'); setUrl(''); setSecret(''); setTried(false); setRefused({}); };
  return (
    <FormDialog open={open} title={t('settings.bindingsPage.add.title')} submitLabel={t('settings.bindingsPage.add.submit')} onClose={() => { reset(); onClose(); }}
      onSubmit={async () => {
        setTried(true);
        setRefused({});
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
    </FormDialog>
  );
}

export default function BindingsPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  // Making a binding manages the catalogue: an administrator's or the owner's.
  const canManage = atLeast(workspace.role, 'admin');
  const [adding, setAdding] = useState(false);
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
                  <Button icon={<PlugConnectedRegular />} disabled={check.isPending} onClick={() => check.mutate(b.id)}>{t('settings.bindingsPage.check')}</Button>
                </Card>
              </li>
            ))}
          </ul>
        </>
      )}
      <AddBindingDialog workspace={ws} open={adding} taken={items.map((b) => b.id)} onClose={() => setAdding(false)} />
    </div>
  );
}
