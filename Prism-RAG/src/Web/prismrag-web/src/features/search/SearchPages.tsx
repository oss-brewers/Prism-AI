import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import type { ServerEvent } from '@prismrag/client';
import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useParams, useSearchParams } from 'react-router';

import { messageOf } from '@/api/hooks';
import {
  highlightParts,
  publicSearch,
  readPublicSearchApp,
  streamSearch,
  useDeleteSearchApp,
  useSaveSearchApp,
  useSearchApp,
  useSearchApps,
  useSetSearchAppPublishing,
  type MindMapNode,
  type SearchApp,
  type SearchDocument,
  type SearchEvent,
  type SearchFeatures,
  type SearchHit,
  type SearchStreamer,
} from '@/api/searchApps';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '48rem' },
  layout: { display: 'grid', gridTemplateColumns: 'minmax(12rem, 1fr) 3fr', columnGap: tokens.spacingHorizontalXL },
  box: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  hit: { textAlign: 'start', whiteSpace: 'pre-wrap', wordBreak: 'break-word', height: 'auto' },
  match: { backgroundColor: tokens.colorPaletteYellowBackground2, fontStyle: 'normal' },
  text: { whiteSpace: 'pre-wrap', wordBreak: 'break-word' },
});

/** Where a search stands, as the events of its stream build it. */
export interface SearchState {
  readonly status: 'idle' | 'searching' | 'done' | 'failed';
  readonly documents: readonly SearchDocument[];
  readonly allDocuments: readonly SearchDocument[];
  readonly total: number;
  readonly page: number;
  readonly summary: string;
  readonly summarySources: SearchEvent['sources'];
  readonly related: readonly string[];
  readonly mindMap: MindMapNode | null;
  readonly failures: readonly string[];
}

export const emptySearch: SearchState = {
  status: 'idle',
  documents: [],
  allDocuments: [],
  total: 0,
  page: 1,
  summary: '',
  summarySources: null,
  related: [],
  mindMap: null,
  failures: [],
};

/** The search after one more event of its stream. */
export function applySearchEvent(state: SearchState, event: ServerEvent<SearchEvent>): SearchState {
  const data = event.data;
  switch (event.event) {
    case 'results':
      return {
        ...state,
        documents: data.documents ?? [],
        allDocuments: data.allDocuments ?? [],
        total: Number(data.total ?? 0),
        page: Number(data.page ?? 1),
      };
    case 'summary.delta':
      return { ...state, summary: state.summary + (data.text ?? '') };
    case 'summary.completed':
      return { ...state, summary: data.text ?? state.summary, summarySources: data.sources ?? null };
    case 'related':
      return { ...state, related: data.queries ?? [] };
    case 'mindmap':
      return { ...state, mindMap: (data.mindMap as MindMapNode | null | undefined) ?? null };
    case 'section.failed':
      return { ...state, failures: [...state.failures, data.section ?? ''] };
    case 'done':
      return { ...state, status: 'done' };
    default:
      return state;
  }
}

function Highlighted({ hit }: { readonly hit: SearchHit }) {
  const styles = useStyles();
  if (!hit.highlighted) return <>{hit.text}</>;
  return (
    <>
      {highlightParts(hit.highlighted).map((part, index) =>
        part.match ? (
          <mark key={index} className={styles.match}>
            {part.text}
          </mark>
        ) : (
          <span key={index}>{part.text}</span>
        ),
      )}
    </>
  );
}

function MindMapTree({ node }: { readonly node: MindMapNode }) {
  return (
    <li>
      {node.label}
      {node.children.length > 0 ? (
        <ul>
          {node.children.map((child, index) => (
            <MindMapTree key={`${child.label}-${String(index)}`} node={child} />
          ))}
        </ul>
      ) : null}
    </li>
  );
}

/**
 * A search of an app (FR-SRCH-002, FR-SRCH-003): the query, the results grouped by document with their matches
 * highlighted, a filter of the documents, a preview of a result, pages; and the summary as it is written, with its
 * sources, the related searches and the mind map, each shown as it arrives.
 */
export function SearchView({
  app,
  streamer,
  chunkLinks = false,
}: {
  readonly app: string;
  readonly streamer: SearchStreamer;
  readonly chunkLinks?: boolean;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const [query, setQuery] = useState('');
  const [state, setState] = useState<SearchState>(emptySearch);
  const [filter, setFilter] = useState<readonly string[]>([]);
  const [preview, setPreview] = useState<SearchHit>();
  const controller = useRef<AbortController | null>(null);

  useEffect(
    () => () => {
      controller.current?.abort();
    },
    [],
  );

  const run = async (text: string, documents: readonly string[], page: number) => {
    controller.current?.abort();
    const current = new AbortController();
    controller.current = current;
    setPreview(undefined);
    setState({
      ...emptySearch,
      status: 'searching',
      page,
      allDocuments: page > 1 || documents.length > 0 ? state.allDocuments : [],
    });
    try {
      for await (const event of streamer(app, { query: text, documents, page }, current.signal)) {
        setState((previous) => applySearchEvent(previous, event));
      }
    } catch {
      if (!current.signal.aborted) setState((previous) => ({ ...previous, status: 'failed' }));
    }
  };

  const search = (text: string, documents: readonly string[] = filter, page = 1) => {
    if (text.trim().length === 0) return;
    void run(text.trim(), documents, page);
  };

  const pageSize = state.documents.reduce((count, document) => count + document.results.length, 0);
  return (
    <div className={styles.form}>
      <form
        className={styles.row}
        role="search"
        onSubmit={(event) => {
          event.preventDefault();
          setFilter([]);
          search(query, []);
        }}
      >
        <Field label={t('search.query')}>
          <Input
            value={query}
            onChange={(_, data) => {
              setQuery(data.value);
            }}
          />
        </Field>
        <Button type="submit" appearance="primary" disabled={query.trim().length === 0 || state.status === 'searching'}>
          {t('search.go')}
        </Button>
      </form>
      {state.status === 'searching' ? <Spinner size="tiny" label={t('search.searching')} /> : null}
      {state.status === 'failed' ? <ErrorState title={t('search.failedSearch')} message="" /> : null}
      {state.failures.map((section) => (
        <Text key={section} role="alert">
          {t('search.sectionFailed', { section: t(`search.sectionNames.${section}`, { defaultValue: section }) })}
        </Text>
      ))}
      {state.summary ? (
        <section className={styles.box} aria-label={t('search.summaryTitle')}>
          <Title3 as="h2">{t('search.summaryTitle')}</Title3>
          <Text className={styles.text}>{state.summary}</Text>
          {state.summarySources && state.summarySources.length > 0 ? (
            <ol aria-label={t('search.sources')}>
              {state.summarySources.map((source) => (
                <li key={String(source.id)} value={Number(source.id)}>
                  {source.documentName ?? source.chunkId}
                </li>
              ))}
            </ol>
          ) : null}
        </section>
      ) : null}
      {state.status !== 'idle' && state.status !== 'searching' && state.documents.length === 0 ? (
        <EmptyState title={t('search.noResults')} />
      ) : null}
      {state.documents.length > 0 || state.allDocuments.length > 0 ? (
        <div className={styles.layout}>
          <fieldset className={styles.box}>
            <legend>{t('search.documents')}</legend>
            {state.allDocuments.map((document) => (
              <Checkbox
                key={document.document}
                label={`${document.name} (${t('search.hits', { count: Number(document.hits) })})`}
                checked={filter.includes(document.document)}
                onChange={(_, data) => {
                  const next =
                    data.checked === true
                      ? [...filter, document.document]
                      : filter.filter((kept) => kept !== document.document);
                  setFilter(next);
                  search(query, next);
                }}
              />
            ))}
          </fieldset>
          <section className={styles.form} aria-label={t('search.results')}>
            <Text>{t('search.total', { count: state.total })}</Text>
            {state.documents.map((document) => (
              <div key={document.document} className={styles.box}>
                <Title3 as="h3">{document.name}</Title3>
                {document.results.map((hit) => (
                  <Button
                    key={hit.chunkId}
                    appearance="subtle"
                    className={styles.hit}
                    onClick={() => {
                      setPreview(hit);
                    }}
                  >
                    <span>
                      <Highlighted hit={hit} />
                    </span>
                  </Button>
                ))}
              </div>
            ))}
            <div className={styles.row}>
              <Button
                disabled={state.page <= 1 || state.status === 'searching'}
                onClick={() => {
                  search(query, filter, state.page - 1);
                }}
              >
                {t('search.previous')}
              </Button>
              <Text>{t('search.page', { page: state.page })}</Text>
              <Button
                disabled={state.page * Math.max(pageSize, 1) >= state.total || state.status === 'searching'}
                onClick={() => {
                  search(query, filter, state.page + 1);
                }}
              >
                {t('search.next')}
              </Button>
            </div>
          </section>
        </div>
      ) : null}
      {preview ? (
        <section className={styles.box} aria-label={t('search.preview')}>
          <Title3 as="h2">{preview.documentName ?? t('search.preview')}</Title3>
          {preview.pages.length > 0 ? <Text>{t('search.pages', { pages: preview.pages.join(', ') })}</Text> : null}
          <Text className={styles.text}>
            <Highlighted hit={preview} />
          </Text>
          <div className={styles.row}>
            {chunkLinks && preview.dataset && preview.document ? (
              <RouterLink to={`/datasets/${preview.dataset}/documents/${preview.document}/chunks`}>
                {t('search.viewChunks')}
              </RouterLink>
            ) : null}
            <Button
              onClick={() => {
                setPreview(undefined);
              }}
            >
              {t('search.closePreview')}
            </Button>
          </div>
        </section>
      ) : null}
      {state.related.length > 0 ? (
        <section className={styles.box} aria-label={t('search.relatedTitle')}>
          <Title3 as="h2">{t('search.relatedTitle')}</Title3>
          <div className={styles.row}>
            {state.related.map((related) => (
              <Button
                key={related}
                size="small"
                onClick={() => {
                  setQuery(related);
                  setFilter([]);
                  search(related, []);
                }}
              >
                {related}
              </Button>
            ))}
          </div>
        </section>
      ) : null}
      {state.mindMap ? (
        <section className={styles.box} aria-label={t('search.mindMapTitle')}>
          <Title3 as="h2">{t('search.mindMapTitle')}</Title3>
          <ul>
            <MindMapTree node={state.mindMap} />
          </ul>
        </section>
      ) : null}
    </div>
  );
}

interface Draft {
  readonly name: string;
  readonly description: string;
  readonly datasets: string;
  readonly chatModel: string;
  readonly temperature: string;
  readonly topN: string;
  readonly similarityThreshold: string;
  readonly keywordWeight: string;
  readonly rerankCandidates: string;
  readonly rerankModel: string;
  readonly features: SearchFeatures;
  readonly sharingScope: string;
}

/** The form's values for an app, or for a new one. */
export function draftOf(app?: SearchApp): Draft {
  return {
    name: app?.name ?? '',
    description: app?.description ?? '',
    datasets: (app?.datasets ?? []).join('\n'),
    chatModel: app?.chatModel ?? '',
    temperature: String(app?.temperature ?? 0.2),
    topN: String(app?.retrieval.topN ?? 8),
    similarityThreshold: String(app?.retrieval.similarityThreshold ?? 0.2),
    keywordWeight: String(app?.retrieval.keywordWeight ?? 0.7),
    rerankCandidates: String(app?.retrieval.rerankCandidates ?? 64),
    rerankModel: app?.retrieval.rerankModel ?? '',
    features: app?.features ?? { summary: false, related: false, mindMap: false },
    sharingScope: app?.sharingScope ?? 'private',
  };
}

/** The request a form's values make; the retrieval settings the form does not show are the app's own. */
export function requestOf(draft: Draft, app?: SearchApp) {
  return {
    name: draft.name.trim(),
    description: draft.description.trim() || null,
    datasets: draft.datasets
      .split(/[\s,]+/)
      .map((dataset) => dataset.trim())
      .filter((dataset) => dataset.length > 0),
    chatModel: draft.chatModel.trim() || null,
    temperature: Number(draft.temperature),
    retrieval: {
      ...(app?.retrieval ?? {}),
      topN: Number(draft.topN),
      similarityThreshold: Number(draft.similarityThreshold),
      keywordWeight: Number(draft.keywordWeight),
      rerankCandidates: Number(draft.rerankCandidates),
      rerankModel: draft.rerankModel.trim() || null,
    },
    features: draft.features,
    sharingScope: draft.sharingScope,
  };
}

/** A search app's settings (FR-SRCH-001, FR-SRCH-002): datasets, retrieval, the generated features and their model, sharing, publishing. */
export function SearchSettingsPanel({ app, onDone }: { readonly app?: SearchApp; readonly onDone: () => void }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const save = useSaveSearchApp();
  const publishing = useSetSearchAppPublishing(app?.id ?? '');
  const [value, setValue] = useState(() => draftOf(app));
  const number = (
    name: 'temperature' | 'topN' | 'similarityThreshold' | 'keywordWeight' | 'rerankCandidates',
    label: string,
  ) => (
    <Field label={label}>
      <Input
        type="number"
        value={value[name]}
        onChange={(_, data) => {
          setValue({ ...value, [name]: data.value });
        }}
      />
    </Field>
  );
  return (
    <section className={styles.form} aria-label={app ? t('search.settings') : t('search.new')}>
      <Title3 as="h2">{app ? t('search.settings') : t('search.new')}</Title3>
      <Field label={t('search.name')} required>
        <Input
          value={value.name}
          onChange={(_, data) => {
            setValue({ ...value, name: data.value });
          }}
        />
      </Field>
      <Field label={t('search.description')}>
        <Textarea
          value={value.description}
          onChange={(_, data) => {
            setValue({ ...value, description: data.value });
          }}
        />
      </Field>
      <Field label={t('search.datasets')} hint={t('search.datasetsHint')} required>
        <Textarea
          value={value.datasets}
          onChange={(_, data) => {
            setValue({ ...value, datasets: data.value });
          }}
        />
      </Field>
      <div className={styles.row}>
        {number('topN', t('search.topN'))}
        {number('similarityThreshold', t('search.similarityThreshold'))}
        {number('keywordWeight', t('search.keywordWeight'))}
        {number('rerankCandidates', t('search.rerankCandidates'))}
      </div>
      <Field label={t('search.rerankModel')}>
        <Input
          value={value.rerankModel}
          onChange={(_, data) => {
            setValue({ ...value, rerankModel: data.value });
          }}
        />
      </Field>
      <fieldset className={styles.box}>
        <legend>{t('search.features')}</legend>
        {(['summary', 'related', 'mindMap'] as const).map((feature) => (
          <Checkbox
            key={feature}
            label={t(`search.${feature}`)}
            checked={value.features[feature]}
            onChange={(_, data) => {
              setValue({ ...value, features: { ...value.features, [feature]: data.checked === true } });
            }}
          />
        ))}
        <Field label={t('search.chatModel')} hint={t('search.chatModelHint')}>
          <Input
            value={value.chatModel}
            onChange={(_, data) => {
              setValue({ ...value, chatModel: data.value });
            }}
          />
        </Field>
        {number('temperature', t('search.temperature'))}
      </fieldset>
      <Field label={t('search.sharing')}>
        <Dropdown
          value={t(`search.scopes.${value.sharingScope}`, { defaultValue: value.sharingScope })}
          selectedOptions={[value.sharingScope]}
          onOptionSelect={(_, data) => {
            setValue({ ...value, sharingScope: data.optionValue ?? 'private' });
          }}
        >
          <Option value="private">{t('search.scopes.private')}</Option>
          <Option value="workspace">{t('search.scopes.workspace')}</Option>
        </Dropdown>
      </Field>
      {app ? (
        <Checkbox
          label={t('search.publish')}
          checked={app.public}
          disabled={publishing.isPending}
          onChange={(_, data) => {
            publishing.mutate(data.checked === true);
          }}
        />
      ) : null}
      <div className={styles.row}>
        <Button
          appearance="primary"
          disabled={save.isPending || value.name.trim().length === 0}
          onClick={() => {
            save.mutate({ ...(app ? { app: app.id } : {}), request: requestOf(value, app) }, { onSuccess: onDone });
          }}
        >
          {t('search.save')}
        </Button>
        <Button onClick={onDone}>{t('search.cancel')}</Button>
      </div>
      {save.isError ? <ErrorState title={t('search.saveFailed')} message={messageOf(save.error)} /> : null}
    </section>
  );
}

/** The search apps (FR-SRCH-001): each with its datasets, features and sharing; an app created, opened, set or deleted. */
export function SearchAppListPage() {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const apps = useSearchApps();
  const remove = useDeleteSearchApp();
  const [editing, setEditing] = useState<SearchApp | 'new'>();
  const [deleting, setDeleting] = useState<SearchApp>();
  if (apps.isPending) return <Spinner label={t('search.loading')} />;
  if (apps.isError) return <ErrorState title={t('search.failed')} message={messageOf(apps.error)} />;
  return (
    <div className={styles.page}>
      <Title2 as="h1">{t('search.title')}</Title2>
      {editing ? (
        <SearchSettingsPanel
          {...(editing === 'new' ? {} : { app: editing })}
          onDone={() => {
            setEditing(undefined);
          }}
        />
      ) : (
        <div className={styles.row}>
          <Button
            appearance="primary"
            onClick={() => {
              setEditing('new');
            }}
          >
            {t('search.new')}
          </Button>
        </div>
      )}
      {apps.data.length === 0 ? (
        <EmptyState title={t('search.none')} />
      ) : (
        <Table aria-label={t('search.title')}>
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('search.name')}</TableHeaderCell>
              <TableHeaderCell>{t('search.features')}</TableHeaderCell>
              <TableHeaderCell>{t('search.sharing')}</TableHeaderCell>
              <TableHeaderCell>{t('search.actions')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {apps.data.map((app) => (
              <TableRow key={app.id}>
                <TableCell>
                  <RouterLink to={`/search-apps/${app.id}`}>{app.name}</RouterLink>
                </TableCell>
                <TableCell>
                  {(['summary', 'related', 'mindMap'] as const)
                    .filter((feature) => app.features[feature])
                    .map((feature) => t(`search.${feature}`))
                    .join(', ')}
                </TableCell>
                <TableCell>{t(`search.scopes.${app.sharingScope}`, { defaultValue: app.sharingScope })}</TableCell>
                <TableCell>
                  <Button
                    size="small"
                    onClick={() => {
                      setEditing(app);
                    }}
                  >
                    {t('search.settings')}
                  </Button>
                  <Button
                    size="small"
                    aria-label={t('search.deleteApp', { name: app.name })}
                    onClick={() => {
                      setDeleting(app);
                    }}
                  >
                    {t('search.delete')}
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('search.deleteTitle', { name: deleting?.name ?? '' })}
        message={t('search.deleteMessage')}
        confirmLabel={t('search.delete')}
        busy={remove.isPending}
        onConfirm={() => {
          if (deleting) remove.mutate(deleting.id);
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
    </div>
  );
}

/** A search app's page (FR-SRCH-003): its search, and its settings. */
export function SearchPage({ streamer = streamSearch }: { readonly streamer?: SearchStreamer }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const { searchAppId = '' } = useParams();
  const app = useSearchApp(searchAppId);
  const [settings, setSettings] = useState(false);
  if (app.isPending) return <Spinner label={t('search.loading')} />;
  if (app.isError) return <ErrorState title={t('search.notFound')} message={messageOf(app.error)} />;
  return (
    <div className={styles.page}>
      <RouterLink to="/search-apps">{t('search.title')}</RouterLink>
      <Title2 as="h1">{app.data.name}</Title2>
      {app.data.description ? <Text>{app.data.description}</Text> : null}
      <div className={styles.row}>
        <Button
          onClick={() => {
            setSettings(!settings);
          }}
        >
          {t('search.settings')}
        </Button>
      </div>
      {settings ? (
        <SearchSettingsPanel
          key={app.data.updatedAt}
          app={app.data}
          onDone={() => {
            setSettings(false);
          }}
        />
      ) : null}
      <SearchView app={app.data.id} streamer={streamer} chunkLinks />
    </div>
  );
}

/** The public page of a search app (FR-SRCH-004), which an embed token in the link opens without a session. */
export function PublicSearchPage({ streamer }: { readonly streamer?: SearchStreamer }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const { searchAppId = '' } = useParams();
  const [search] = useSearchParams();
  const token = search.get('token') ?? '';
  const app = useQuery({
    queryKey: ['public-search-app', searchAppId, token],
    queryFn: () => readPublicSearchApp(searchAppId, token),
    retry: false,
  });
  if (app.isPending) return <Spinner label={t('search.loading')} />;
  if (app.isError) return <ErrorState title={t('search.publicTitle')} message={t('search.publicMissing')} />;
  return (
    <div className={styles.page}>
      <Title2 as="h1">{app.data.name}</Title2>
      {app.data.description ? <Text>{app.data.description}</Text> : null}
      <SearchView app={app.data.id} streamer={streamer ?? publicSearch(token)} />
    </div>
  );
}
