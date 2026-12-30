// Sandbox profiles (design 12, section 6.9; STU-CAT-9, STU-AGT-9): each profile's isolation, limits and destinations, "Within policy" or
// "Outside policy" with the rule, and a try pane that runs code where the deployment has the capability. An administrator adds and changes a
// profile within the policy in force (its least isolation and widest limits are shown beside each field, and a value beyond them is refused
// here as the server refuses it), checks the isolation the provider gives, and deletes a profile after a confirmation that says what stops.
// A profile shows the live versions that pin it; the confirmation names them, and so does the server's refusal while one still does.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular, EditRegular, PlayRegular, ShieldCheckmarkRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import type { components } from '@/api/schema.gen';
import { fieldProblems } from '@/forms/serverErrors';
import { formatBytes, formatDuration, formatNumber } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import {
  Badge, Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Text, Textarea, tokens, Tooltip,
} from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { DesignLinks, namesOf } from '@/ui/UsedByLinks';

const useStyles = makeStyles({
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  pair: { display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fit, minmax(180px, 1fr))' },
  pre: { margin: 0, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, whiteSpace: 'pre-wrap', backgroundColor: tokens.colorNeutralBackground3, padding: tokens.spacingHorizontalS, borderRadius: tokens.borderRadiusMedium },
  toolbar: { display: 'flex', gap: tokens.spacingHorizontalS, marginBlockEnd: tokens.spacingVerticalM },
  muted: { color: tokens.colorNeutralForeground3 },
});

type Profile = components['schemas']['SandboxProfileView'];
type Bounds = components['schemas']['EffectivePolicy'];

/** The isolation levels, weakest first (Isolations in the server's policy). */
export const isolationLevels = ['SharedKernel', 'UserSpaceKernel', 'VirtualMachine'] as const;
type Isolation = (typeof isolationLevels)[number];

/** A level's rank, weakest first; -1 for none or one the server does not know. */
export function isolationRank(isolation: string | null | undefined): number {
  return isolation ? isolationLevels.findIndex((i) => i.toLowerCase() === isolation.toLowerCase()) : -1;
}

/** The seconds of a wall-clock time as the server writes a time span ("00:00:30", "1.02:00:00"), or as ISO 8601 ("PT30S"). */
export function secondsOf(value: string | null | undefined): number | undefined {
  if (!value) return undefined;
  const span = /^(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})(?:\.\d+)?$/.exec(value);
  if (span) return Number(span[1] ?? 0) * 86_400 + Number(span[2]) * 3600 + Number(span[3]) * 60 + Number(span[4]);
  const iso = /^P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+(?:\.\d+)?)S)?)?$/.exec(value);
  if (iso && value !== 'P' && value !== 'PT') return Number(iso[1] ?? 0) * 86_400 + Number(iso[2] ?? 0) * 3600 + Number(iso[3] ?? 0) * 60 + Math.round(Number(iso[4] ?? 0));
  return undefined;
}

/** Seconds as a time span the server reads: [d.]hh:mm:ss. */
export function timeSpanOf(seconds: number): string {
  const days = Math.floor(seconds / 86_400);
  const rest = seconds % 86_400;
  const two = (n: number) => String(n).padStart(2, '0');
  const clock = `${two(Math.floor(rest / 3600))}:${two(Math.floor((rest % 3600) / 60))}:${two(rest % 60)}`;
  return days > 0 ? `${days}.${clock}` : clock;
}

const megabyte = 1024 * 1024;
const kilobyte = 1024;
// The server's rules for a profile's name and a destination (SandboxProfileService.Slug and Destination).
const slugRule = /^[a-z][a-z0-9-]{0,62}$/;
const destinationRule = /^[A-Za-z0-9.-]+:\d{1,5}$/;

/** The form as typed: numbers stay text until saved, so that an empty field is "the provider's default". */
interface ProfileForm { slug: string; isolation: Isolation; processors: string; memory: string; time: string; output: string; destinations: string; idle: string }

/** A field of the form, keyed by the name the server gives its limit in a field error. */
const limitFields = { processors: 'processors', memoryBytes: 'memory', wallClock: 'time', outputBytes: 'output' } as const;
type FormField = keyof ProfileForm;

function formOf(profile: Profile | null, bounds: Bounds | undefined): ProfileForm {
  const least = isolationRank(bounds?.minimumIsolation);
  if (!profile) {
    return { slug: '', isolation: isolationLevels[Math.max(least, 1)]!, processors: '', memory: '', time: '', output: '', destinations: '', idle: '300' };
  }
  const limits = profile.limits ?? {};
  const seconds = secondsOf(limits.wallClock);
  return {
    slug: profile.slug,
    isolation: isolationLevels[Math.max(isolationRank(profile.isolation), 0)]!,
    processors: limits.processors != null ? String(limits.processors) : '',
    memory: limits.memoryBytes != null ? String(Math.round(Number(limits.memoryBytes) / megabyte)) : '',
    time: seconds !== undefined ? String(seconds) : '',
    output: limits.outputBytes != null ? String(Math.round(Number(limits.outputBytes) / kilobyte)) : '',
    destinations: profile.allowedDestinations.join('\n'),
    idle: String(profile.idleLimitSeconds),
  };
}

const linesOf = (text: string) => text.split(/[\n,]/).map((d) => d.trim()).filter((d) => d !== '');

/** The policy's widest limits in the form's units: processors, megabytes, seconds and kilobytes. */
function widest(bounds: Bounds | undefined) {
  const w = bounds?.widestLimits ?? {};
  return {
    processors: w.processors != null ? Number(w.processors) : undefined,
    memory: w.memoryBytes != null ? Number(w.memoryBytes) / megabyte : undefined,
    time: secondsOf(w.wallClock),
    output: w.outputBytes != null ? Number(w.outputBytes) / kilobyte : undefined,
  };
}

function ProfileDialog({ ws, profile, isNew, bounds, taken, onClose }: {
  ws: string; profile: Profile | null; isNew: boolean; bounds: Bounds | undefined; taken: readonly string[]; onClose: () => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const [form, setForm] = useState<ProfileForm>(() => formOf(profile, bounds));
  const [tried, setTried] = useState(false);
  const [server, setServer] = useState<Partial<Record<FormField, string>>>({});
  const change = (next: Partial<ProfileForm>) => setForm({ ...form, ...next });
  const most = widest(bounds);
  const least = isolationRank(bounds?.minimumIsolation);

  // A limit is a number above zero and within the policy's widest; where the policy has a widest, the limit cannot be left to the provider.
  const limit = (text: string, bound: number | undefined, whole: boolean, show: (n: number) => string): string | undefined => {
    if (text.trim() === '') return bound !== undefined ? t('catalogue.sandboxProfile.limitRequired', { limit: show(bound) }) : undefined;
    const n = Number(text);
    if (!Number.isFinite(n) || n <= 0 || (whole && !Number.isInteger(n))) return whole ? t('catalogue.sandboxProfile.wholeAboveZero') : t('catalogue.sandboxProfile.aboveZero');
    return bound !== undefined && n > bound ? t('catalogue.sandboxProfile.aboveLimit', { limit: show(bound) }) : undefined;
  };
  const showMemory = (mb: number) => formatBytes(mb * megabyte);
  const showTime = (s: number) => formatDuration(s * 1000);
  const showOutput = (kb: number) => formatBytes(kb * kilobyte);
  const badDestination = linesOf(form.destinations).find((d) => !destinationRule.test(d));
  const idle = Number(form.idle);
  const errors: Record<FormField, string | undefined> = {
    slug: !isNew ? undefined : !slugRule.test(form.slug) ? t('catalogue.sandboxProfile.slugRule') : taken.includes(form.slug) ? t('catalogue.sandboxProfile.slugTaken', { name: form.slug }) : undefined,
    isolation: least >= 0 && isolationRank(form.isolation) < least ? t('catalogue.sandboxProfile.isolationBelow', { least: t(`catalogue.sandboxProfile.isolationOf.${isolationLevels[least]!}`) }) : undefined,
    processors: limit(form.processors, most.processors, false, (n) => formatNumber(n)),
    memory: limit(form.memory, most.memory, true, showMemory),
    time: limit(form.time, most.time, true, showTime),
    output: limit(form.output, most.output, true, showOutput),
    destinations: badDestination !== undefined ? t('catalogue.sandboxProfile.destinationRule', { destination: badDestination }) : undefined,
    idle: !Number.isInteger(idle) || idle < 1 || idle > 86_400 ? t('catalogue.sandboxProfile.idleRule') : undefined,
  };
  const valid = Object.values(errors).every((e) => e === undefined);
  const message = (field: FormField) => (tried ? errors[field] : undefined) ?? server[field] ?? null;
  const hint = (bound: number | undefined, show: (n: number) => string) => (bound !== undefined ? t('catalogue.sandboxProfile.policyAllows', { limit: show(bound) }) : t('catalogue.sandboxProfile.providerDefault'));

  return (
    <FormDialog open title={isNew ? t('catalogue.sandboxProfile.add') : t('catalogue.sandboxProfile.editTitle', { name: form.slug })}
      submitLabel={t('catalogue.sandboxProfile.save')} onClose={onClose}
      onSubmit={async () => {
        setTried(true);
        setServer({});
        if (!valid) return false;
        const number = (text: string, scale = 1) => (text.trim() === '' ? null : Number(text) * scale);
        try {
          await api.PUT('/api/v1/workspaces/{workspace}/sandboxes/{slug}', {
            params: { path: { workspace: ws, slug: form.slug } },
            body: {
              isolation: form.isolation,
              limits: { processors: number(form.processors), memoryBytes: number(form.memory, megabyte), wallClock: form.time.trim() === '' ? null : timeSpanOf(Number(form.time)), outputBytes: number(form.output, kilobyte) },
              allowedDestinations: linesOf(form.destinations), idleLimitSeconds: idle,
            },
          });
        } catch (error) {
          // The server names the rule a profile is outside of (sandbox.widestLimits.processors) or the field it refused: each goes on its field.
          const placed: Partial<Record<FormField, string>> = {};
          const rest = fieldProblems(error).filter((p) => {
            const name = p.field.split('.').pop() ?? p.field;
            const field: FormField | undefined = name in limitFields ? limitFields[name as keyof typeof limitFields]
              : name === 'minimumIsolation' || name === 'isolation' ? 'isolation' : name === 'allowedDestinations' ? 'destinations' : name === 'idleLimitSeconds' ? 'idle' : name === 'slug' ? 'slug' : undefined;
            if (field) placed[field] = p.message;
            return field === undefined;
          });
          setServer(placed);
          if (Object.keys(placed).length > 0 && rest.length === 0) return false;
          throw error;
        }
        void client.invalidateQueries({ queryKey: key(ws, 'sandboxes') });
        notify.success(t('catalogue.sandboxProfile.saved', { name: form.slug }));
        return true;
      }}>
      {bounds?.sandboxAllowed === false && <MessageBar intent="warning"><MessageBarBody>{t('catalogue.sandboxProfile.notAllowed')}</MessageBarBody></MessageBar>}
      {isNew && (
        <Field label={t('catalogue.sandboxProfile.name')} hint={t('catalogue.sandboxProfile.nameHint')} validationMessage={message('slug')} required>
          <Input value={form.slug} onChange={(_, d) => change({ slug: d.value })} />
        </Field>
      )}
      <Field label={t('catalogue.sandboxProfile.isolation')} validationMessage={message('isolation')}
        {...(least >= 0 ? { hint: t('catalogue.sandboxProfile.isolationLeast', { least: t(`catalogue.sandboxProfile.isolationOf.${isolationLevels[least]!}`) }) } : {})}>
        <Select value={form.isolation} onChange={(_, d) => change({ isolation: d.value as Isolation })}>
          {isolationLevels.map((level, i) => <option key={level} value={level} disabled={i < least}>{t(`catalogue.sandboxProfile.isolationOf.${level}`)}</option>)}
        </Select>
      </Field>
      <div className={styles.pair}>
        <Field label={t('catalogue.sandboxProfile.processors')} hint={hint(most.processors, (n) => formatNumber(n))} validationMessage={message('processors')}>
          <Input type="number" inputMode="decimal" min={0} value={form.processors} onChange={(_, d) => change({ processors: d.value })} />
        </Field>
        <Field label={t('catalogue.sandboxProfile.memory')} hint={hint(most.memory, showMemory)} validationMessage={message('memory')}>
          <Input type="number" inputMode="numeric" min={0} value={form.memory} onChange={(_, d) => change({ memory: d.value })} />
        </Field>
        <Field label={t('catalogue.sandboxProfile.time')} hint={hint(most.time, showTime)} validationMessage={message('time')}>
          <Input type="number" inputMode="numeric" min={0} value={form.time} onChange={(_, d) => change({ time: d.value })} />
        </Field>
        <Field label={t('catalogue.sandboxProfile.output')} hint={hint(most.output, showOutput)} validationMessage={message('output')}>
          <Input type="number" inputMode="numeric" min={0} value={form.output} onChange={(_, d) => change({ output: d.value })} />
        </Field>
      </div>
      <Field label={t('catalogue.sandboxProfile.destinations')} hint={t('catalogue.sandboxProfile.destinationsHint')} validationMessage={message('destinations')}>
        <Textarea value={form.destinations} rows={3} onChange={(_, d) => change({ destinations: d.value })} />
      </Field>
      <Field label={t('catalogue.sandboxProfile.idle')} hint={t('catalogue.sandboxProfile.idleHint')} validationMessage={message('idle')}>
        <Input type="number" inputMode="numeric" min={1} max={86_400} value={form.idle} onChange={(_, d) => change({ idle: d.value })} />
      </Field>
    </FormDialog>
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
      <Field label={t('catalogue.sandboxes.language')}><Select value={language} onChange={(_, d) => setLanguage(d.value)}>{(['python', 'javascript'] as const).map((l) => <option key={l} value={l}>{t(`catalogue.sandboxes.lang.${l}`)}</option>)}</Select></Field>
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

/** The isolation the provider gives against the profile's, in words. */
function Probe({ ws, profile }: { ws: string; profile: Profile }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const probe = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/sandboxes/{slug}:probe', { params: { path: { workspace: ws, slug: profile.slug } } })).data!,
  });
  const isolationText = (i: string) => (isolationRank(i) >= 0 ? t(`catalogue.sandboxProfile.isolationOf.${isolationLevels[isolationRank(i)]!}`) : i);
  return (
    <div className={styles.card}>
      <span><Button size="small" icon={<ShieldCheckmarkRegular />} disabled={probe.isPending} onClick={() => probe.mutate()}>{t('catalogue.sandboxProfile.probe')}</Button></span>
      {probe.data && (
        <Caption1 role="status" style={{ color: probe.data.healthy ? tokens.colorPaletteGreenForeground1 : tokens.colorPaletteRedForeground1 }}>
          {probe.data.healthy
            ? t('catalogue.sandboxProfile.probeHealthy', { isolation: isolationText(probe.data.isolation) })
            : t('catalogue.sandboxProfile.probeUnhealthy', { isolation: isolationText(probe.data.isolation) })}
          {probe.data.detail ? ` ${probe.data.detail}` : ''}
        </Caption1>
      )}
      {probe.error && <ErrorState error={probe.error} compact />}
    </div>
  );
}

export function Sandboxes() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  // Managing, probing and trying profiles is the catalogue's administration (ManageCatalogue): an administrator or the owner.
  const canChange = atLeast(workspace.role, 'admin');
  const profiles = useQuery({ queryKey: key(ws, 'sandboxes', 'list'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/sandboxes', { signal, params: { path: { workspace: ws } } })).data! });
  // The try pane and the probe need a runtime in process: the deployment says so by its sandbox capability.
  const capabilities = useQuery({ queryKey: key(ws, 'catalog', 'capabilities'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/capabilities', { signal, params: { path: { workspace: ws } } })).data! });
  // The policy in force bounds a profile: its least isolation and widest limits.
  const policy = useQuery({ queryKey: key(ws, 'policy', 'view'), enabled: canChange, queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/policy', { signal, params: { path: { workspace: ws } } })).data! });
  const [editing, setEditing] = useState<{ profile: Profile | null } | null>(null);
  const [deleting, setDeleting] = useState<Profile | null>(null);
  // The live versions the server named when it refused a deletion: fresher than the list's.
  const [refusedFor, setRefusedFor] = useState<string[] | null>(null);
  if (profiles.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (profiles.error) return <ErrorState error={profiles.error} onRetry={() => void profiles.refetch()} />;
  const list = profiles.data ?? [];
  const bounds = policy.data?.effective;
  const isolationText = (i: string) => (isolationRank(i) >= 0 ? t(`catalogue.sandboxProfile.isolationOf.${isolationLevels[isolationRank(i)]!}`) : i);
  const seconds = (p: Profile) => secondsOf(p.limits?.wallClock);
  return (
    <div>
      {canChange && (
        <div className={styles.toolbar}>
          <Button icon={<AddRegular />} disabled={policy.isPending} onClick={() => setEditing({ profile: null })}>{t('catalogue.sandboxProfile.add')}</Button>
        </div>
      )}
      {list.length === 0 ? <EmptyState title={t('catalogue.sandboxes.none')} compact /> : (
        <div className={styles.grid}>
          {list.map((p) => (
            <Card key={p.slug} className={styles.card} role="region" aria-label={p.slug}>
              <div className={styles.head}>
                <Subtitle2 as="h2">{p.slug}</Subtitle2>
                <span className={styles.row}>
                  {p.withinPolicy === false ? <Badge appearance="tint" color="danger">{t('catalogue.sandboxes.outside')}</Badge> : <Badge appearance="tint" color="success">{t('catalogue.sandboxes.within')}</Badge>}
                  {canChange && (
                    <>
                      <Tooltip content={t('catalogue.sandboxProfile.edit', { name: p.slug })} relationship="label">
                        <Button appearance="subtle" icon={<EditRegular />} disabled={policy.isPending} onClick={() => setEditing({ profile: p })} />
                      </Tooltip>
                      <Tooltip content={t('catalogue.sandboxProfile.deleteNamed', { name: p.slug })} relationship="label">
                        <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => { setRefusedFor(null); setDeleting(p); }} />
                      </Tooltip>
                    </>
                  )}
                </span>
              </div>
              {p.withinPolicy === false && (p.outsideRules ?? []).length > 0 && (
                <MessageBar intent="warning"><MessageBarBody>{t('problem.outsidePolicy', { rule: (p.outsideRules ?? []).join('; ') })}</MessageBarBody></MessageBar>
              )}
              <Caption1>{t('catalogue.sandboxes.isolation', { isolation: isolationText(p.isolation) })}</Caption1>
              <Caption1>{t('catalogue.sandboxes.limits', {
                processors: p.limits?.processors != null ? formatNumber(Number(p.limits.processors)) : '—',
                memory: p.limits?.memoryBytes != null ? formatBytes(Number(p.limits.memoryBytes)) : '—',
                time: seconds(p) !== undefined ? formatDuration(seconds(p)! * 1000) : String(p.limits?.wallClock ?? '—'),
              })}</Caption1>
              <Caption1>{p.allowedDestinations.length > 0 ? t('catalogue.sandboxes.destinations', { list: p.allowedDestinations.join(', ') }) : t('catalogue.sandboxes.noNetwork')}</Caption1>
              {p.usedBy != null && (p.usedBy.length > 0
                ? <Caption1>{t('catalogue.sandboxProfile.usedBy')} <DesignLinks workspace={ws} items={p.usedBy} /></Caption1>
                : <Caption1 className={styles.muted}>{t('catalogue.sandboxProfile.unused')}</Caption1>)}
              {canChange && capabilities.data?.sandbox === true && <Probe ws={ws} profile={p} />}
              {canChange && capabilities.data?.sandbox === true && p.withinPolicy !== false && <TryPane ws={ws} slug={p.slug} />}
            </Card>
          ))}
        </div>
      )}
      {editing && <ProfileDialog ws={ws} profile={editing.profile} isNew={editing.profile === null} bounds={bounds} taken={list.map((p) => p.slug)} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={deleting !== null} title={t('catalogue.sandboxProfile.deleteTitle', { name: deleting?.slug ?? '' })} confirmLabel={t('catalogue.sandboxProfile.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          const slug = deleting!.slug;
          try {
            await api.DELETE('/api/v1/workspaces/{workspace}/sandboxes/{slug}', { params: { path: { workspace: ws, slug } } });
          } catch (error) {
            // Gone already (another administrator deleted it), or a live version pins it now: the list is read again, and the refusal's
            // versions are named.
            if (isApiError(error, 'studio.catalogue.in_use')) setRefusedFor(namesOf(error.problem.details?.versions));
            if (isApiError(error, 'studio.not_found') || isApiError(error, 'studio.catalogue.in_use')) void client.invalidateQueries({ queryKey: key(ws, 'sandboxes') });
            throw error;
          }
          void client.invalidateQueries({ queryKey: key(ws, 'sandboxes') });
          notify.success(t('catalogue.sandboxProfile.deleted', { name: slug }));
        }}>
        <Text>{t('catalogue.sandboxProfile.deleteBody')}</Text>
        {(refusedFor ?? deleting?.usedBy ?? []).length > 0 && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>{t('catalogue.sandboxProfile.inUse')} <DesignLinks workspace={ws} items={refusedFor ?? deleting?.usedBy ?? []} /></MessageBarBody>
          </MessageBar>
        )}
      </ConfirmDialog>
    </div>
  );
}
