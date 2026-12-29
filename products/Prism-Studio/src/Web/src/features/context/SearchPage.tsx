// A search app's page (T10.6): a search box, the results grouped by document as soon as they come, then on the first page the summary
// streaming as it is written with its citations, related searches that search again, and the mind map as a nested list, each section
// only when the app has it on. A section that fails says so quietly and leaves the others; a refusal before the stream (an empty
// search, an app not live, no context layer) is said in words. It knows nothing of where it runs: the Context area and the embedded page
// each give it their transport, and the embedded bundle imports it, so it imports only the client, the libraries and the design system.
import { ChevronLeftRegular, ChevronRightRegular, SearchRegular } from '@fluentui/react-icons';
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { openStream, type ServerEvent } from '@/api/sse';
import { announce } from '@/lib/announce';
import { Button, Caption1, Card, Input, Link, makeStyles, Spinner, Subtitle2, Text, tokens } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';

/** The request of one search: the text and the page (from 1). */
export type SearchTransport = (query: string, page: number) => Request;

/** A search route's address with its query, for a transport: `base` is the route itself, such as `…/apps/{app}/search`. */
export function searchAddress(base: string, query: string, page: number): string {
  const params = new URLSearchParams({ q: query });
  if (page > 1) params.set('page', String(page));
  return `${base}?${params.toString()}`;
}

export interface SearchPassage {
  chunk: string;
  text: string;
  pages?: number[];
  /** Where on its pages the passage is, as the context layer gives it. */
  positions?: unknown;
  score?: number;
  url?: string | null;
}

export interface SearchDocument {
  document: string;
  documentName?: string | null;
  dataset?: string;
  hits?: number;
  bestScore?: number;
  passages: SearchPassage[];
}

export interface SearchResults {
  query: string;
  page: number;
  pageSize: number;
  documents: SearchDocument[];
}

export interface SummarySource {
  id: string | number;
  documentName?: string | null;
  document?: string;
  dataset?: string;
  pages?: number[];
}

export interface Summary {
  text: string;
  citations: { start: number; end: number; sources: number[] }[];
  sources: SummarySource[];
}

export interface MindMapNode {
  label: string;
  children?: MindMapNode[];
}

type Section = 'results' | 'summary' | 'related' | 'mindmap';
const sections: readonly Section[] = ['results', 'summary', 'related', 'mindmap'];

interface SearchState {
  query: string;
  page: number;
  /** Whether the stream is open: until `done`, or until it closes. */
  busy: boolean;
  results?: SearchResults;
  /** The summary as its pieces came, until it is completed. */
  writing: string;
  summary?: Summary;
  related?: string[];
  mindMap?: MindMapNode;
  failed: Partial<Record<Section, string>>;
  error?: unknown;
}

const initial: SearchState = { query: '', page: 1, busy: false, writing: '', failed: {} };

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalL, alignContent: 'start', maxWidth: '96ch', width: '100%', margin: '0 auto', padding: tokens.spacingHorizontalL, boxSizing: 'border-box', minHeight: 0, overflowY: 'auto' },
  form: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center' },
  grow: { flexGrow: 1 },
  layout: { display: 'grid', gap: tokens.spacingHorizontalXL, gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))', alignItems: 'start' },
  column: { display: 'grid', gap: tokens.spacingVerticalM, minWidth: 0 },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalM },
  card: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalM },
  passages: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  passage: { display: 'grid', gap: '2px', borderLeft: `2px solid ${tokens.colorNeutralStroke2}`, paddingInlineStart: tokens.spacingHorizontalM },
  muted: { color: tokens.colorNeutralForeground3 },
  summary: { whiteSpace: 'pre-wrap', lineHeight: tokens.lineHeightBase400 },
  marker: { fontSize: tokens.fontSizeBase100, marginInlineStart: '2px', padding: `0 ${tokens.spacingHorizontalXXS}`, borderRadius: tokens.borderRadiusSmall, backgroundColor: tokens.colorBrandBackground2, color: tokens.colorBrandForeground2 },
  sources: { margin: 0, paddingInlineStart: tokens.spacingHorizontalXL, display: 'grid', gap: '2px' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  tree: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: '2px' },
});

/** A passage's link only when it is a web page or a path of this site: never script, data or another scheme. */
function safeUrl(url: string | null | undefined): string | undefined {
  if (!url) return undefined;
  return /^(https?:\/\/|\/(?!\/))/i.test(url) ? url : undefined;
}

/** The summary's text cut at its cited spans, each followed by the numbers of its sources. Offsets count characters of the text. */
function cited(summary: Summary): { text: string; sources: number[] }[] {
  const parts: { text: string; sources: number[] }[] = [];
  const length = summary.text.length;
  let at = 0;
  const spans = [...summary.citations].filter((c) => Number.isFinite(c.start) && Number.isFinite(c.end)).sort((a, b) => a.end - b.end);
  for (const span of spans) {
    const end = Math.min(Math.max(span.end, at), length);
    parts.push({ text: summary.text.slice(at, end), sources: span.sources });
    at = end;
  }
  if (at < length || parts.length === 0) parts.push({ text: summary.text.slice(at), sources: [] });
  return parts;
}

function sourceOf(summary: Summary, n: number): SummarySource | undefined {
  return summary.sources.find((s) => String(s.id) === String(n)) ?? summary.sources[n - 1];
}

function MindMap({ node }: { node: MindMapNode }) {
  const styles = useStyles();
  const children = node.children ?? [];
  return (
    <li>
      <Text>{node.label}</Text>
      {children.length > 0 && <ul className={styles.tree}>{children.map((c, i) => <MindMap key={`${c.label}-${i}`} node={c} />)}</ul>}
    </li>
  );
}

export interface SearchPageProps {
  transport: SearchTransport;
  /** A search to run when the page opens. */
  initialQuery?: string | undefined;
}

export function SearchPage({ transport, initialQuery }: SearchPageProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [text, setText] = useState(initialQuery ?? '');
  const [state, setState] = useState<SearchState>(initial);
  const stream = useRef<{ close(): void } | null>(null);
  const generation = useRef(0);
  const ids = useId().replace(/:/g, '');

  const search = (query: string, page: number) => {
    const q = query.trim();
    if (q === '') return;
    stream.current?.close();
    const mine = (generation.current += 1);
    const update = (change: (s: SearchState) => SearchState) => {
      if (generation.current === mine) setState(change);
    };
    setState({ ...initial, query: q, page, busy: true });
    stream.current = openStream<Record<string, unknown>>(() => transport(q, page), {
      onEvent: (e: ServerEvent<Record<string, unknown>>) => {
        const d = e.data;
        switch (e.event) {
          case 'results': {
            const results = d as unknown as SearchResults;
            const documents = Array.isArray(results.documents) ? results.documents : [];
            update((s) => ({ ...s, results: { ...results, documents } }));
            if (generation.current === mine) announce(t('search.found', { count: documents.length }));
            break;
          }
          case 'summary.delta':
            update((s) => ({ ...s, writing: s.writing + (typeof d.text === 'string' ? d.text : '') }));
            break;
          case 'summary.completed':
            update((s) => ({
              ...s,
              writing: '',
              summary: {
                text: typeof d.text === 'string' ? d.text : s.writing,
                citations: Array.isArray(d.citations) ? (d.citations as Summary['citations']) : [],
                sources: Array.isArray(d.sources) ? (d.sources as SummarySource[]) : [],
              },
            }));
            break;
          case 'related':
            update((s) => ({ ...s, related: Array.isArray(d.queries) ? (d.queries as unknown[]).filter((x): x is string => typeof x === 'string') : [] }));
            break;
          case 'mindmap':
            if (d.mindMap && typeof d.mindMap === 'object') update((s) => ({ ...s, mindMap: d.mindMap as MindMapNode }));
            break;
          case 'section.failed': {
            const section = sections.find((x) => x === d.section);
            if (section) update((s) => ({ ...s, failed: { ...s.failed, [section]: typeof d.code === 'string' ? d.code : 'studio.search.section_failed' } }));
            break;
          }
          default:
            break;
        }
      },
      onClose: (reason, error) => update((s) => ({ ...s, busy: false, ...(reason === 'error' ? { error } : {}) })),
    }, {
      endsOn: (e) => e.event === 'done',
      // A search is not resumed: a dropped stream ends it as it stands, and searching again starts it afresh.
      reconnect: () => undefined,
    });
  };

  // The search the page opens with, once; a stream still open closes with the page.
  const opened = useRef(false);
  useEffect(() => {
    if (!opened.current && initialQuery) {
      opened.current = true;
      search(initialQuery, 1);
    }
    return undefined;
    // Only when the page opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  useEffect(() => () => stream.current?.close(), []);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    search(text, 1);
  };
  const searchFor = (query: string) => {
    setText(query);
    search(query, 1);
  };

  const { results, summary, related, mindMap, failed, busy } = state;
  const started = state.query !== '';
  const documents = results?.documents ?? [];
  const pageSize = results?.pageSize ?? 0;
  const hasNext = results !== undefined && pageSize > 0 && documents.length >= pageSize;
  const writing = state.writing !== '';
  const notice = (section: Section) => failed[section] !== undefined && (
    <Caption1 role="status" className={styles.muted} data-section={section}>{t(`search.failed.${section}`)}</Caption1>
  );

  return (
    <div className={styles.root}>
      <form role="search" className={styles.form} onSubmit={submit} aria-label={t('search.title')}>
        <Input className={styles.grow} value={text} onChange={(_, d) => setText(d.value)} contentBefore={<SearchRegular aria-hidden />}
          type="search" aria-label={t('search.box')} placeholder={t('search.placeholder')} />
        <Button appearance="primary" type="submit" disabled={text.trim() === ''}>{t('search.submit')}</Button>
      </form>

      {!started && <Caption1 className={styles.muted}>{t('search.prompt')}</Caption1>}
      {state.error !== undefined && <ErrorState error={state.error} onRetry={() => search(state.query, state.page)} compact={results !== undefined} />}
      {busy && results === undefined && <Spinner size="small" label={t('search.searching')} />}

      {started && (results !== undefined || failed.results !== undefined || summary !== undefined || state.writing !== '' || related !== undefined || mindMap !== undefined) && (
        <div className={styles.layout}>
          <section className={styles.column} aria-label={t('search.results')} aria-busy={busy && results === undefined}>
            <Subtitle2 as="h2">{t('search.results')}</Subtitle2>
            {notice('results')}
            {results !== undefined && (documents.length === 0 ? (
              <Text>{t('search.none', { query: state.query })}</Text>
            ) : (
              <ul className={styles.list} aria-label={t('search.documents')}>
                {documents.map((doc) => {
                  const name = doc.documentName || doc.document;
                  const pages = [...new Set(doc.passages.flatMap((p) => p.pages ?? []))].sort((a, b) => a - b);
                  return (
                    <li key={doc.document}>
                      <Card className={styles.card} role="group" aria-label={name}>
                        <Text as="h3" weight="semibold">{name}</Text>
                        <Caption1 className={styles.muted}>
                          {t('search.passages', { count: doc.passages.length })}
                          {pages.length > 0 && ` · ${t('search.pages', { count: pages.length, pages: pages.join(', ') })}`}
                        </Caption1>
                        <ol className={styles.passages} aria-label={t('search.passagesOf', { name })}>
                          {doc.passages.map((p) => {
                            const href = safeUrl(p.url);
                            return (
                              <li key={p.chunk} className={styles.passage}>
                                {(p.pages ?? []).length > 0 && <Caption1 className={styles.muted}>{t('search.pages', { count: p.pages!.length, pages: p.pages!.join(', ') })}</Caption1>}
                                <Text>{p.text}</Text>
                                {href && <Link href={href} target="_blank" rel="noopener noreferrer">{t('search.open')}</Link>}
                              </li>
                            );
                          })}
                        </ol>
                      </Card>
                    </li>
                  );
                })}
              </ul>
            ))}
            {results !== undefined && (state.page > 1 || hasNext) && (
              <nav className={styles.row} aria-label={t('search.paging')}>
                <Button icon={<ChevronLeftRegular />} disabled={state.page <= 1 || busy} onClick={() => search(state.query, state.page - 1)}>{t('search.previous')}</Button>
                <Caption1>{t('search.page', { n: state.page })}</Caption1>
                <Button icon={<ChevronRightRegular />} iconPosition="after" disabled={!hasNext || busy} onClick={() => search(state.query, state.page + 1)}>{t('search.next')}</Button>
              </nav>
            )}
          </section>

          {(summary !== undefined || writing || failed.summary !== undefined || related !== undefined || failed.related !== undefined || mindMap !== undefined || failed.mindmap !== undefined) && (
            <div className={styles.column}>
              {(summary !== undefined || writing || failed.summary !== undefined) && (
                <section className={styles.column} aria-label={t('search.summary')} aria-busy={summary === undefined && writing}>
                  <Subtitle2 as="h2">{t('search.summary')}</Subtitle2>
                  {notice('summary')}
                  {summary === undefined && writing && <Text className={styles.summary}>{state.writing}</Text>}
                  {summary !== undefined && (
                    <>
                      <Text className={styles.summary}>
                        {cited(summary).map((part, i) => (
                          <span key={i}>
                            {part.text}
                            {part.sources.map((n) => {
                              const source = sourceOf(summary, n);
                              const label = t('search.source', { n, name: source?.documentName || source?.document || '' });
                              return (
                                <sup key={n}><Link href={`#${ids}-source-${n}`} className={styles.marker} aria-label={label} title={label}>{n}</Link></sup>
                              );
                            })}
                          </span>
                        ))}
                      </Text>
                      {summary.sources.length > 0 && (
                        <ol className={styles.sources} aria-label={t('search.sources')}>
                          {summary.sources.map((s, i) => {
                            const n = Number(s.id) || i + 1;
                            return (
                              <li key={String(s.id)} value={n} id={`${ids}-source-${n}`}>
                                <Caption1>
                                  {s.documentName || s.document}
                                  {(s.pages ?? []).length > 0 && ` · ${t('search.pages', { count: s.pages!.length, pages: s.pages!.join(', ') })}`}
                                </Caption1>
                              </li>
                            );
                          })}
                        </ol>
                      )}
                    </>
                  )}
                </section>
              )}
              {(related !== undefined || failed.related !== undefined) && (
                <section className={styles.column} aria-label={t('search.related')}>
                  <Subtitle2 as="h2">{t('search.related')}</Subtitle2>
                  {notice('related')}
                  {related !== undefined && related.length > 0 && (
                    <ul className={styles.row} style={{ listStyleType: 'none', margin: 0, padding: 0 }}>
                      {related.map((q) => <li key={q}><Button size="small" appearance="outline" onClick={() => searchFor(q)}>{q}</Button></li>)}
                    </ul>
                  )}
                </section>
              )}
              {(mindMap !== undefined || failed.mindmap !== undefined) && (
                <section className={styles.column} aria-label={t('search.mindMap')}>
                  <Subtitle2 as="h2">{t('search.mindMap')}</Subtitle2>
                  {notice('mindmap')}
                  {mindMap !== undefined && <ul className={styles.tree}><MindMap node={mindMap} /></ul>}
                </section>
              )}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
