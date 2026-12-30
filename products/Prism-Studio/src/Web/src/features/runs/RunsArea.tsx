// Runs (design 12, section 6.8): a grid with its filters in the address (app, status, mode, time) and an unknown cost shown as "—", never
// as zero; a run with its header and controls (Cancel, Suspend, Resume, Rerun), its timeline replayed from its events, its trace as a tree
// with each step's cost, its conversation for a chat run, and for a flow the canvas of the version it ran with the overlay, read-only.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowClockwiseRegular, BeakerRegular, ChevronDownRegular, ChevronRightRegular, HistoryRegular, PauseRegular, PlayRegular, StopRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, Route, Routes, useLocation, useNavigate, useParams } from 'react-router';
import { api, buildRequest } from '@/api/client';
import { key } from '@/api/keys';
import type { DesignKind, Page as Paged, RunSummary, Trace, TraceStep } from '@/api/pending';
import type { CanvasDocument } from '@/canvas/document';
import { fromServer } from '@/canvas/catalogue';
import { SaveAsCaseDialog } from './SaveAsCaseDialog';
import { RunCanvas } from '@/canvas/RunCanvas';
import { formatCurrency, formatDateTime, formatDuration, formatNumber, formatRelative } from '@/lib/format';
import { applyRunEvent, idleRun, type RunState } from '@/lib/runState';
import { openStream } from '@/api/sse';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { useUrlState } from '@/lib/urlState';
import { DataTable, type DataColumn } from '@/ui/DataTable';
import { DesignKindLabel } from '@/ui/DesignKind';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Page } from '@/ui/Page';
import { Button, Caption1, makeStyles, Select, Tab, TabList, Text, tokens } from '@/ui/primitives';
import { asStatus, StatusBadge } from '@/ui/StatusBadge';
import { EmptyState, ErrorState, SkeletonBlock } from '@/ui/States';

const useStyles = makeStyles({
  filters: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  facts: { display: 'flex', gap: tokens.spacingHorizontalL, flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  tabs: { marginBlockEnd: tokens.spacingVerticalM },
  timeline: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: '2px' },
  event: { display: 'flex', justifyContent: 'space-between', gap: tokens.spacingHorizontalM, padding: `${tokens.spacingVerticalXXS} 0`, borderBottom: `1px solid ${tokens.colorNeutralStroke2}` },
  tree: { listStyleType: 'none', margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: '2px' },
  step: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  pre: { margin: 0, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, whiteSpace: 'pre-wrap', backgroundColor: tokens.colorNeutralBackground3, padding: tokens.spacingHorizontalS, borderRadius: tokens.borderRadiusMedium },
  canvas: { height: '60vh', border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium },
});

/** A reported cost in words; an unreported one is "—", never zero (STU-RUN-6). */
export function costText(usage: { cost?: string | number | null; currency?: string | null } | null | undefined): string {
  if (usage?.cost === undefined || usage.cost === null || usage.cost === '') return '—';
  const n = Number(usage.cost);
  if (!Number.isFinite(n)) return '—';
  // A run's cost is often a fraction of a penny: below one unit it keeps four places, so that members' costs stay apart.
  return n !== 0 && Math.abs(n) < 1 ? formatNumber(n, { style: 'currency', currency: usage.currency ?? 'GBP', minimumFractionDigits: 2, maximumFractionDigits: 4 }) : formatCurrency(n, usage.currency ?? 'GBP');
}

const durationOf = (r: { startedAt?: string; finishedAt?: string | null }) =>
  (r.startedAt && r.finishedAt ? formatDuration(new Date(r.finishedAt).getTime() - new Date(r.startedAt).getTime()) : '—');

const stepKinds = ['node', 'model', 'tool', 'run', 'retrieval'] as const;
const kindKey = (k: string): (typeof stepKinds)[number] | 'other' => ((stepKinds as readonly string[]).includes(k) ? (k as (typeof stepKinds)[number]) : 'other');

const statuses = ['queued', 'running', 'waiting', 'suspended', 'completed', 'failed', 'cancelled', 'expired'] as const;
const periods: Record<string, number> = { day: 86_400_000, week: 7 * 86_400_000, month: 30 * 86_400_000 };

function RunList() {
  const { t } = useTranslation();
  const styles = useStyles();
  const ws = useRequiredWorkspace().slug;
  const [app, setApp] = useUrlState('app');
  const [status, setStatus] = useUrlState('status');
  const [mode, setMode] = useUrlState('mode');
  const [period, setPeriod] = useUrlState('time');
  const runs = useQuery({
    queryKey: key(ws, 'runs', 'list', { app, status }),
    // The served shapes are read as the refined ones the screens are written against (T11.1), as the run itself is below.
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/runs', { signal, params: { path: { workspace: ws }, query: { limit: 200, ...(app ? { app } : {}), ...(status ? { status } : {}) } } })).data! as unknown as Paged<RunSummary>,
  });
  const apps = useQuery({
    queryKey: key(ws, 'apps', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps', { signal, params: { path: { workspace: ws } } })).data!,
  });
  // The time filters count back from when the list was opened.
  const [now] = useState(() => Date.now());
  const rows = useMemo(() => (runs.data?.items ?? []).filter((r) => (!status || r.status === status) && (!mode || r.mode === mode)
    && (!period || now - new Date(r.startedAt).getTime() <= (periods[period] ?? Infinity))), [runs.data, status, mode, period, now]);
  const columns: DataColumn<RunSummary>[] = [
    { id: 'run', header: t('runs.column.run'), cell: (r) => <RouterLink to={`/w/${ws}/runs/${r.id}`}>{r.id}</RouterLink> },
    { id: 'app', header: t('runs.column.app'), cell: (r) => r.app?.slug ?? '—', sortValue: (r) => r.app?.slug ?? '' },
    { id: 'design', header: t('runs.column.design'), cell: (r) => (r.design ? `${r.design.slug} · ${t('runs.version', { version: r.version ?? '—' })}` : '—') },
    { id: 'by', header: t('runs.column.by'), cell: (r) => r.startedBy?.name ?? r.trigger },
    { id: 'status', header: t('runs.column.status'), cell: (r) => (asStatus(r.status) ? <StatusBadge status={asStatus(r.status)!} /> : r.status), sortValue: (r) => r.status },
    { id: 'duration', header: t('runs.column.duration'), cell: durationOf, align: 'end' },
    { id: 'cost', header: t('runs.column.cost'), cell: (r) => costText(r.usage), align: 'end', sortValue: (r) => Number(r.usage?.cost ?? -1) },
    { id: 'started', header: t('runs.column.started'), cell: (r) => formatRelative(r.startedAt), sortValue: (r) => r.startedAt },
  ];
  const filtered = Boolean(app || status || mode || period);
  return (
    <Page title={t('area.runs.title')}>
      <div className={styles.filters} role="group" aria-label={t('runs.filters')}>
        <Select aria-label={t('runs.filter.app')} value={app} onChange={(_, d) => setApp(d.value)}>
          <option value="">{t('runs.filter.anyApp')}</option>
          {(apps.data?.items ?? []).map((a) => <option key={a.slug} value={a.slug}>{a.name}</option>)}
        </Select>
        <Select aria-label={t('runs.filter.status')} value={status} onChange={(_, d) => setStatus(d.value)}>
          <option value="">{t('runs.filter.anyStatus')}</option>
          {statuses.map((s) => <option key={s} value={s}>{t(`runs.status.${s}`)}</option>)}
        </Select>
        <Select aria-label={t('runs.filter.mode')} value={mode} onChange={(_, d) => setMode(d.value)}>
          <option value="">{t('runs.filter.anyMode')}</option>
          <option value="live">{t('runs.mode.live')}</option>
          <option value="test">{t('runs.mode.test')}</option>
        </Select>
        <Select aria-label={t('runs.filter.time')} value={period} onChange={(_, d) => setPeriod(d.value)}>
          <option value="">{t('runs.filter.anyTime')}</option>
          <option value="day">{t('runs.time.day')}</option>
          <option value="week">{t('runs.time.week')}</option>
          <option value="month">{t('runs.time.month')}</option>
        </Select>
      </div>
      <DataTable label={t('area.runs.title')} columns={columns} rows={runs.data ? rows : undefined} getRowId={(r) => r.id} persistKey="runs"
        isLoading={runs.isPending} error={runs.error} onRetry={() => void runs.refetch()} filtered={filtered}
        onClearFilters={() => { setApp(''); setStatus(''); setMode(''); setPeriod(''); }}
        defaultSort={{ column: 'started', direction: 'descending' }}
        empty={<EmptyState icon={HistoryRegular} title={t('area.runs.firstUse')} body={t('area.runs.intro')} compact />} />
    </Page>
  );
}

/** The run's events replayed into its state, for the timeline: the stream of a run that still goes stays open. */
function useRunEvents(ws: string, run: string): RunState {
  const [state, setState] = useState<RunState>(idleRun);
  useEffect(() => {
    const stream = openStream<Record<string, unknown>>(() => buildRequest(`/api/v1/workspaces/${encodeURIComponent(ws)}/runs/${encodeURIComponent(run)}/events`, { headers: { Accept: 'text/event-stream' } }),
      { onEvent: (e) => setState((s) => applyRunEvent(s, e)) }, { maxRetries: 3 });
    return () => stream.close();
  }, [ws, run]);
  return state;
}

function Timeline({ state }: { state: RunState }) {
  const { t } = useTranslation();
  const styles = useStyles();
  if (state.events.length === 0) return <Text className={styles.muted}>{t('runs.timeline.empty')}</Text>;
  return (
    <ol className={styles.timeline} aria-label={t('runs.tab.timeline')}>
      {state.events.map((e, i) => {
        const d = e.data;
        const what = typeof d.nodeId === 'string' ? `${e.event} · ${d.nodeId}` : e.event;
        return (
          <li key={`${e.id ?? i}`} className={styles.event}>
            <span>{what}{typeof d.message === 'string' && d.message ? ` — ${d.message}` : ''}</span>
            <Caption1 className={styles.muted}>{typeof d.durationMs === 'number' ? formatDuration(d.durationMs) : ''}</Caption1>
          </li>
        );
      })}
    </ol>
  );
}

function Step({ step }: { step: TraceStep }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [open, setOpen] = useState(true);
  const [detail, setDetail] = useState(false);
  const has = (step.steps?.length ?? 0) > 0;
  return (
    <li>
      <div className={styles.step} role="group" aria-label={step.name}>
        {has ? <Button size="small" appearance="transparent" icon={open ? <ChevronDownRegular /> : <ChevronRightRegular />} aria-expanded={open} aria-label={open ? t('runs.trace.collapse', { name: step.name }) : t('runs.trace.expand', { name: step.name })} onClick={() => setOpen((o) => !o)} /> : <span style={{ width: 24 }} />}
        <Text weight="semibold">{step.name}</Text>
        <Caption1 className={styles.muted}>{t(`runs.trace.kind.${kindKey(step.kind)}`)}</Caption1>
        {asStatus(step.status) && <StatusBadge status={asStatus(step.status)!} />}
        {step.durationMs !== undefined && <Caption1>{formatDuration(step.durationMs)}</Caption1>}
        <Caption1 aria-label={t('runs.trace.cost')}>{costText(step.usage)}</Caption1>
        {step.usage?.inputTokens !== undefined && <Caption1 className={styles.muted}>{t('runs.trace.tokens', { input: formatNumber(step.usage.inputTokens), output: formatNumber(step.usage.outputTokens ?? 0) })}</Caption1>}
        {(step.input !== undefined || step.output !== undefined) && <Button size="small" appearance="subtle" aria-expanded={detail} onClick={() => setDetail((x) => !x)}>{detail ? t('runs.trace.hide') : t('runs.trace.show')}</Button>}
      </div>
      {detail && (
        <div style={{ paddingInlineStart: 32 }}>
          {step.input !== undefined && <><Caption1>{t('nodeRun.input')}</Caption1><pre className={styles.pre}>{typeof step.input === 'string' ? step.input : JSON.stringify(step.input, null, 2)}</pre></>}
          {step.output !== undefined && <><Caption1>{t('nodeRun.output')}</Caption1><pre className={styles.pre}>{typeof step.output === 'string' ? step.output : JSON.stringify(step.output, null, 2)}</pre></>}
        </div>
      )}
      {has && open && <ul className={styles.tree}>{step.steps!.map((s) => <Step key={s.id} step={s} />)}</ul>}
    </li>
  );
}

function RunCanvasTab({ ws, design, version, trace }: { ws: string; design: { slug: string; kind: DesignKind; solution?: string }; version: number; trace: Parameters<typeof RunCanvas>[0]['trace'] }) {
  const { t } = useTranslation();
  const solutions = useQuery({
    queryKey: key(ws, 'solutions', 'list'),
    enabled: design.solution === undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions', { signal, params: { path: { workspace: ws }, query: { limit: 200 } } })).data!,
  });
  // A run names its design; its solution is found among the workspace's designs when the run does not say.
  const designs = useQuery({
    queryKey: key(ws, 'designs', 'owner', design.slug),
    enabled: design.solution === undefined && solutions.data !== undefined,
    queryFn: async () => {
      for (const s of solutions.data!.items) {
        const list = (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs', { params: { path: { workspace: ws, solution: s.slug }, query: { limit: 200 } } })).data!;
        if (list.items.some((d) => d.slug === design.slug)) return s.slug;
      }
      return null;
    },
  });
  const solution = design.solution ?? designs.data ?? undefined;
  const doc = useQuery({
    queryKey: key(ws, 'versions', solution ?? '', design.slug, version),
    enabled: solution !== undefined,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number}', { signal, params: { path: { workspace: ws, solution: solution!, design: design.slug, number: version } } })).data! as unknown as { document: CanvasDocument },
    staleTime: Infinity,
  });
  const catalogue = useQuery({
    queryKey: key(ws, 'catalog', 'nodes', design.kind),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/nodes', { signal, params: { path: { workspace: ws }, query: { kind: design.kind } } })).data!,
  });
  const failed = doc.error ?? catalogue.error;
  if (failed) return <ErrorState error={failed} />;
  if (!doc.data || !catalogue.data) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  const styles = { height: '60vh' };
  return <div style={styles} aria-label={t('runs.canvasOf', { version })} role="region"><RunCanvas document={doc.data.document} descriptors={fromServer(catalogue.data.nodes)} trace={trace} /></div>;
}

type RunDetail = RunSummary & { sessionId?: string | null; component?: string; waitingFor?: { id: string; kind: string }[] | null };

function RunPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const client = useQueryClient();
  const { run: id = '' } = useParams();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canOperate = atLeast(workspace.role, 'builder');
  const run = useQuery({
    queryKey: key(ws, 'runs', 'item', id),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/runs/{run}', { signal, params: { path: { workspace: ws, run: id } } })).data! as unknown as RunDetail,
  });
  const trace = useQuery({
    queryKey: key(ws, 'runs', 'trace', id),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/runs/{run}/trace', { signal, params: { path: { workspace: ws, run: id } } })).data! as unknown as Trace,
  });
  const events = useRunEvents(ws, id);
  const [cancelling, setCancelling] = useState(false);
  const [saving, setSaving] = useState(false);
  const act = useMutation({
    mutationFn: async (action: 'suspend' | 'resume' | 'cancel') => {
      const path = { params: { path: { workspace: ws, run: id } } };
      if (action === 'cancel') await api.POST('/api/v1/workspaces/{workspace}/runs/{run}/cancel', path);
      else if (action === 'suspend') await api.POST('/api/v1/workspaces/{workspace}/runs/{run}/suspend', path);
      else await api.POST('/api/v1/workspaces/{workspace}/runs/{run}/resume', path);
    },
    onSuccess: () => { void client.invalidateQueries({ queryKey: key(ws, 'runs') }); },
  });
  const rerun = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/runs/{run}/rerun', { params: { path: { workspace: ws, run: id } }, body: {} })).data! as unknown as RunSummary,
    onSuccess: (fresh) => { void client.invalidateQueries({ queryKey: key(ws, 'runs', 'list') }); navigate(`/w/${ws}/runs/${fresh.id}`); },
  });
  const tabs = useMemo(() => {
    const list: ('timeline' | 'trace' | 'conversation' | 'canvas')[] = ['timeline', 'trace'];
    if (run.data?.sessionId) list.push('conversation');
    if (run.data?.design?.kind === 'flow' && run.data.version !== undefined) list.push('canvas');
    return list;
  }, [run.data]);
  const current = tabs.find((tab) => location.pathname.endsWith(`/${tab}`)) ?? 'timeline';

  if (run.error) return <Page title={t('area.runs.title')}><ErrorState error={run.error} onRetry={() => void run.refetch()} /></Page>;
  if (!run.data) return <SkeletonBlock lines={6} label={t('app.loading')} />;
  const r = run.data;
  const live = ['queued', 'running', 'waiting'].includes(r.status);
  return (
    <Page title={t('runs.title', { id: r.id })} breadcrumbs={[{ label: t('area.runs.title'), to: `/w/${ws}/runs` }]}
      state={asStatus(r.status) ? <StatusBadge status={asStatus(r.status)!} /> : undefined}
      secondary={canOperate ? (
        <>
          {live && r.status !== 'waiting' && <Button icon={<PauseRegular />} disabled={act.isPending} onClick={() => act.mutate('suspend')}>{t('runs.suspend')}</Button>}
          {r.status === 'suspended' && <Button icon={<PlayRegular />} disabled={act.isPending} onClick={() => act.mutate('resume')}>{t('runs.resume')}</Button>}
          {(live || r.status === 'suspended') && <Button icon={<StopRegular />} onClick={() => setCancelling(true)}>{t('runs.cancel')}</Button>}
          {r.design && r.design.kind !== 'context' && <Button icon={<BeakerRegular />} onClick={() => setSaving(true)}>{t('operate.eval.saveAsCase')}</Button>}
        </>
      ) : undefined}
      primary={canOperate && !live ? <Button icon={<ArrowClockwiseRegular />} disabled={rerun.isPending} onClick={() => rerun.mutate()}>{t('runs.rerun')}</Button> : undefined}>
      <div className={styles.facts}>
        {r.app && <Text>{t('runs.app')}: <RouterLink to={`/w/${ws}/apps/${r.app.slug}`}>{r.app.slug}</RouterLink></Text>}
        {r.design && <Text>{t('runs.design')}: <DesignKindLabel kind={r.design.kind} /> {r.design.slug} · {t('runs.version', { version: r.version ?? '—' })}</Text>}
        <Text>{t('runs.startedBy', { name: r.startedBy?.name ?? r.trigger, when: formatDateTime(r.startedAt) })}</Text>
        <Text>{t('runs.cost')}: <span data-testid="run-cost">{costText(r.usage)}</span></Text>
        {r.usage?.inputTokens !== undefined && <Text>{t('runs.trace.tokens', { input: formatNumber(r.usage.inputTokens), output: formatNumber(r.usage.outputTokens ?? 0) })}</Text>}
        <Text>{t('runs.duration')}: {durationOf(r)}</Text>
      </div>
      {act.error && <ErrorState error={act.error} compact />}
      {rerun.error && <ErrorState error={rerun.error} compact />}
      <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`/w/${ws}/runs/${r.id}${d.value === 'timeline' ? '' : `/${String(d.value)}`}`)}>
        {tabs.map((tab) => <Tab key={tab} value={tab}>{t(`runs.tab.${tab}`)}</Tab>)}
      </TabList>
      <Routes>
        <Route index element={<Timeline state={events} />} />
        <Route path="trace" element={trace.isPending ? <SkeletonBlock lines={4} label={t('app.loading')} /> : trace.error ? <ErrorState error={trace.error} /> : (
          (trace.data?.steps?.length ?? 0) > 0 ? <ul className={styles.tree} aria-label={t('runs.tab.trace')} style={{ paddingInlineStart: 0 }}>{trace.data!.steps!.map((s) => <Step key={s.id} step={s} />)}</ul>
            : (trace.data?.nodes.length ?? 0) > 0 ? (
              <ul className={styles.tree} aria-label={t('runs.tab.trace')} style={{ paddingInlineStart: 0 }}>
                {trace.data!.nodes.map((n) => <Step key={n.nodeId} step={{ id: n.nodeId, kind: 'node', name: n.nodeId, status: n.activations.at(-1)?.status ?? '', durationMs: n.activations.reduce((s, a) => s + (a.durationMs ?? 0), 0) }} />)}
              </ul>
            ) : <Text className={styles.muted}>{t('runs.trace.empty')}</Text>
        )} />
        <Route path="conversation" element={r.sessionId && r.app ? <RouterLink to={`/w/${ws}/apps/${r.app.slug}/chat/${r.sessionId}`}>{t('runs.openConversation')}</RouterLink> : null} />
        <Route path="canvas" element={r.design && r.version !== undefined ? <RunCanvasTab ws={ws} design={r.design} version={r.version} trace={trace.data} /> : null} />
      </Routes>
      {saving && <SaveAsCaseDialog run={{ id: r.id, design: r.design }} onClose={() => setSaving(false)} />}
      <ConfirmDialog open={cancelling} title={t('runs.cancelTitle', { id: r.id })} confirmLabel={t('runs.cancel')} danger onClose={() => setCancelling(false)} onConfirm={() => act.mutateAsync('cancel')}>
        <Text>{t('runs.cancelBody')}</Text>
      </ConfirmDialog>
    </Page>
  );
}

export default function RunsArea() {
  return (
    <Routes>
      <Route index element={<RunList />} />
      <Route path=":run/*" element={<RunPage />} />
    </Routes>
  );
}
