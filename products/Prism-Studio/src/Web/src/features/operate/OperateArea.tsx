// Operate (design 12, section 6.11): usage over time by model, app, design and person, with unknown prices counted apart and never as zero,
// and an export; the audit records with filters, an export followed as an operation, and verification of the chain; evaluation sets with
// runs in progress, results case by case and a comparison of two runs; and health by component with what a degraded one affects.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, ArrowClockwiseRegular, ArrowDownloadRegular, BeakerRegular, CheckmarkCircleRegular, PlayRegular, ShieldCheckmarkRegular, StopRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Link as RouterLink, Routes, useLocation, useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { asUsagePoint, asUsageSums } from '@/api/usage';
import type { UsageSum } from '@/api/pending';
import { asEvaluationComparison, asEvaluationRun, asEvaluationSet, hasEnded, type EvaluationRun } from '@/api/evaluation';
import type { components } from '@/api/schema.gen';
import { formatBytes, formatDateTime, formatNumber, formatPercent, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { useUrlState } from '@/lib/urlState';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Badge, Button, Caption1, Card, Field, Input, Link, makeStyles, MessageBar, MessageBarBody, ProgressBar, Select, Subtitle2, Tab, TabList, Text, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock, SkeletonRows } from '@/ui/States';
import { fileNameOf, saveBlob } from './download';
import { EvaluationSetPage, SetDialog } from './EvaluationSets';
import { money, UsageChart } from './UsageChart';

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
  filters: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS, marginBlockEnd: tokens.spacingVerticalL },
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', alignItems: 'start' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** How often an operation or an evaluation run is read while it goes; tests shorten it. */
export const operateTiming = { pollMs: 1500 };

const periods = { week: 7, month: 30, quarter: 90 } as const;
const dimensions = ['model', 'app', 'design', 'person'] as const;

/** A summed cost in words: a priced part, and what could not be priced said apart; never zero for what is unknown (STU-OPS-2). */
export function costWithUnknown(row: { cost?: string | null; pricedCost?: string | null; unpricedCalls: number }, currency: string, t: (k: 'operate.usage.unpricedOnly' | 'operate.usage.plusUnpriced', v: { calls: string }) => string): string {
  const calls = formatNumber(row.unpricedCalls);
  // The server's cost is null when any call had no price; what the others cost is its priced part.
  const known = row.pricedCost ?? row.cost;
  if (known === null || known === undefined || known === '') return row.unpricedCalls > 0 ? t('operate.usage.unpricedOnly', { calls }) : '—';
  const priced = money(Number(known), currency);
  return row.unpricedCalls > 0 ? `${priced} · ${t('operate.usage.plusUnpriced', { calls })}` : priced;
}

function Usage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const [period, setPeriod] = useUrlState('period', 'month');
  const [by, setBy] = useUrlState('by', 'model');
  const [now] = useState(() => Date.now());
  const from = new Date(now - (periods[period as keyof typeof periods] ?? 30) * 86_400_000).toISOString().slice(0, 10);
  const series = useQuery({ queryKey: key(ws, 'usage', 'series', from), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/usage', { signal, params: { path: { workspace: ws }, query: { from } } })).data!.items.map(asUsagePoint) });
  const sums = useQuery({ queryKey: key(ws, 'usage', 'sums', from, by), queryFn: async ({ signal }) => asUsageSums((await api.GET('/api/v1/workspaces/{workspace}/usage/sums', { signal, params: { path: { workspace: ws }, query: { from, by } } })).data!) });
  const currency = sums.data?.currency ?? 'GBP';
  const exportCsv = () => {
    const rows = [['key', 'cost', 'currency', 'input_tokens', 'output_tokens', 'calls', 'unpriced_calls'], ...(sums.data?.rows ?? []).map((r) => [r.key, r.cost ?? '', currency, r.inputTokens, r.outputTokens, r.calls, r.unpricedCalls])];
    const blob = new Blob([rows.map((r) => r.join(',')).join('\n')], { type: 'text/csv' });
    if (typeof URL.createObjectURL !== 'function') return;
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = `usage-${ws}-${from}-by-${by}.csv`;
    a.click();
    URL.revokeObjectURL(a.href);
  };
  const columns: DataColumn<UsageSum>[] = [
    { id: 'key', header: t(`operate.usage.by.${(dimensions as readonly string[]).includes(by) ? (by as (typeof dimensions)[number]) : 'model'}`), cell: (r) => r.label, sortValue: (r) => r.label },
    { id: 'cost', header: t('operate.usage.cost'), cell: (r) => costWithUnknown(r, currency, t as never), align: 'end', sortValue: (r) => Number(r.pricedCost ?? r.cost ?? -1) },
    { id: 'tokens', header: t('operate.usage.tokens'), cell: (r) => t('operate.usage.tokenPair', { input: formatNumber(r.inputTokens), output: formatNumber(r.outputTokens) }), align: 'end', sortValue: (r) => r.inputTokens + r.outputTokens },
    { id: 'calls', header: t('operate.usage.calls'), cell: (r) => formatNumber(r.calls), align: 'end', sortValue: (r) => r.calls },
  ];
  return (
    <div>
      <div className={styles.filters}>
        <Field label={t('operate.usage.period')}>
          <Select value={period} onChange={(_, d) => setPeriod(d.value)}>{(Object.keys(periods) as (keyof typeof periods)[]).map((p) => <option key={p} value={p}>{t(`operate.usage.periods.${p}`)}</option>)}</Select>
        </Field>
        <Field label={t('operate.usage.byLabel')}>
          <Select value={by} onChange={(_, d) => setBy(d.value)}>{dimensions.map((d) => <option key={d} value={d}>{t(`operate.usage.by.${d}`)}</option>)}</Select>
        </Field>
        <Button icon={<ArrowDownloadRegular />} disabled={!sums.data} onClick={exportCsv}>{t('operate.usage.export')}</Button>
      </div>
      <Card className={styles.card}>
        <Subtitle2 as="h2">{t('operate.usage.overTime')}</Subtitle2>
        {series.isPending ? <SkeletonBlock lines={3} label={t('app.loading')} /> : series.error ? <ErrorState error={series.error} compact /> : <UsageChart points={series.data ?? []} label={t('operate.usage.chartLabel')} />}
        {sums.data && (
          <Text weight="semibold" aria-label={t('operate.usage.total')}>{t('operate.usage.totalIs', { value: costWithUnknown(sums.data.total, currency, t as never) })}</Text>
        )}
        {sums.data && sums.data.total.unpricedCalls > 0 && <Caption1>{t('operate.usage.unpricedNote', { calls: formatNumber(sums.data.total.unpricedCalls) })}</Caption1>}
      </Card>
      <DataTable label={t('operate.usage.table')} columns={columns} rows={sums.data?.rows} getRowId={(r) => r.key} isLoading={sums.isPending} error={sums.error}
        onRetry={() => void sums.refetch()} empty={<EmptyState title={t('operate.usage.none')} compact />} defaultSort={{ column: 'cost', direction: 'descending' }} />
    </div>
  );
}

/** An audit record as the server sends it (T11.4). */
type AuditItem = components['schemas']['AuditItem'];

function useOperation(ws: string, id: string | null) {
  return useQuery({
    queryKey: key(ws, 'operations', id ?? ''),
    enabled: id !== null,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/operations/{id}', { signal, params: { path: { workspace: ws, id: id! } } })).data!,
    refetchInterval: (q) => (q.state.data?.state === 'succeeded' || q.state.data?.state === 'failed' ? false : operateTiming.pollMs),
  });
}

function Audit() {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const [action, setAction] = useUrlState('action');
  const [actor, setActor] = useUrlState('actor');
  const [exportId, setExportId] = useState<string | null>(null);
  const audit = useQuery({
    queryKey: key(ws, 'audit', 'list', action, actor),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/audit', { signal, params: { path: { workspace: ws }, query: { limit: 200, ...(action ? { action } : {}), ...(actor ? { actor } : {}) } } })).data!,
  });
  const operation = useOperation(ws, exportId);
  const startExport = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/audit:export', { params: { path: { workspace: ws } }, body: { from: '1970-01-01', to: new Date().toISOString().slice(0, 10) } })).data!,
    onSuccess: (op) => setExportId(op.id),
  });
  const verify = useMutation({ mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/audit:verify', { params: { path: { workspace: ws } }, body: {} })).data! });
  const columns: DataColumn<AuditItem>[] = [
    { id: 'at', header: t('operate.audit.when'), cell: (r) => formatDateTime(r.at), sortValue: (r) => r.at },
    { id: 'actor', header: t('operate.audit.who'), cell: (r) => r.actor, sortValue: (r) => r.actor },
    { id: 'action', header: t('operate.audit.what'), cell: (r) => r.action, sortValue: (r) => r.action },
    { id: 'target', header: t('operate.audit.onWhat'), cell: (r) => `${r.target} ${r.targetId}` },
    { id: 'outcome', header: t('operate.audit.outcome'), cell: (r) => r.outcome },
    { id: 'details', header: t('operate.audit.details'), cell: (r) => Object.entries(r.details ?? {}).map(([k, v]) => `${k}: ${v}`).join(', ') },
  ];
  const result = operation.data?.result as { link?: string; sizeBytes?: number | string | null; expiresAt?: string | null } | undefined;
  // The export's file is fetched through the client, with its headers, so that an expired one says so in words rather than as a page of JSON.
  const download = useMutation({
    mutationFn: async (link: string) => {
      const file = link.slice(link.lastIndexOf('/') + 1);
      const answer = await api.GET('/api/v1/workspaces/{workspace}/exports/{file}', { params: { path: { workspace: ws, file } }, parseAs: 'blob' });
      saveBlob(fileNameOf(answer.response, `audit-${ws}-${file}`), answer.data as Blob);
    },
  });
  return (
    <div>
      <div className={styles.filters} role="group" aria-label={t('operate.audit.filters')}>
        <Field label={t('operate.audit.action')}><Input value={action} onChange={(_, d) => setAction(d.value)} /></Field>
        <Field label={t('operate.audit.actor')}><Input value={actor} onChange={(_, d) => setActor(d.value)} /></Field>
        <Button icon={<ArrowDownloadRegular />} disabled={startExport.isPending || (exportId !== null && operation.data?.state !== 'succeeded' && operation.data?.state !== 'failed')} onClick={() => startExport.mutate()}>{t('operate.audit.export')}</Button>
        <Button icon={<ShieldCheckmarkRegular />} disabled={verify.isPending} onClick={() => verify.mutate()}>{t('operate.audit.verify')}</Button>
      </div>
      {exportId !== null && (
        <MessageBar intent={operation.data?.state === 'succeeded' ? 'success' : operation.data?.state === 'failed' ? 'error' : 'info'} layout="multiline">
          <MessageBarBody>
            {operation.data?.state === 'succeeded'
              ? (
                <>
                  {t('operate.audit.exported')}{' '}
                  {result?.link && (
                    <Link href={result.link} aria-disabled={download.isPending || undefined}
                      onClick={(e) => { e.preventDefault(); if (!download.isPending) download.mutate(result.link!); }}>{t('operate.audit.download')}</Link>
                  )}
                  {(result?.sizeBytes !== undefined && result.sizeBytes !== null) || result?.expiresAt
                    ? <Caption1 block>{[result.sizeBytes !== undefined && result.sizeBytes !== null ? formatBytes(Number(result.sizeBytes)) : '', result.expiresAt ? t('operate.audit.until', { when: formatDateTime(result.expiresAt) }) : ''].filter(Boolean).join(' · ')}</Caption1>
                    : null}
                </>
              )
              : operation.data?.state === 'failed' ? (operation.data.error?.message ?? t('operate.audit.exportFailed'))
                : <><Text>{t('operate.audit.exporting')}</Text><ProgressBar value={Number(operation.data?.progress ?? 0)} max={1} aria-label={t('operate.audit.exportProgress')} /></>}
          </MessageBarBody>
        </MessageBar>
      )}
      {download.error && <ErrorState error={download.error} compact />}
      {verify.data && (
        <MessageBar intent={verify.data.valid ? 'success' : 'error'} role="status">
          <MessageBarBody>{verify.data.valid ? t('operate.audit.intact', { count: verify.data.checked }) : t('operate.audit.broken', { at: verify.data.firstBreak ?? '', count: verify.data.checked })}</MessageBarBody>
        </MessageBar>
      )}
      {verify.error && <ErrorState error={verify.error} compact />}
      <DataTable label={t('operate.audit.records')} columns={columns} rows={audit.data?.items} getRowId={(r) => r.id} isLoading={audit.isPending} error={audit.error}
        onRetry={() => void audit.refetch()} filtered={Boolean(action || actor)} onClearFilters={() => { setAction(''); setActor(''); }}
        empty={<EmptyState title={t('operate.audit.none')} compact />} defaultSort={{ column: 'at', direction: 'descending' }} />
    </div>
  );
}

function RunResults({ ws, set, run, canCancel }: { ws: string; set: string; run: EvaluationRun; canCancel: boolean }) {
  const { t } = useTranslation();
  const runOf = (r: EvaluationRun) => (r.version === undefined ? t('operate.eval.runOfDraft') : t('operate.eval.runOf', { version: r.version }));
  const styles = useStyles();
  const client = useQueryClient();
  const [cancelling, setCancelling] = useState(false);
  const detail = useQuery({
    queryKey: key(ws, 'evaluation', set, run.id),
    queryFn: async ({ signal }) => asEvaluationRun((await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}', { signal, params: { path: { workspace: ws, set, run: run.id } } })).data!),
    refetchInterval: (q) => (q.state.data && !hasEnded(q.state.data.state) ? operateTiming.pollMs : false),
  });
  const r = detail.data ?? run;
  if (detail.data && detail.data.state !== run.state) void client.invalidateQueries({ queryKey: key(ws, 'evaluation', set, 'runs') });
  return (
    <section className={styles.card} aria-label={runOf(r)}>
      <div className={styles.item}>
        <Text weight="semibold">{runOf(r)}</Text>
        {r.state === 'running' || r.state === 'queued'
          ? <ProgressBar value={r.progress} max={1} aria-label={t('operate.eval.progress')} style={{ maxWidth: 200 }} />
          : <Text>{t('operate.eval.passed', { passed: r.passed, total: r.total, percent: formatPercent(r.total ? r.passed / r.total : 0) })}</Text>}
      </div>
      {r.state === 'cancelled' && <Caption1>{t('operate.eval.state.cancelled')}</Caption1>}
      {canCancel && !hasEnded(r.state) && (
        <span><Button icon={<StopRegular />} onClick={() => setCancelling(true)}>{t('operate.eval.cancel')}</Button></span>
      )}
      <ConfirmDialog open={cancelling} title={t('operate.eval.cancelTitle')} confirmLabel={t('operate.eval.cancel')} danger onClose={() => setCancelling(false)}
        onConfirm={async () => {
          const cancelled = asEvaluationRun((await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs/{run}:cancel', { params: { path: { workspace: ws, set, run: r.id } } })).data!);
          client.setQueryData(key(ws, 'evaluation', set, r.id), (before: EvaluationRun | undefined) => ({ ...before, ...cancelled, cases: cancelled.cases ?? before?.cases }));
          void client.invalidateQueries({ queryKey: key(ws, 'evaluation', set, 'runs') });
        }}>
        <Text>{t('operate.eval.cancelBody')}</Text>
      </ConfirmDialog>
      {(r.cases ?? []).length > 0 && (
        <ul className={styles.list} aria-label={t('operate.eval.cases')}>
          {r.cases!.map((c) => (
            <li key={c.id} className={styles.item}>
              <span><Text>{c.input}</Text>{c.output && <Caption1 block className={styles.muted}>{c.output}</Caption1>}{c.note && <Caption1 block>{c.note}</Caption1>}</span>
              <span>{c.passed ? <Badge color="success">{t('operate.eval.pass')}</Badge> : <Badge color="danger">{t('operate.eval.fail')}</Badge>}{c.score !== undefined && <Caption1> {formatNumber(c.score, { maximumFractionDigits: 2 })}</Caption1>}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function Evaluation() {
  const { t } = useTranslation();
  const runOf = (r: EvaluationRun) => (r.version === undefined ? t('operate.eval.runOfDraft') : t('operate.eval.runOf', { version: r.version }));
  const styles = useStyles();
  const client = useQueryClient();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const sets = useQuery({
    queryKey: key(ws, 'evaluation', 'sets'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets', { signal, params: { path: { workspace: ws } } })).data!.items.map(asEvaluationSet),
  });
  const navigate = useNavigate();
  const canBuild = atLeast(workspace.role, 'builder');
  const [chosen, setChosen] = useUrlState('set');
  const [making, setMaking] = useState(false);
  const set = sets.data?.find((s) => s.slug === chosen) ?? sets.data?.[0];
  const runs = useQuery({
    queryKey: key(ws, 'evaluation', set?.slug ?? '', 'runs'),
    enabled: set !== undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs', { signal, params: { path: { workspace: ws, set: set!.slug } } })).data!.items.map(asEvaluationRun),
  });
  const [version, setVersion] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [compare, setCompare] = useState<{ from: string; to: string } | null>(null);
  const start = useMutation({
    mutationFn: async () => asEvaluationRun((await api.POST('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/runs', { params: { path: { workspace: ws, set: set!.slug } }, body: { version: Number(version) } })).data!),
    onSuccess: (run) => { setSelected(run.id); void client.invalidateQueries({ queryKey: key(ws, 'evaluation', set!.slug, 'runs') }); },
  });
  const comparison = useQuery({
    queryKey: key(ws, 'evaluation', set?.slug ?? '', 'comparison', compare?.from ?? '', compare?.to ?? ''),
    enabled: set !== undefined && compare !== null && compare.from !== compare.to,
    queryFn: async ({ signal }) => asEvaluationComparison((await api.GET('/api/v1/workspaces/{workspace}/evaluation-sets/{set}/comparison', { signal, params: { path: { workspace: ws, set: set!.slug }, query: compare! } })).data!),
  });
  const newSet = making && <SetDialog set={null} onClose={() => setMaking(false)} onSaved={(made) => void navigate(`/w/${ws}/operate/evaluation/${made.slug}`)} />;
  if (sets.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (sets.error) return <ErrorState error={sets.error} onRetry={() => void sets.refetch()} />;
  if (!set) {
    return (
      <>
        <EmptyState icon={BeakerRegular} title={t('operate.eval.none')} body={t('operate.eval.noneBody')} compact
          action={canBuild ? <Button appearance="primary" icon={<AddRegular />} onClick={() => setMaking(true)}>{t('operate.eval.new')}</Button> : undefined} />
        {newSet}
      </>
    );
  }
  const list = [...(runs.data ?? [])].sort((a, b) => b.startedAt.localeCompare(a.startedAt));
  const current = list.find((r) => r.id === selected) ?? list[0];
  return (
    <div className={styles.grid}>
      <Card className={styles.card}>
        <div className={styles.filters} style={{ marginBlockEnd: 0 }}>
          <Field label={t('operate.eval.set')}>
            <Select value={set.slug} onChange={(_, d) => { setChosen(d.value); setSelected(null); setCompare(null); }}>{sets.data!.map((s) => <option key={s.slug} value={s.slug}>{s.name}</option>)}</Select>
          </Field>
          {canBuild && <Button icon={<AddRegular />} onClick={() => setMaking(true)}>{t('operate.eval.new')}</Button>}
        </div>
        <Caption1>{t('operate.eval.setLine', { design: set.design, cases: set.cases })}</Caption1>
        <span><RouterLink to={`/w/${ws}/operate/evaluation/${set.slug}`}>{canBuild ? t('operate.eval.openSet') : t('operate.eval.viewSet')}</RouterLink></span>
        {canBuild && (
          <div className={styles.filters}>
            <Field label={t('operate.eval.version')}><Input type="number" min={1} value={version} onChange={(_, d) => setVersion(d.value)} /></Field>
            <Button icon={<PlayRegular />} disabled={!version || start.isPending} onClick={() => start.mutate()}>{t('operate.eval.run')}</Button>
          </div>
        )}
        <ul className={styles.list} aria-label={t('operate.eval.runs')}>
          {list.map((r) => (
            <li key={r.id} className={styles.item}>
              <Button appearance={r.id === current?.id ? 'secondary' : 'subtle'} onClick={() => setSelected(r.id)}>{runOf(r)}</Button>
              <Caption1>{r.state === 'passed' || r.state === 'failed' ? `${r.passed}/${r.total} · ${t(`operate.eval.state.${r.state}`)}` : t(`operate.eval.state.${r.state}`)} · {formatRelative(r.startedAt)}</Caption1>
            </li>
          ))}
        </ul>
        {list.length >= 2 && (
          <div className={styles.filters}>
            <Field label={t('operate.eval.compareFrom')}><Select value={compare?.from ?? list[1]!.id} onChange={(_, d) => setCompare({ from: d.value, to: compare?.to ?? list[0]!.id })}>{list.map((r) => <option key={r.id} value={r.id}>{runOf(r)}</option>)}</Select></Field>
            <Field label={t('operate.eval.compareTo')}><Select value={compare?.to ?? list[0]!.id} onChange={(_, d) => setCompare({ from: compare?.from ?? list[1]!.id, to: d.value })}>{list.map((r) => <option key={r.id} value={r.id}>{runOf(r)}</option>)}</Select></Field>
            <Button onClick={() => setCompare({ from: compare?.from ?? list[1]!.id, to: compare?.to ?? list[0]!.id })}>{t('operate.eval.compare')}</Button>
          </div>
        )}
        {comparison.data && (
          <ul className={styles.list} aria-label={t('operate.eval.comparison')}>
            {comparison.data.cases.map((c) => (
              <li key={c.id} className={styles.item}>
                <Text>{c.input}</Text>
                <Caption1>{c.change === 'regressed' ? t('operate.eval.nowFails') : c.change === 'fixed' ? t('operate.eval.nowPasses') : c.change === 'unchanged' ? t('operate.eval.same', { result: c.to ? t('operate.eval.pass') : t('operate.eval.fail') }) : t(`operate.eval.change.${c.change === 'added' ? 'added' : 'removed'}`)}</Caption1>
              </li>
            ))}
          </ul>
        )}
      </Card>
      {current && <RunResults key={current.id} ws={ws} set={set.slug} run={current} canCancel={canBuild} />}
      {start.error && <ErrorState error={start.error} compact />}
      {newSet}
    </div>
  );
}

const checkKeys = {
  provisioning: 'operate.health.check.provisioning',
  'audit-outbox': 'operate.health.check.auditOutbox',
  'artefact-reader': 'operate.health.check.artefactReader',
  scheduler: 'operate.health.check.scheduler',
} as const;

/** Health (design 12, section 6.11; design 09, section 2.5): each component reachable or not, at which version, whether this Studio supports it,
 *  and what a person cannot do while it is unwell; then Studio's own checks. The components' names for people come from the deployment's list. */
function Health() {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const health = useQuery({ queryKey: key(ws, 'system', 'health'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/system/health', { signal, params: { path: { workspace: ws } } })).data! });
  const listed = useQuery({
    queryKey: key(ws, 'system', 'components'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/system/components', { signal, params: { path: { workspace: ws } } })).data!.items,
  });
  if (health.isPending) return <SkeletonRows rows={4} label={t('app.loading')} />;
  if (health.error) return <ErrorState error={health.error} onRetry={() => void health.refetch()} />;
  const data = health.data;
  const nameOf = (id: string) => listed.data?.find((c) => c.id === id)?.name ?? id;
  const checks = data.checks ?? [];
  return (
    <div>
      <div className={styles.filters}>
        {asStatus(data.status) && <StatusBadge status={asStatus(data.status)!} />}
        <Text>{data.status === 'healthy' ? t('operate.health.allWell') : t('operate.health.notAllWell')}</Text>
        {data.checkedAt && <Caption1 className={styles.muted}>{t('operate.health.checkedAt', { when: formatDateTime(data.checkedAt) })}</Caption1>}
        <Button icon={<ArrowClockwiseRegular />} disabled={health.isFetching} onClick={() => { void health.refetch(); void listed.refetch(); }}>{t('operate.health.refresh')}</Button>
      </div>
      <Subtitle2 as="h2">{t('operate.health.components')}</Subtitle2>
      <ul className={styles.list} aria-label={t('operate.health.components')} style={{ marginBlockStart: tokens.spacingVerticalS, marginBlockEnd: tokens.spacingVerticalL }}>
        {data.components.map((c) => (
          <li key={c.name}>
            <Card className={styles.card} role="group" aria-label={nameOf(c.name)} style={{ marginBlockEnd: 0 }}>
              <div className={styles.item}>
                <Text weight="semibold">{nameOf(c.name)}</Text>
                {asStatus(c.status) && <StatusBadge status={asStatus(c.status)!} />}
              </div>
              <Caption1>{[c.reachable ? t('operate.health.reachable') : t('operate.health.unreachable'), c.version ? t('operate.health.version', { version: c.version }) : '', c.supported ? t('operate.health.supported') : t('operate.health.unsupported')].filter(Boolean).join(' · ')}</Caption1>
              {c.detail && <Text>{c.detail}</Text>}
              {c.required === false && <Caption1 className={styles.muted}>{t('operate.health.optional')}</Caption1>}
              {(c.affects ?? []).length > 0 && <Text>{t('operate.health.affects', { what: (c.affects ?? []).join(', ') })}</Text>}
              {c.status === 'healthy' && <Caption1 className={styles.muted}><CheckmarkCircleRegular aria-hidden /> {t('operate.health.ok')}</Caption1>}
            </Card>
          </li>
        ))}
      </ul>
      {data.components.length === 0 && <EmptyState title={t('operate.health.noComponents')} compact />}
      {checks.length > 0 && (
        <>
          <Subtitle2 as="h2">{t('operate.health.checks')}</Subtitle2>
          <ul className={styles.list} aria-label={t('operate.health.checks')} style={{ marginBlockStart: tokens.spacingVerticalS }}>
            {checks.map((c) => (
              <li key={c.name} className={styles.item}>
                <span>
                  <Text weight="semibold">{c.name in checkKeys ? t(checkKeys[c.name as keyof typeof checkKeys]) : c.name}</Text>
                  <Caption1 block>{c.summary}{c.at ? ` · ${formatRelative(c.at)}` : ''}</Caption1>
                </span>
                {asStatus(c.status) && <StatusBadge status={asStatus(c.status)!} />}
              </li>
            ))}
          </ul>
        </>
      )}
      {listed.error && <ErrorState error={listed.error} compact />}
    </div>
  );
}

const tabs = ['usage', 'audit', 'evaluation', 'health'] as const;

export default function OperateArea() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const ws = useRequiredWorkspace().slug;
  const base = `/w/${ws}/operate`;
  const current = tabs.find((tab) => location.pathname.startsWith(`${base}/${tab}`)) ?? 'usage';
  return (
    <Page title={t('area.operate.title')}>
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`${base}/${String(d.value)}`)}>
        {tabs.map((tab) => <Tab key={tab} value={tab}>{t(`operate.tab.${tab}`)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Navigate to="usage" replace />} />
        <Route path="usage" element={<Usage />} />
        <Route path="audit" element={<Audit />} />
        <Route path="evaluation" element={<Evaluation />} />
        <Route path="evaluation/:set" element={<EvaluationSetPage />} />
        <Route path="health" element={<Health />} />
      </Routes>
    </Page>
  );
}
