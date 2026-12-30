// An app's triggers (design 06, section 7.3; L07, section 7): what starts it besides a person or a key. An app of kind schedule has its
// schedules, each with its next due time and how its last runs went; an app of kind webhook has its webhook, made with an address and a
// secret shown once, its secret rotated with an overlap, and its latest calls; an app of a flow may start on a topic of domain events.
// Whoever sees the app sees its triggers; a builder changes them, and only a builder sees a webhook's calls (the server's rules).
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowSyncRegular, CalendarClockRegular, DeleteRegular, EditRegular, PlugDisconnectedRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { App } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { asSchedule, asWebhook, asWebhookCall, webhookMethods, webhookSecurities, type Schedule, type Webhook } from '@/api/triggers';
import { fieldProblems } from '@/forms/serverErrors';
import { formatDateTime, formatRelative } from '@/lib/format';
import { useRequiredWorkspace } from '@/lib/session';
import { CodeBlock } from '@/ui/CodeBlock';
import { ConfirmDialog, FormDialog, OneTimeSecretDialog } from '@/ui/Dialogs';
import { ActionMenu } from '@/ui/Menus';
import { Button, Caption1, Card, Checkbox, Field, Input, makeStyles, Select, Subtitle2, Switch, Text, Textarea, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(360px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalM },
  item: { display: 'flex', alignItems: 'start', justifyContent: 'space-between', gap: tokens.spacingHorizontalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  warning: { color: tokens.colorPaletteRedForeground1 },
  facts: { display: 'grid', gridTemplateColumns: 'max-content 1fr', gap: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`, margin: 0 },
  table: { width: '100%', borderCollapse: 'collapse', '& th, & td': { textAlign: 'start', padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}` } },
});

/** The triggers an app's kind and design have, by the server's rules: schedules for kind schedule, a webhook for kind webhook, an event for a flow. */
export function triggersOf(app: App): { schedules: boolean; webhook: boolean; event: boolean } {
  return { schedules: app.kind === 'schedule', webhook: app.kind === 'webhook', event: app.design.kind === 'flow' };
}

export function hasTriggers(app: App): boolean {
  const t = triggersOf(app);
  return t.schedules || t.webhook || t.event;
}

/** A refusal's field errors by field, for the fields a form has; null when it has none of them, so that the dialog says the refusal itself. */
function placed(error: unknown, known: readonly string[]): Record<string, string> | null {
  const found = Object.fromEntries(fieldProblems(error).filter((p) => known.includes(p.field)).map((p) => [p.field, p.message]));
  return Object.keys(found).length > 0 ? found : null;
}

const invalid = (message: string | undefined) => (message ? { validationMessage: message, validationState: 'error' as const } : {});

function parseObject(text: string): Record<string, unknown> | null | undefined {
  if (text.trim() === '') return undefined;
  try {
    const value = JSON.parse(text) as unknown;
    return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

const browserZone = () => {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  } catch {
    return 'UTC';
  }
};

// ---- Schedules ----------------------------------------------------------------------------------------------------------------------------

function ScheduleDialog({ app, schedule, onClose }: { app: App; schedule: Schedule | null; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [cron, setCron] = useState(schedule?.cron ?? '0 9 * * 1-5');
  const [timeZone, setTimeZone] = useState(schedule?.timeZone ?? browserZone());
  const [text, setText] = useState(schedule?.input.text ?? '');
  const [fields, setFields] = useState(schedule && Object.keys(schedule.input.fields).length > 0 ? JSON.stringify(schedule.input.fields, null, 2) : '');
  const [onMissed, setOnMissed] = useState(schedule?.onMissed ?? 'run_once');
  const [enabled, setEnabled] = useState(schedule?.enabled ?? true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: async (body: { cron: string; timeZone: string; input: { text: string; fields?: Record<string, unknown> }; onMissed: string; enabled: boolean }) => {
      const path = { workspace: ws, app: app.slug };
      return asSchedule(schedule
        ? (await api.PATCH('/api/v1/workspaces/{workspace}/apps/{app}/schedules/{schedule}', { params: { path: { ...path, schedule: schedule.id } }, body })).data!
        : (await api.POST('/api/v1/workspaces/{workspace}/apps/{app}/schedules', { params: { path }, body })).data!);
    },
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: key(ws, 'apps', 'item', app.slug, 'schedules') });
      notify.success(schedule ? t('apps.triggers.schedules.saved') : t('apps.triggers.schedules.made'));
    },
  });
  return (
    <FormDialog open title={schedule ? t('apps.triggers.schedules.editTitle') : t('apps.triggers.schedules.new')} submitLabel={schedule ? t('apps.triggers.save') : t('apps.triggers.schedules.make')}
      submitDisabled={cron.trim() === ''} onClose={onClose}
      onSubmit={async () => {
        const parsed = parseObject(fields);
        if (parsed === null) { setErrors({ 'input.fields': t('apps.triggers.fieldsInvalid') }); return false; }
        try {
          await save.mutateAsync({ cron: cron.trim(), timeZone: timeZone.trim(), input: { text, ...(parsed ? { fields: parsed } : {}) }, onMissed, enabled });
          return true;
        } catch (e) {
          const found = placed(e, ['cron', 'timeZone', 'input.text', 'input.fields', 'onMissed']);
          if (!found) throw e;
          setErrors(found);
          return false;
        }
      }}>
      <Field label={t('apps.triggers.schedules.cron')} hint={t('apps.triggers.schedules.cronHint')} required {...invalid(errors.cron)}>
        <Input value={cron} onChange={(_, d) => { setCron(d.value); setErrors({}); }} spellCheck={false} />
      </Field>
      <Field label={t('apps.triggers.schedules.timeZone')} hint={t('apps.triggers.schedules.timeZoneHint')} {...invalid(errors.timeZone)}>
        <Input value={timeZone} onChange={(_, d) => { setTimeZone(d.value); setErrors({}); }} spellCheck={false} />
      </Field>
      <Field label={t('apps.triggers.message')} hint={t('apps.triggers.schedules.messageHint')} {...invalid(errors['input.text'])}>
        <Textarea value={text} onChange={(_, d) => { setText(d.value); setErrors({}); }} />
      </Field>
      {app.design.kind === 'flow' && (
        <Field label={t('apps.triggers.fields')} hint={t('apps.triggers.fieldsHint')} {...invalid(errors['input.fields'])}>
          <Textarea value={fields} onChange={(_, d) => { setFields(d.value); setErrors({}); }} spellCheck={false} />
        </Field>
      )}
      <Field label={t('apps.triggers.schedules.onMissed')} {...invalid(errors.onMissed)}>
        <Select value={onMissed} onChange={(_, d) => setOnMissed(d.value)}>
          <option value="run_once">{t('apps.triggers.schedules.runOnce')}</option>
          <option value="skip">{t('apps.triggers.schedules.skip')}</option>
        </Select>
      </Field>
      <Switch checked={enabled} onChange={(_, d) => setEnabled(d.checked)} label={t('apps.triggers.schedules.on')} />
    </FormDialog>
  );
}

function ScheduleItem({ app, schedule, canBuild, onEdit, onDelete }: { app: App; schedule: Schedule; canBuild: boolean; onEdit: () => void; onDelete: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const toggle = useMutation({
    mutationFn: async () => (await api.PATCH('/api/v1/workspaces/{workspace}/apps/{app}/schedules/{schedule}', {
      params: { path: { workspace: ws, app: app.slug, schedule: schedule.id } }, body: { enabled: !schedule.enabled },
    })).data!,
    onSuccess: () => void client.invalidateQueries({ queryKey: key(ws, 'apps', 'item', app.slug, 'schedules') }),
  });
  const label = t('apps.triggers.schedules.item', { cron: schedule.cron, zone: schedule.timeZone });
  return (
    <li className={styles.item} aria-label={label}>
      <div className={styles.card}>
        <div className={styles.row}>
          <Text weight="semibold" font="monospace">{schedule.cron}</Text>
          <Caption1 className={styles.muted}>{schedule.timeZone}</Caption1>
          <StatusBadge status={schedule.enabled ? 'enabled' : 'disabled'} />
        </div>
        <Caption1>
          {schedule.enabled && schedule.nextDueAt ? t('apps.triggers.schedules.next', { when: formatDateTime(schedule.nextDueAt) }) : t('apps.triggers.schedules.notDue')}
        </Caption1>
        {schedule.lastFiredAt && (
          <Caption1 className={styles.muted}>
            {t('apps.triggers.schedules.last', { when: formatRelative(schedule.lastFiredAt) })}
            {schedule.lastRunId && <> · <RouterLink to={`/w/${ws}/runs/${schedule.lastRunId}`}>{t('apps.runs.run', { id: schedule.lastRunId })}</RouterLink></>}
          </Caption1>
        )}
        {schedule.lastSkippedAt && <Caption1 className={styles.muted}>{t('apps.triggers.schedules.skipped', { when: formatRelative(schedule.lastSkippedAt) })}</Caption1>}
        {schedule.consecutiveFailures > 0 && (
          <Caption1 className={styles.warning}>{t('apps.triggers.schedules.failures', { count: schedule.consecutiveFailures })}</Caption1>
        )}
        {schedule.lastError && <Caption1 className={styles.muted}>{t('apps.triggers.schedules.lastError', { error: schedule.lastError })}</Caption1>}
        {toggle.error && <ErrorState error={toggle.error} compact />}
      </div>
      {canBuild && (
        <ActionMenu label={t('apps.triggers.schedules.actions', { name: label })} actions={[
          { id: 'edit', label: t('apps.triggers.edit'), icon: <EditRegular />, onSelect: onEdit },
          { id: 'toggle', label: schedule.enabled ? t('apps.triggers.schedules.pause') : t('apps.triggers.schedules.resume'), onSelect: () => toggle.mutate() },
          { id: 'delete', label: t('apps.triggers.delete'), icon: <DeleteRegular />, danger: true, onSelect: onDelete },
        ]} />
      )}
    </li>
  );
}

function Schedules({ app, canBuild }: { app: App; canBuild: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const schedules = useQuery({
    queryKey: key(ws, 'apps', 'item', app.slug, 'schedules'),
    queryFn: async ({ signal }) => ((await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/schedules', { signal, params: { path: { workspace: ws, app: app.slug } } })).data!.items ?? []).map(asSchedule),
  });
  const [editing, setEditing] = useState<Schedule | 'new' | null>(null);
  const [deleting, setDeleting] = useState<Schedule | null>(null);
  const items = schedules.data ?? [];
  return (
    <Card className={styles.card}>
      <div className={styles.head}>
        <Subtitle2 as="h2">{t('apps.triggers.schedules.title')}</Subtitle2>
        {canBuild && items.length > 0 && <Button icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.triggers.schedules.new')}</Button>}
      </div>
      {schedules.isPending ? <SkeletonRows rows={2} label={t('app.loading')} />
        : schedules.error ? <ErrorState error={schedules.error} onRetry={() => void schedules.refetch()} compact />
          : items.length === 0 ? (
            <EmptyState icon={CalendarClockRegular} title={t('apps.triggers.schedules.none')} body={t('apps.triggers.schedules.noneBody')} compact
              action={canBuild ? <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.triggers.schedules.new')}</Button> : undefined} />
          ) : (
            <ul className={styles.list} aria-label={t('apps.triggers.schedules.title')}>
              {items.map((s) => <ScheduleItem key={s.id} app={app} schedule={s} canBuild={canBuild} onEdit={() => setEditing(s)} onDelete={() => setDeleting(s)} />)}
            </ul>
          )}
      {editing !== null && <ScheduleDialog app={app} schedule={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={deleting !== null} title={t('apps.triggers.schedules.deleteTitle', { cron: deleting?.cron ?? '' })} confirmLabel={t('apps.triggers.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          if (!deleting) return;
          await api.DELETE('/api/v1/workspaces/{workspace}/apps/{app}/schedules/{schedule}', { params: { path: { workspace: ws, app: app.slug, schedule: deleting.id } } });
          void client.invalidateQueries({ queryKey: key(ws, 'apps', 'item', app.slug, 'schedules') });
        }}>
        <Text>{t('apps.triggers.schedules.deleteBody')}</Text>
      </ConfirmDialog>
    </Card>
  );
}

// ---- Webhook ------------------------------------------------------------------------------------------------------------------------------

interface WebhookForm {
  security: string;
  methods: string[];
  header: string;
  username: string;
  issuer: string;
  audience: string;
  addresses: string;
  replayWindowSeconds: string;
  respond: string;
  resultTimeoutSeconds: string;
  enabled: boolean;
}

const formOf = (w: Webhook | null): WebhookForm => ({
  security: w?.security ?? 'hmac', methods: w?.methods ?? ['POST'], header: w?.header ?? '', username: w?.username ?? '', issuer: w?.issuer ?? '',
  audience: w?.audience ?? '', addresses: (w?.allowedAddresses ?? []).join('\n'), replayWindowSeconds: String(w?.replayWindowSeconds ?? 300),
  respond: w?.respond ?? 'accepted', resultTimeoutSeconds: String(w?.resultTimeoutSeconds ?? 30), enabled: w?.enabled ?? true,
});

function bodyOf(f: WebhookForm, made: boolean) {
  const addresses = f.addresses.split(/[\n,]/).map((a) => a.trim()).filter(Boolean);
  return {
    ...(made ? {} : { security: f.security }),
    methods: f.methods, allowedAddresses: addresses, respond: f.respond, enabled: f.enabled,
    replayWindowSeconds: Number(f.replayWindowSeconds), resultTimeoutSeconds: Number(f.resultTimeoutSeconds),
    ...(f.security === 'token' && f.header.trim() ? { header: f.header.trim() } : {}),
    ...(f.security === 'basic' ? { username: f.username.trim() } : {}),
    ...(f.security === 'jwt' ? { issuer: f.issuer.trim(), audience: f.audience.trim() } : {}),
  };
}

const webhookFields = ['security', 'methods', 'header', 'username', 'issuer', 'audience', 'allowedAddresses', 'replayWindowSeconds', 'respond', 'resultTimeoutSeconds'];

const outcomes = ['accepted', 'completed', 'refused', 'unauthorised', 'replayed', 'too_large', 'failed'] as const;
const isOutcome = (o: string): o is (typeof outcomes)[number] => (outcomes as readonly string[]).includes(o);
const isSecurity = (s: string): s is (typeof webhookSecurities)[number] => (webhookSecurities as readonly string[]).includes(s);

function WebhookDialog({ app, webhook, onClose, onMade }: { app: App; webhook: Webhook | null; onClose: () => void; onMade: (url: string | undefined, secret: string | undefined) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [form, setForm] = useState<WebhookForm>(() => formOf(webhook));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const change = (next: Partial<WebhookForm>) => { setForm((f) => ({ ...f, ...next })); setErrors({}); };
  const save = useMutation({
    mutationFn: async () => (await api.PUT('/api/v1/workspaces/{workspace}/apps/{app}/webhook', { params: { path: { workspace: ws, app: app.slug } }, body: bodyOf(form, webhook !== null) })).data!,
    onSuccess: (answer) => {
      client.setQueryData(key(ws, 'apps', 'item', app.slug, 'webhook'), asWebhook(answer.webhook));
      if (webhook === null) onMade(answer.url ?? undefined, answer.secret ?? undefined);
      else notify.success(t('apps.triggers.webhook.saved'));
    },
  });
  const signed = form.security === 'hmac' || form.security === 'jwt';
  return (
    <FormDialog open title={webhook ? t('apps.triggers.webhook.editTitle') : t('apps.triggers.webhook.make')} submitLabel={webhook ? t('apps.triggers.save') : t('apps.triggers.webhook.makeSubmit')}
      submitDisabled={form.methods.length === 0} onClose={onClose}
      onSubmit={async () => {
        try {
          await save.mutateAsync();
          return true;
        } catch (e) {
          const found = placed(e, webhookFields);
          if (!found) throw e;
          setErrors(found);
          return false;
        }
      }}>
      <Field label={t('apps.triggers.webhook.security')} hint={webhook ? t('apps.triggers.webhook.securityFixed') : t(`apps.triggers.webhook.securityHint.${isSecurity(form.security) ? form.security : 'hmac'}`)} {...invalid(errors.security)}>
        <Select value={form.security} disabled={webhook !== null} onChange={(_, d) => change({ security: d.value })}>
          {webhookSecurities.map((s) => <option key={s} value={s}>{t(`apps.triggers.webhook.securityKind.${s}`)}</option>)}
        </Select>
      </Field>
      {/* A group of its own, not a Field: a Field would name each checkbox by its own label. */}
      <div role="group" aria-label={t('apps.triggers.webhook.methods')}>
        <Text weight="semibold" block>{t('apps.triggers.webhook.methods')}</Text>
        {webhookMethods.map((m) => (
          <Checkbox key={m} label={m} checked={form.methods.includes(m)}
            onChange={(_, d) => change({ methods: d.checked ? [...form.methods, m] : form.methods.filter((x) => x !== m) })} />
        ))}
        {errors.methods && <Text role="alert" block>{errors.methods}</Text>}
      </div>
      {form.security === 'token' && (
        <Field label={t('apps.triggers.webhook.header')} hint={t('apps.triggers.webhook.headerHint')} {...invalid(errors.header)}>
          <Input value={form.header} onChange={(_, d) => change({ header: d.value })} spellCheck={false} />
        </Field>
      )}
      {form.security === 'basic' && (
        <Field label={t('apps.triggers.webhook.username')} required {...invalid(errors.username)}>
          <Input value={form.username} onChange={(_, d) => change({ username: d.value })} autoComplete="off" />
        </Field>
      )}
      {form.security === 'jwt' && (
        <>
          <Field label={t('apps.triggers.webhook.issuer')} {...invalid(errors.issuer)}><Input value={form.issuer} onChange={(_, d) => change({ issuer: d.value })} /></Field>
          <Field label={t('apps.triggers.webhook.audience')} {...invalid(errors.audience)}><Input value={form.audience} onChange={(_, d) => change({ audience: d.value })} /></Field>
        </>
      )}
      <Field label={t('apps.triggers.webhook.addresses')} hint={form.security === 'none' ? t('apps.triggers.webhook.addressesRequired') : t('apps.triggers.webhook.addressesHint')}
        required={form.security === 'none'} {...invalid(errors.allowedAddresses)}>
        <Textarea value={form.addresses} onChange={(_, d) => change({ addresses: d.value })} spellCheck={false} />
      </Field>
      {signed && (
        <Field label={t('apps.triggers.webhook.replayWindow')} hint={t('apps.triggers.webhook.replayWindowHint')} {...invalid(errors.replayWindowSeconds)}>
          <Input type="number" min={1} max={3600} value={form.replayWindowSeconds} onChange={(_, d) => change({ replayWindowSeconds: d.value })} />
        </Field>
      )}
      <Field label={t('apps.triggers.webhook.respond')} {...invalid(errors.respond)}>
        <Select value={form.respond} onChange={(_, d) => change({ respond: d.value })}>
          <option value="accepted">{t('apps.triggers.webhook.respondAccepted')}</option>
          <option value="result">{t('apps.triggers.webhook.respondResult')}</option>
        </Select>
      </Field>
      {form.respond === 'result' && (
        <Field label={t('apps.triggers.webhook.resultTimeout')} hint={t('apps.triggers.webhook.resultTimeoutHint')} {...invalid(errors.resultTimeoutSeconds)}>
          <Input type="number" min={1} max={300} value={form.resultTimeoutSeconds} onChange={(_, d) => change({ resultTimeoutSeconds: d.value })} />
        </Field>
      )}
      <Switch checked={form.enabled} onChange={(_, d) => change({ enabled: d.checked })} label={t('apps.triggers.webhook.on')} />
    </FormDialog>
  );
}

const overlaps = [
  [0, 'apps.triggers.webhook.overlapOption.s0'],
  [3600, 'apps.triggers.webhook.overlapOption.s3600'],
  [86_400, 'apps.triggers.webhook.overlapOption.s86400'],
  [604_800, 'apps.triggers.webhook.overlapOption.s604800'],
] as const;

function RotateDialog({ app, onClose, onRotated }: { app: App; onClose: () => void; onRotated: (secret: string) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const ws = useRequiredWorkspace().slug;
  const [overlap, setOverlap] = useState('86400');
  return (
    <FormDialog open title={t('apps.triggers.webhook.rotateTitle')} submitLabel={t('apps.triggers.webhook.rotate')} onClose={onClose}
      onSubmit={async () => {
        const answer = (await api.POST('/api/v1/workspaces/{workspace}/apps/{app}/webhook:rotate', {
          params: { path: { workspace: ws, app: app.slug } }, body: { overlapSeconds: Number(overlap) },
        })).data!;
        client.setQueryData(key(ws, 'apps', 'item', app.slug, 'webhook'), asWebhook(answer.webhook));
        if (answer.secret) onRotated(answer.secret);
        return true;
      }}>
      <Text>{t('apps.triggers.webhook.rotateBody')}</Text>
      <Field label={t('apps.triggers.webhook.overlap')} hint={overlap === '0' ? t('apps.triggers.webhook.overlapNone') : t('apps.triggers.webhook.overlapHint')}>
        <Select value={overlap} onChange={(_, d) => setOverlap(d.value)}>
          {overlaps.map(([seconds, text]) => <option key={seconds} value={String(seconds)}>{t(text)}</option>)}
        </Select>
      </Field>
    </FormDialog>
  );
}

/** How another system calls the webhook: the address and the proof its security asks for, with placeholders for what was shown once. */
export function callExample(webhook: Webhook, origin: string): string {
  const method = webhook.methods.includes('POST') ? 'POST' : (webhook.methods[0] ?? 'POST');
  const lines = [`curl -X ${method} "${origin}${webhook.url.replace('…', '<rest-of-token>')}" \\`];
  if (webhook.security === 'hmac') lines.push('  -H "X-Prism-Signature: t=<unix-seconds>,v1=<hex HMAC-SHA256 of \'<unix-seconds>.<body>\' under the secret>" \\');
  if (webhook.security === 'token') lines.push(`  -H "${webhook.header ?? 'X-Prism-Token'}: <secret>" \\`);
  if (webhook.security === 'basic') lines.push(`  -u "${webhook.username ?? '<user>'}:<secret>" \\`);
  if (webhook.security === 'jwt') lines.push('  -H "Authorization: Bearer <HS256 token signed with the secret>" \\');
  if (method !== 'GET' && method !== 'DELETE') {
    lines.push('  -H "Content-Type: application/json" \\');
    lines.push(`  -d '{ "text": "Hello" }'`);
  } else {
    lines[lines.length - 1] = lines[lines.length - 1]!.replace(/ \\$/, '');
  }
  return lines.join('\n');
}

function WebhookCalls({ app }: { app: App }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const calls = useQuery({
    queryKey: key(ws, 'apps', 'item', app.slug, 'webhook', 'calls'),
    queryFn: async ({ signal }) => ((await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/webhook/calls', {
      signal, params: { path: { workspace: ws, app: app.slug }, query: { limit: 20 } },
    })).data!.items ?? []).map(asWebhookCall),
  });
  if (calls.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (calls.error) return <ErrorState error={calls.error} onRetry={() => void calls.refetch()} compact />;
  if (calls.data.length === 0) return <Text className={styles.muted}>{t('apps.triggers.webhook.noCalls')}</Text>;
  return (
    <table className={styles.table} aria-label={t('apps.triggers.webhook.calls')}>
      <thead>
        <tr>
          <th scope="col">{t('apps.triggers.webhook.callWhen')}</th>
          <th scope="col">{t('apps.triggers.webhook.callFrom')}</th>
          <th scope="col">{t('apps.triggers.webhook.callAnswer')}</th>
          <th scope="col">{t('apps.triggers.webhook.callRun')}</th>
        </tr>
      </thead>
      <tbody>
        {calls.data.map((c) => (
          <tr key={c.id}>
            <td>{formatDateTime(c.receivedAt)} · {c.method}</td>
            <td>{c.sourceAddress ?? '—'}</td>
            <td>{c.status} · {isOutcome(c.outcome) ? t(`apps.triggers.webhook.outcome.${c.outcome}`) : c.outcome}</td>
            <td>{c.run ? <RouterLink to={`/w/${ws}/runs/${c.run}`}>{t('apps.runs.run', { id: c.run })}</RouterLink> : '—'}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function WebhookCard({ app, canBuild }: { app: App; canBuild: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const webhook = useQuery({
    queryKey: key(ws, 'apps', 'item', app.slug, 'webhook'),
    // None yet is an answer, not a failure: the server says not found.
    queryFn: async ({ signal }) => {
      try {
        return asWebhook((await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/webhook', { signal, params: { path: { workspace: ws, app: app.slug } } })).data!);
      } catch (e) {
        if (isApiError(e, 'studio.not_found')) return null;
        throw e;
      }
    },
  });
  const [editing, setEditing] = useState<'new' | 'edit' | null>(null);
  const [rotating, setRotating] = useState(false);
  const [deleting, setDeleting] = useState(false);
  // What is shown once lives here until its dialog closes: the whole address and the secret, one after the other.
  const [once, setOnce] = useState<{ title: string; value: string }[]>([]);
  const toggle = useMutation({
    mutationFn: async (enabled: boolean) => (await api.PUT('/api/v1/workspaces/{workspace}/apps/{app}/webhook', { params: { path: { workspace: ws, app: app.slug } }, body: { enabled } })).data!,
    onSuccess: (answer) => client.setQueryData(key(ws, 'apps', 'item', app.slug, 'webhook'), asWebhook(answer.webhook)),
  });
  // When the page was opened, to leave out an overlap that has already ended.
  const [openedAt] = useState(() => Date.now());
  const w = webhook.data;
  const origin = window.location.origin;
  return (
    <>
      <Card className={styles.card}>
        <div className={styles.head}>
          <Subtitle2 as="h2">{t('apps.triggers.webhook.title')}</Subtitle2>
          {w && <StatusBadge status={w.enabled ? 'enabled' : 'disabled'} />}
          {w && canBuild && (
            <ActionMenu label={t('apps.triggers.webhook.actions')} actions={[
              { id: 'edit', label: t('apps.triggers.edit'), icon: <EditRegular />, onSelect: () => setEditing('edit') },
              ...(w.security !== 'none' ? [{ id: 'rotate', label: t('apps.triggers.webhook.rotate'), icon: <ArrowSyncRegular />, onSelect: () => setRotating(true) }] : []),
              { id: 'toggle', label: w.enabled ? t('apps.triggers.webhook.turnOff') : t('apps.triggers.webhook.turnOn'), onSelect: () => toggle.mutate(!w.enabled) },
              { id: 'delete', label: t('apps.triggers.delete'), icon: <DeleteRegular />, danger: true, onSelect: () => setDeleting(true) },
            ]} />
          )}
        </div>
        {webhook.isPending ? <SkeletonRows rows={3} label={t('app.loading')} />
          : webhook.error ? <ErrorState error={webhook.error} onRetry={() => void webhook.refetch()} compact />
            : !w ? (
              <EmptyState icon={PlugDisconnectedRegular} title={t('apps.triggers.webhook.none')} body={t('apps.triggers.webhook.noneBody')} compact
                action={canBuild ? <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>{t('apps.triggers.webhook.make')}</Button> : undefined} />
            ) : (
              <>
                <Field label={t('apps.triggers.webhook.address')} hint={t('apps.triggers.webhook.addressHint')}>
                  <Input value={`${origin}${w.url}`} readOnly />
                </Field>
                <dl className={styles.facts}>
                  <dt>{t('apps.triggers.webhook.security')}</dt><dd>{isSecurity(w.security) ? t(`apps.triggers.webhook.securityKind.${w.security}`) : w.security}</dd>
                  <dt>{t('apps.triggers.webhook.methods')}</dt><dd>{w.methods.join(', ')}</dd>
                  <dt>{t('apps.triggers.webhook.respond')}</dt>
                  <dd>{w.respond === 'result' ? t('apps.triggers.webhook.respondResultAfter', { seconds: w.resultTimeoutSeconds }) : t('apps.triggers.webhook.respondAccepted')}</dd>
                  <dt>{t('apps.triggers.webhook.addresses')}</dt><dd>{w.allowedAddresses.length > 0 ? w.allowedAddresses.join(', ') : t('apps.triggers.webhook.anyAddress')}</dd>
                  <dt>{t('apps.triggers.webhook.rotated')}</dt><dd>{formatRelative(w.rotatedAt)}</dd>
                </dl>
                {w.previousSecretExpiresAt && new Date(w.previousSecretExpiresAt).getTime() > openedAt && (
                  <Caption1 role="note">{t('apps.triggers.webhook.previousUntil', { when: formatDateTime(w.previousSecretExpiresAt) })}</Caption1>
                )}
                <Caption1>{t('apps.triggers.webhook.howToCall')}</Caption1>
                <CodeBlock code={callExample(w, origin)} language="bash" />
                <Caption1 className={styles.muted}>{t('apps.triggers.webhook.inputNote')}</Caption1>
                {toggle.error && <ErrorState error={toggle.error} compact />}
              </>
            )}
      </Card>
      {w && canBuild && (
        <Card className={styles.card}>
          <Subtitle2 as="h2">{t('apps.triggers.webhook.calls')}</Subtitle2>
          <WebhookCalls app={app} />
        </Card>
      )}
      {editing !== null && (
        <WebhookDialog app={app} webhook={editing === 'edit' ? w ?? null : null} onClose={() => setEditing(null)}
          onMade={(url, secret) => setOnce([
            ...(url ? [{ title: t('apps.triggers.webhook.newAddress'), value: `${origin}${url}` }] : []),
            ...(secret ? [{ title: t('apps.triggers.webhook.newSecret'), value: secret }] : []),
          ])} />
      )}
      {rotating && <RotateDialog app={app} onClose={() => setRotating(false)} onRotated={(secret) => setOnce([{ title: t('apps.triggers.webhook.rotatedSecret'), value: secret }])} />}
      <OneTimeSecretDialog open={once.length > 0} title={once[0]?.title ?? ''} value={once[0]?.value ?? ''} onClose={() => setOnce((list) => list.slice(1))} />
      <ConfirmDialog open={deleting} title={t('apps.triggers.webhook.deleteTitle')} confirmLabel={t('apps.triggers.delete')} danger onClose={() => setDeleting(false)}
        onConfirm={async () => {
          await api.DELETE('/api/v1/workspaces/{workspace}/apps/{app}/webhook', { params: { path: { workspace: ws, app: app.slug } } });
          client.setQueryData(key(ws, 'apps', 'item', app.slug, 'webhook'), null);
          notify.success(t('apps.triggers.webhook.deleted'));
        }}>
        <Text>{t('apps.triggers.webhook.deleteBody')}</Text>
      </ConfirmDialog>
    </>
  );
}

// ---- Event --------------------------------------------------------------------------------------------------------------------------------

function EventCard({ app, canBuild }: { app: App; canBuild: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const event = useQuery({
    queryKey: key(ws, 'apps', 'item', app.slug, 'event'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}/event', { signal, params: { path: { workspace: ws, app: app.slug } } })).data!.topic ?? '',
  });
  const [topic, setTopic] = useState<string | null>(null);
  const [error, setError] = useState<string | undefined>(undefined);
  const set = useMutation({
    mutationFn: async (next: string) => (await api.PUT('/api/v1/workspaces/{workspace}/apps/{app}/event', { params: { path: { workspace: ws, app: app.slug } }, body: { topic: next } })).data!,
    onSuccess: (answer) => {
      client.setQueryData(key(ws, 'apps', 'item', app.slug, 'event'), answer.topic ?? '');
      setTopic(null);
      notify.success(answer.topic ? t('apps.triggers.event.saved', { topic: answer.topic }) : t('apps.triggers.event.cleared'));
    },
    onError: (e) => setError(placed(e, ['topic'])?.topic),
  });
  const current = event.data ?? '';
  const value = topic ?? current;
  return (
    <Card className={styles.card}>
      <Subtitle2 as="h2">{t('apps.triggers.event.title')}</Subtitle2>
      {event.isPending ? <SkeletonRows rows={1} label={t('app.loading')} /> : event.error ? <ErrorState error={event.error} onRetry={() => void event.refetch()} compact /> : (
        <>
          <Text>{current ? t('apps.triggers.event.startsOn', { topic: current }) : t('apps.triggers.event.none')}</Text>
          {canBuild && (
            <form className={styles.card} noValidate onSubmit={(e) => { e.preventDefault(); setError(undefined); set.mutate(value.trim()); }}>
              <Field label={t('apps.triggers.event.topic')} hint={t('apps.triggers.event.topicHint')} {...invalid(error)}>
                <Input value={value} onChange={(_, d) => { setTopic(d.value); setError(undefined); }} spellCheck={false} />
              </Field>
              <div className={styles.row}>
                <Button type="submit" appearance="primary" disabled={set.isPending || value.trim() === current}>{t('apps.triggers.save')}</Button>
                {current && <Button disabled={set.isPending} onClick={() => { setError(undefined); set.mutate(''); }}>{t('apps.triggers.event.clear')}</Button>}
              </div>
              {set.error && !error && <ErrorState error={set.error} compact />}
            </form>
          )}
        </>
      )}
    </Card>
  );
}

export function TriggersTab({ app, canBuild }: { app: App; canBuild: boolean }) {
  const styles = useStyles();
  const which = triggersOf(app);
  return (
    <div className={styles.grid}>
      {which.schedules && <Schedules app={app} canBuild={canBuild} />}
      {which.webhook && <WebhookCard app={app} canBuild={canBuild} />}
      {which.event && <EventCard app={app} canBuild={canBuild} />}
    </div>
  );
}
