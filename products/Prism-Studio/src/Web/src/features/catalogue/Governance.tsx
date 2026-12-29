// Guardrails, sandboxes and secrets (design 12, section 6.9; STU-CAT-8, STU-CAT-9, STU-CAT-11, STU-AGT-9). A guardrail: its type, stage,
// settings from the type's schema, what a finding does, and "Required of every agent" for an administrator. A sandbox profile: isolation,
// limits and destinations, within the policy or outside it with the rule, and a try pane that runs code where the deployment has the
// capability. Secrets: names, kinds and when set; Set and Replace write a value that is never shown; Delete names what uses the secret.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular, EditRegular, PlayRegular } from '@fluentui/react-icons';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { formatBytes, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { SchemaFields } from '@/forms/SchemaFields';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { Badge, Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Switch, Text, Textarea, tokens, Tooltip } from '@/ui/primitives';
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

function TryPane({ ws, slug }: { ws: string; slug: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [code, setCode] = useState('print("hello")');
  const [language, setLanguage] = useState('python');
  const run = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/sandboxes/{slug}:run', { params: { path: { workspace: ws, slug } }, body: { language, code } })).data!,
  });
  return (
    <section className={styles.card} aria-label={t('catalogue.sandboxes.try')}>
      <Text weight="semibold">{t('catalogue.sandboxes.try')}</Text>
      <Field label={t('catalogue.sandboxes.language')}><Select value={language} onChange={(_, d) => setLanguage(d.value)}>{(["python", "javascript"] as const).map((l) => <option key={l} value={l}>{t(`catalogue.sandboxes.lang.${l}`)}</option>)}</Select></Field>
      <Field label={t('catalogue.sandboxes.code')}><Textarea value={code} onChange={(_, d) => setCode(d.value)} rows={4} style={{ fontFamily: 'monospace' }} /></Field>
      <span><Button icon={<PlayRegular />} disabled={run.isPending} onClick={() => run.mutate()}>{t('catalogue.sandboxes.run')}</Button></span>
      {run.data && (
        <>
          <Caption1>{t('catalogue.sandboxes.exit', { code: String(run.data.exitCode), time: run.data.duration ?? '' })}{run.data.timedOut ? ` · ${t('catalogue.sandboxes.timedOut')}` : ''}</Caption1>
          <pre className={styles.pre} aria-label={t('catalogue.sandboxes.output')}>{run.data.standardOutput}{run.data.standardError}</pre>
        </>
      )}
      {run.error && <ErrorState error={run.error} compact />}
    </section>
  );
}

export function Sandboxes() {
  const { t } = useTranslation();
  const styles = useStyles();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const profiles = useQuery({ queryKey: key(ws, 'sandboxes', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/sandboxes', { signal, params: { path: { workspace: ws } } })).data! });
  // The try pane needs a runtime in process: the deployment says so by its sandbox capability.
  const capabilities = useQuery({ queryKey: key(ws, 'catalog', 'capabilities'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/capabilities', { signal, params: { path: { workspace: ws } } })).data! });
  if (profiles.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (profiles.error) return <ErrorState error={profiles.error} />;
  if ((profiles.data ?? []).length === 0) return <EmptyState title={t('catalogue.sandboxes.none')} compact />;
  return (
    <div className={styles.grid}>
      {profiles.data!.map((p) => (
        <Card key={p.slug} className={styles.card} role="region" aria-label={p.slug}>
          <div className={styles.head}>
            <Subtitle2 as="h2">{p.slug}</Subtitle2>
            {p.withinPolicy === false ? <Badge appearance="tint" color="danger">{t('catalogue.sandboxes.outside')}</Badge> : <Badge appearance="tint" color="success">{t('catalogue.sandboxes.within')}</Badge>}
          </div>
          {p.withinPolicy === false && (p.outsideRules ?? []).length > 0 && (
            <MessageBar intent="warning"><MessageBarBody>{t('problem.outsidePolicy', { rule: (p.outsideRules ?? []).join('; ') })}</MessageBarBody></MessageBar>
          )}
          <Caption1>{t('catalogue.sandboxes.isolation', { isolation: p.isolation })}</Caption1>
          <Caption1>{t('catalogue.sandboxes.limits', {
            processors: String(p.limits?.processors ?? '—'), memory: p.limits?.memoryBytes ? formatBytes(Number(p.limits.memoryBytes)) : '—',
            time: String(p.limits?.wallClock ?? '—'),
          })}</Caption1>
          <Caption1>{p.allowedDestinations.length > 0 ? t('catalogue.sandboxes.destinations', { list: p.allowedDestinations.join(', ') }) : t('catalogue.sandboxes.noNetwork')}</Caption1>
          {capabilities.data?.sandbox === true && p.withinPolicy !== false && <TryPane ws={ws} slug={p.slug} />}
        </Card>
      ))}
    </div>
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
      {canChange && <div className={styles.toolbar}><Button icon={<AddRegular />} onClick={() => { setName(''); setKind('api-key'); setSetting({ name: '', isNew: true }); }}>{t('catalogue.secrets.add')}</Button></div>}
      {(secrets.data ?? []).length === 0 ? <EmptyState title={t('catalogue.secrets.none')} compact /> : (
        <ul className={styles.list} aria-label={t('catalogue.tab.secrets')}>
          {secrets.data!.map((s) => (
            <li key={s.name} className={styles.head}>
              <span><Text weight="semibold">{s.name}</Text> <Caption1 className={styles.muted}>{t('catalogue.secrets.line', { kind: s.kind, when: formatRelative(s.updatedAt ?? s.createdAt), version: String(s.version) })}</Caption1></span>
              {canChange && (
                <span className={styles.head}>
                  <Button size="small" onClick={() => setSetting({ name: s.name, isNew: false })}>{t('catalogue.secrets.replace')}</Button>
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
          await api.PUT('/api/v1/workspaces/{workspace}/secrets/{name}', { params: { path: { workspace: ws, name: target } }, body: { value: typed, ...(setting!.isNew ? { kind } : {}) } });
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
      </FormDialog>
      <ConfirmDialog open={deleting !== null} title={t('catalogue.secrets.deleteTitle', { name: deleting ?? '' })} confirmLabel={t('catalogue.secrets.delete')} danger onClose={() => setDeleting(null)}
        onConfirm={async () => {
          try { await remove.mutateAsync(deleting!); } catch (error) {
            if (isApiError(error, 'studio.catalogue.in_use')) { setInUse(error.problem.details?.users ?? error.problem.detail ?? ''); throw error; }
            throw error;
          }
        }}>
        <Text>{t('catalogue.secrets.deleteBody')}</Text>
        {inUse && <MessageBar intent="warning"><MessageBarBody>{t('catalogue.secrets.inUse', { users: inUse })}</MessageBarBody></MessageBar>}
      </ConfirmDialog>
    </div>
  );
}
