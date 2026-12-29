// The Context area (design 12, section 6.10; design 05, section 3.4), present only with the capability and loaded as its own chunk: the
// context component's own API through Studio's forwarding, for a binding of the workspace. Datasets and their documents with ingestion
// progress from the dataset's stream, files dropped to upload, compiled artifacts and the graph; sources and their synchronisation;
// memories; a retrieval test with the strategy's trace and the comparison of two settings; and a document opened at a cited passage. A
// binding that cannot be reached says so in a banner. A search app's page (T10.6) opens here too, at `search/{app}`, for a member.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRegular, DatabaseMultipleRegular } from '@fluentui/react-icons';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, Navigate, Route, Routes, useLocation, useNavigate, useParams, useSearchParams } from 'react-router';
import { api, buildRequest, contextClient, contextPath, upload } from '@/api/client';
import type { components } from '@/api/context.gen';
import { key } from '@/api/keys';
import { openStream } from '@/api/sse';
import { formatBytes, formatNumber, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { useUrlState } from '@/lib/urlState';
import { DropZone } from '@/ui/DropZone';
import { SearchPage, searchAddress, type SearchTransport } from './SearchPage';
import { Page } from '@/ui/Page';
import { Badge, Button, Caption1, Card, Field, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, ProgressBar, Select, Subtitle2, Tab, TabList, Text, tokens } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';
import { RetrievalTry } from '@/canvas/RetrievalTry';

type DocumentDto = components['schemas']['DocumentDto'];

const useStyles = makeStyles({
  tabs: { marginBlockEnd: tokens.spacingVerticalL },
  bar: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap', marginBlockEnd: tokens.spacingVerticalM },
  grid: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', alignItems: 'start' },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  passage: { backgroundColor: tokens.colorPaletteYellowBackground2, outline: `2px solid ${tokens.colorPaletteYellowBorder2}`, borderRadius: tokens.borderRadiusMedium, padding: tokens.spacingHorizontalXS },
});

/** The workspace's bindings and the one in use (the first, or the one in the address). */
function useBinding() {
  const ws = useRequiredWorkspace().slug;
  const [chosen, setChosen] = useUrlState('binding');
  const bindings = useQuery({
    queryKey: key(ws, 'context', 'bindings'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/context-bindings', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const list = bindings.data?.items ?? [];
  const binding = list.find((b) => b.id === chosen) ?? list[0];
  return { ws, bindings, list, binding, setChosen };
}

/** Where a document's state stands, in words and as a fraction for its bar. */
const progressOf = (status: string): number | undefined => ({ queued: 0.05, parsing: 0.3, chunking: 0.5, embedding: 0.75, indexing: 0.9 } as Record<string, number>)[status];

function Documents({ ws, binding, datasetId }: { ws: string; binding: string; datasetId: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const canEdit = atLeast(useRequiredWorkspace().role, 'builder');
  const rag = useMemo(() => contextClient(ws, binding), [ws, binding]);
  const listKey = key(ws, 'context', binding, datasetId, 'documents');
  const documents = useQuery({
    queryKey: listKey,
    queryFn: async ({ signal }) => (await rag.GET('/rag/v1/datasets/{datasetId}/documents', { signal, params: { path: { datasetId } } })).data!,
  });
  // Ingestion progress from the dataset's own stream, forwarded: an event names a document and its state.
  const [live, setLive] = useState<Record<string, { status: string; progress?: number }>>({});
  useEffect(() => {
    const stream = openStream<{ documentId?: string; status?: string; progress?: number }>(
      () => buildRequest(contextPath(ws, binding, `/rag/v1/datasets/${encodeURIComponent(datasetId)}/events`), { headers: { Accept: 'text/event-stream' } }),
      {
        onEvent: (e) => {
          const id = e.data.documentId;
          if (!id) return;
          setLive((l) => ({ ...l, [id]: { status: e.data.status ?? l[id]?.status ?? 'parsing', ...(e.data.progress !== undefined ? { progress: e.data.progress } : {}) } }));
          if (e.data.status === 'indexed' || e.data.status === 'failed') void client.invalidateQueries({ queryKey: listKey });
        },
      }, { endsOn: () => false, maxRetries: 3 });
    return () => stream.close();
  // listKey is derived from the others.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ws, binding, datasetId, client]);
  const [uploads, setUploads] = useState<Record<string, number>>({});
  const send = async (files: File[]) => {
    for (const file of files) {
      setUploads((u) => ({ ...u, [file.name]: 0 }));
      try {
        await upload<DocumentDto[]>(`${contextPath(ws, binding, `/rag/v1/datasets/${encodeURIComponent(datasetId)}/documents`)}?autoParse=true`, file, (f) => setUploads((u) => ({ ...u, [file.name]: f })));
        notify.success(t('context.documents.uploaded', { name: file.name }));
      } catch (error) {
        notify.error(error);
      } finally {
        setUploads((u) => { const { [file.name]: _gone, ...rest } = u; return rest; });
      }
    }
    void client.invalidateQueries({ queryKey: listKey });
  };
  return (
    <div className={styles.card}>
      {canEdit && <DropZone accept={['.pdf', '.docx', '.txt', '.md', '.html', '.csv', '.xlsx', '.pptx']} multiple maxBytes={200 * 1024 * 1024} describe={(n) => t('context.documents.drop', { count: n })} browseLabel={t('context.documents.choose')} onFiles={(f) => void send(f)} />}
      {Object.entries(uploads).map(([name, f]) => <div key={name}><Caption1>{t('context.documents.uploading', { name })}</Caption1><ProgressBar value={f} max={1} aria-label={t('context.documents.uploading', { name })} /></div>)}
      {documents.isPending ? <SkeletonRows rows={3} label={t('app.loading')} /> : documents.error ? <ErrorState error={documents.error} onRetry={() => void documents.refetch()} /> : (documents.data?.items ?? []).length === 0 ? (
        <EmptyState title={t('context.documents.none')} compact />
      ) : (
        <ul className={styles.list} aria-label={t('context.documents.title')}>
          {documents.data!.items.map((d) => {
            const state = live[d.id]?.status ?? d.status;
            const fraction = live[d.id]?.progress ?? progressOf(state);
            return (
              <li key={d.id}>
                <div className={styles.card} role="group" aria-label={d.name}>
                <div className={styles.item}>
                  <RouterLink to={`/w/${ws}/context/datasets/${datasetId}/documents/${d.id}?binding=${encodeURIComponent(binding)}`}><Text weight="semibold">{d.name}</Text></RouterLink>
                  <Badge appearance="tint" color={state === 'indexed' ? 'success' : state === 'failed' ? 'danger' : 'informative'}>{t(`context.documents.state.${['queued', 'parsing', 'chunking', 'embedding', 'indexing', 'indexed', 'failed'].includes(state) ? (state as 'queued') : 'other'}`)}</Badge>
                </div>
                <Caption1 className={styles.muted}>{formatBytes(Number(d.sizeBytes))} · {t('context.documents.chunks', { count: Number(d.stats.chunks) })} · {formatRelative(d.updatedAt)}</Caption1>
                {fraction !== undefined && state !== 'indexed' && state !== 'failed' && <ProgressBar value={fraction} max={1} aria-label={t('context.documents.progressOf', { name: d.name })} />}
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

function Artifacts({ ws, binding, datasetId }: { ws: string; binding: string; datasetId: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const rag = useMemo(() => contextClient(ws, binding), [ws, binding]);
  const artifacts = useQuery({ queryKey: key(ws, 'context', binding, datasetId, 'artifacts'), queryFn: async ({ signal }) => (await rag.GET('/rag/v1/datasets/{datasetId}/artifacts', { signal, params: { path: { datasetId } } })).data! });
  const graph = useQuery({ queryKey: key(ws, 'context', binding, datasetId, 'graph'), queryFn: async ({ signal }) => (await rag.GET('/rag/v1/datasets/{datasetId}/artifacts/graph', { signal, params: { path: { datasetId } } })).data! });
  const labelOf = (id: string) => graph.data?.nodes.find((n) => n.id === id)?.name ?? id;
  return (
    <div className={styles.grid}>
      <Card className={styles.card} role="region" aria-label={t('context.artifacts.title')}>
        <Subtitle2 as="h2">{t('context.artifacts.title')}</Subtitle2>
        {artifacts.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : (
          <ul className={styles.list}>{(artifacts.data?.items ?? []).map((a) => <li key={a.id}><Text weight="semibold">{a.title}</Text> <Caption1 className={styles.muted}>{a.kind}</Caption1>{a.summary && <Caption1 block>{a.summary}</Caption1>}</li>)}</ul>
        )}
      </Card>
      <Card className={styles.card} role="region" aria-label={t('context.artifacts.graph')}>
        <Subtitle2 as="h2">{t('context.artifacts.graph')}</Subtitle2>
        {graph.data && (
          <>
            <Caption1>{t('context.artifacts.graphSize', { nodes: graph.data.nodes.length, edges: graph.data.edges.length })}</Caption1>
            <ul className={styles.list}>
              {graph.data.edges.map((e, i) => <li key={i}><Text>{t('context.artifacts.edge', { from: labelOf(e.from), relation: e.relation, to: labelOf(e.to) })}</Text></li>)}
            </ul>
          </>
        )}
      </Card>
    </div>
  );
}

function DatasetPage() {
  const { t } = useTranslation();
  const { datasetId = '' } = useParams();
  const { ws, binding } = useBinding();
  const navigate = useNavigate();
  const [tab, setTab] = useState<'documents' | 'artifacts'>('documents');
  if (!binding) return null;
  return (
    <div>
      <Button appearance="subtle" icon={<ArrowLeftRegular />} onClick={() => navigate(`/w/${ws}/context/datasets?binding=${encodeURIComponent(binding.id)}`)}>{t('context.datasets.back')}</Button>
      <TabList selectedValue={tab} onTabSelect={(_, d) => setTab(d.value as 'documents' | 'artifacts')}>
        <Tab value="documents">{t('context.documents.title')}</Tab>
        <Tab value="artifacts">{t('context.artifacts.title')}</Tab>
      </TabList>
      <div style={{ marginBlockStart: tokens.spacingVerticalM }}>
        {tab === 'documents' ? <Documents ws={ws} binding={binding.id} datasetId={datasetId} /> : <Artifacts ws={ws} binding={binding.id} datasetId={datasetId} />}
      </div>
    </div>
  );
}

function Datasets() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { ws, binding } = useBinding();
  const rag = useMemo(() => (binding ? contextClient(ws, binding.id) : null), [ws, binding]);
  const datasets = useQuery({
    queryKey: key(ws, 'context', binding?.id ?? '', 'datasets'),
    enabled: rag !== null,
    queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/datasets', { signal })).data!,
  });
  if (!binding) return null;
  if (datasets.isPending) return <SkeletonRows rows={3} label={t('app.loading')} />;
  if (datasets.error) return <ErrorState error={datasets.error} onRetry={() => void datasets.refetch()} />;
  if ((datasets.data?.items ?? []).length === 0) return <EmptyState icon={DatabaseMultipleRegular} title={t('context.datasets.none')} compact />;
  return (
    <ul className={styles.grid} style={{ listStyleType: 'none', margin: 0, padding: 0 }} aria-label={t('context.datasets.title')}>
      {datasets.data!.items.map((d) => (
        <li key={d.id}>
          <Card className={styles.card}>
            <RouterLink to={`/w/${ws}/context/datasets/${d.id}?binding=${encodeURIComponent(binding.id)}`}><Subtitle2 as="h2">{d.name}</Subtitle2></RouterLink>
            {d.description && <Text>{d.description}</Text>}
            <Caption1 className={styles.muted}>{t('context.datasets.stats', { documents: formatNumber(Number((d.stats as { documents?: number }).documents ?? 0)), chunks: formatNumber(Number((d.stats as { chunks?: number }).chunks ?? 0)) })}</Caption1>
          </Card>
        </li>
      ))}
    </ul>
  );
}

function Sources() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { ws, binding } = useBinding();
  const rag = useMemo(() => (binding ? contextClient(ws, binding.id) : null), [ws, binding]);
  const sources = useQuery({ queryKey: key(ws, 'context', binding?.id ?? '', 'sources'), enabled: rag !== null, queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/data-sources', { signal })).data! });
  if (sources.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (sources.error) return <ErrorState error={sources.error} />;
  if ((sources.data ?? []).length === 0) return <EmptyState title={t('context.sources.none')} compact />;
  return (
    <ul className={styles.list} aria-label={t('context.tab.sources')}>
      {sources.data!.map((s) => (
        <li key={s.id} className={styles.item}>
          <span><Text weight="semibold">{s.name}</Text> <Caption1 className={styles.muted}>{s.connectorId}</Caption1></span>
          <Caption1>{t('context.sources.line', { status: s.status, when: formatRelative(s.updatedAt) })}</Caption1>
        </li>
      ))}
    </ul>
  );
}

function Memories() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { ws, binding } = useBinding();
  const rag = useMemo(() => (binding ? contextClient(ws, binding.id) : null), [ws, binding]);
  const memories = useQuery({ queryKey: key(ws, 'context', binding?.id ?? '', 'memories'), enabled: rag !== null, queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/memories', { signal })).data! });
  const [open, setOpen] = useState<string | null>(null);
  const items = useQuery({
    queryKey: key(ws, 'context', binding?.id ?? '', 'memories', open ?? ''),
    enabled: rag !== null && open !== null,
    queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/memories/{memoryId}/items', { signal, params: { path: { memoryId: open! } } })).data!,
  });
  if (memories.isPending) return <SkeletonRows rows={2} label={t('app.loading')} />;
  if (memories.error) return <ErrorState error={memories.error} />;
  if ((memories.data ?? []).length === 0) return <EmptyState title={t('context.memories.none')} compact />;
  return (
    <ul className={styles.list} aria-label={t('context.tab.memories')}>
      {memories.data!.map((m) => (
        <li key={m.id} className={styles.card}>
          <div className={styles.item}>
            <span><Text weight="semibold">{m.name}</Text> <Caption1 className={styles.muted}>{t('context.memories.line', { items: Number(m.items), messages: Number(m.messages) })}</Caption1></span>
            <Button size="small" aria-expanded={open === m.id} onClick={() => setOpen(open === m.id ? null : m.id)}>{open === m.id ? t('context.memories.hide') : t('context.memories.show')}</Button>
          </div>
          {open === m.id && <ul className={styles.list} aria-label={t('context.memories.itemsOf', { name: m.name })}>{(items.data?.items ?? []).map((i) => <li key={i.id}><Text>{i.content}</Text> <Caption1 className={styles.muted}>{i.type}</Caption1></li>)}</ul>}
        </li>
      ))}
    </ul>
  );
}

function Retrieval() {
  const { ws, binding } = useBinding();
  const rag = useMemo(() => (binding ? contextClient(ws, binding.id) : null), [ws, binding]);
  const datasets = useQuery({ queryKey: key(ws, 'context', binding?.id ?? '', 'datasets'), enabled: rag !== null, queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/datasets', { signal })).data! });
  if (!binding) return null;
  return <RetrievalTry ws={ws} binding={binding.id} datasets={(datasets.data?.items ?? []).map((d) => d.id)} />;
}

/** A document opened at a cited passage: `?passage=` names the chunk, which is highlighted and scrolled to. */
function DocumentPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const { datasetId = '', documentId = '' } = useParams();
  const [params] = useSearchParams();
  const passage = params.get('passage');
  // A citation opens the document at its passage, and at its page where the passage is not among the chunks read (T10.5).
  const page = Number(params.get('page')) || undefined;
  const { ws, binding } = useBinding();
  const rag = useMemo(() => (binding ? contextClient(ws, binding.id) : null), [ws, binding]);
  const doc = useQuery({ queryKey: key(ws, 'context', binding?.id ?? '', documentId), enabled: rag !== null, queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/datasets/{datasetId}/documents/{documentId}', { signal, params: { path: { datasetId, documentId } } })).data! });
  const chunks = useQuery({ queryKey: key(ws, 'context', binding?.id ?? '', documentId, 'chunks'), enabled: rag !== null, queryFn: async ({ signal }) => (await rag!.GET('/rag/v1/datasets/{datasetId}/documents/{documentId}/chunks', { signal, params: { path: { datasetId, documentId } } })).data! });
  const items = chunks.data?.items ?? [];
  const cited = passage && items.some((c) => c.id === passage) ? passage : items.find((c) => page !== undefined && (c.pages ?? []).includes(page))?.id;
  useEffect(() => {
    if (cited) document.getElementById(`chunk-${cited}`)?.scrollIntoView?.({ block: 'center' });
  }, [cited]);
  if (doc.error) return <ErrorState error={doc.error} />;
  return (
    <article className={styles.card} aria-label={doc.data?.name ?? t('app.loading')}>
      <Subtitle2 as="h2">{doc.data?.name}</Subtitle2>
      {chunks.isPending ? <SkeletonRows rows={4} label={t('app.loading')} /> : (
        <ol className={styles.list} aria-label={t('context.documents.passages')}>
          {items.map((c) => (
            <li key={c.id} id={`chunk-${c.id}`} className={c.id === cited ? styles.passage : undefined} aria-current={c.id === cited ? 'location' : undefined}>
              <Caption1 className={styles.muted}>{t('context.documents.passageLine', { pages: (c.pages ?? []).join(', '), heading: (c.headingPath ?? []).join(' › ') })}</Caption1>
              <Text block>{c.text}</Text>
            </li>
          ))}
        </ol>
      )}
    </article>
  );
}

/** A member's searches of a search app (T10.6), with the session like the rest of the app. */
export function memberSearchTransport(ws: string, app: string): SearchTransport {
  return (query, page) => buildRequest(searchAddress(`/api/v1/workspaces/${encodeURIComponent(ws)}/apps/${encodeURIComponent(app)}/search`, query, page), {
    headers: { Accept: 'text/event-stream' },
  });
}

/** A search app's page for a member: the app's name, and its searches with the session. The address's `q` opens with a search. */
function SearchAppPage() {
  const { t } = useTranslation();
  const ws = useRequiredWorkspace().slug;
  const { app = '' } = useParams();
  const [params] = useSearchParams();
  const transport = useMemo(() => memberSearchTransport(ws, app), [ws, app]);
  const item = useQuery({
    queryKey: key(ws, 'apps', 'item', app),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/apps/{app}', { signal, params: { path: { workspace: ws, app } } })).data!,
  });
  return (
    <Page title={item.data?.name ?? t('search.title')}>
      <SearchPage key={app} transport={transport} initialQuery={params.get('q') ?? undefined} />
    </Page>
  );
}

const tabs = ['datasets', 'sources', 'memories', 'retrieval'] as const;

export default function ContextArea() {
  return (
    <Routes>
      <Route path="search/:app" element={<SearchAppPage />} />
      <Route path="*" element={<ContextTabs />} />
    </Routes>
  );
}

function ContextTabs() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const location = useLocation();
  const { ws, bindings, list, binding, setChosen } = useBinding();
  const base = `/w/${ws}/context`;
  const current = tabs.find((tab) => location.pathname.startsWith(`${base}/${tab}`)) ?? 'datasets';
  return (
    <Page title={t('area.context.title')}>
      {bindings.error ? <ErrorState error={bindings.error} onRetry={() => void bindings.refetch()} /> : bindings.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : !binding ? (
        <EmptyState icon={DatabaseMultipleRegular} title={t('context.noBinding')} body={t('context.noBindingBody')} />
      ) : (
        <>
          {list.length > 1 && (
            <Field label={t('context.binding')} style={{ maxWidth: 320, marginBlockEnd: tokens.spacingVerticalM }}>
              <Select value={binding.id} onChange={(_, d) => setChosen(d.value)}>{list.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}</Select>
            </Field>
          )}
          {binding.state !== 'reachable' && (
            <MessageBar intent="error" layout="multiline">
              <MessageBarBody><MessageBarTitle>{t('context.unreachable', { name: binding.name })}</MessageBarTitle>{binding.message ?? t('context.unreachableBody')}</MessageBarBody>
            </MessageBar>
          )}
          <TabList className={styles.tabs} selectedValue={current} onTabSelect={(_, d) => navigate(`${base}/${String(d.value)}${location.search}`)}>
            {tabs.map((tab) => <Tab key={tab} value={tab}>{t(`context.tab.${tab}`)}</Tab>)}
          </TabList>
          <Routes>
            <Route index element={<Navigate to={`${base}/datasets${location.search}`} replace />} />
            <Route path="datasets" element={<Datasets />} />
            <Route path="datasets/:datasetId" element={<DatasetPage />} />
            <Route path="datasets/:datasetId/documents/:documentId" element={<DocumentPage />} />
            <Route path="sources" element={<Sources />} />
            <Route path="memories" element={<Memories />} />
            <Route path="retrieval" element={<Retrieval />} />
          </Routes>
        </>
      )}
    </Page>
  );
}
