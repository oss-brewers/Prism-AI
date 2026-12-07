import {
  Badge,
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Switch,
  Tab,
  TabList,
  Text,
  Textarea,
  Title2,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { useCallback, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import {
  useAddChunk,
  useAllChunks,
  useChunkBatch,
  useManualEdits,
  useParsedDocument,
  useUpdateChunk,
  type ChunkView,
} from '@/api/chunks';
import { api } from '@/api/client';
import { count, useDocuments, useParseDocuments } from '@/api/datasets';
import { messageOf } from '@/api/hooks';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';
import { PdfViewer, type PdfHighlight, type PdfViewerHandle } from '@/components/PdfViewer';

import { DatasetNavigation } from './DatasetPages';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  split: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) minmax(320px, 1fr)',
    gap: tokens.spacingHorizontalL,
    minHeight: '70vh',
  },
  source: { minHeight: '70vh', display: 'flex', flexDirection: 'column' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    overflowY: 'auto',
    maxHeight: '75vh',
  },
  chunk: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  chosen: { border: `2px solid ${tokens.colorBrandStroke1}` },
  off: { opacity: 0.6 },
  text: { whiteSpace: 'pre-wrap' },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  mark: { backgroundColor: tokens.colorPaletteYellowBackground2 },
  block: { margin: 0, padding: tokens.spacingVerticalXS },
});

/** The chunks' regions on the pages, for the viewer's highlights. */
export function highlightsOf(chunks: readonly ChunkView[]): PdfHighlight[] {
  return chunks.flatMap((chunk) =>
    (chunk.positions ?? []).map((position) => ({
      id: chunk.id,
      page: count(position.page),
      box: position.box.map(Number),
    })),
  );
}

/** The parts of a text with a chunk's text marked, where it stands in it, for a format without positions. */
export function markText(text: string, chunk: string | undefined): { text: string; marked: boolean }[] {
  if (!chunk) return [{ text, marked: false }];
  const at = text.indexOf(chunk.trim());
  if (at < 0) return [{ text, marked: false }];
  const end = at + chunk.trim().length;
  return [
    { text: text.slice(0, at), marked: false },
    { text: text.slice(at, end), marked: true },
    { text: text.slice(end), marked: false },
  ].filter((part) => part.text.length > 0);
}

type Filter = 'all' | 'on' | 'off';

/**
 * A document's source beside its chunks (FR-CHK-001…007): a PDF's pages with each chunk's region marked, or the text of
 * the parsed blocks with the chosen chunk marked for a format without positions; selecting a chunk brings its region into
 * view, and clicking a region selects its chunk. Chunks are edited (text, keywords, questions, tags), added, enabled or
 * disabled and deleted, those changed by hand are marked, and a re-parse first says how many changes it drops. The parsed
 * tab shows the blocks before chunking.
 */
export function ChunkViewerPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '', documentId = '' } = useParams();
  const [filter, setFilter] = useState<Filter>('all');
  const [search, setSearch] = useState('');
  const [tab, setTab] = useState<'chunks' | 'parsed'>('chunks');
  const [selected, setSelected] = useState<string>();
  const [editing, setEditing] = useState<ChunkView | 'new'>();
  const [deleting, setDeleting] = useState<ChunkView>();
  const [reparsing, setReparsing] = useState(false);
  const viewer = useRef<PdfViewerHandle>(null);
  const chunks = useAllChunks(datasetId, documentId, filter === 'all' ? undefined : filter === 'on');
  const documents = useDocuments(datasetId);
  const edits = useManualEdits(datasetId, documentId);
  const parsed = useParsedDocument(datasetId, documentId, true);
  const batch = useChunkBatch(datasetId, documentId);
  const parse = useParseDocuments(datasetId);
  const document = documents.data?.find((candidate) => candidate.id === documentId);
  const isPdf = document?.mediaType === 'application/pdf';

  const shown = useMemo(
    () =>
      (chunks.data ?? []).filter(
        (chunk) => search.length === 0 || chunk.text.toLowerCase().includes(search.toLowerCase()),
      ),
    [chunks.data, search],
  );
  const highlights = useMemo(() => highlightsOf(chunks.data ?? []), [chunks.data]);
  const load = useCallback(async () => {
    const { data } = await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/content', {
      params: { path: { datasetId, documentId } },
      parseAs: 'arrayBuffer',
    });
    if (!data) throw new Error(t('viewer.noContent'));
    return data;
  }, [datasetId, documentId, t]);

  const choose = (chunk: ChunkView) => {
    setSelected(chunk.id);
    const position = chunk.positions?.[0];
    if (position) viewer.current?.scrollTo(count(position.page), position.box.map(Number));
  };

  const sourceText = (parsed.data?.blocks ?? []).map((block) => block.text).join('\n\n');
  const selectedChunk = chunks.data?.find((chunk) => chunk.id === selected);
  const editedCount = count(edits.data?.total);

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('viewer.title', { name: document?.name ?? '' })}</Title2>
      <DatasetNavigation dataset={datasetId} />
      <div className={styles.row}>
        <TabList
          selectedValue={tab}
          onTabSelect={(_, data) => {
            setTab(data.value === 'parsed' ? 'parsed' : 'chunks');
          }}
        >
          <Tab value="chunks">{t('viewer.chunksTab')}</Tab>
          <Tab value="parsed">{t('viewer.parsedTab')}</Tab>
        </TabList>
        <Button
          onClick={() => {
            setReparsing(true);
          }}
        >
          {t('viewer.reparse')}
        </Button>
        {parse.isSuccess ? <Text>{t('viewer.reparsing')}</Text> : null}
      </div>
      {tab === 'parsed' ? (
        <section aria-label={t('viewer.parsedTab')}>
          {parsed.isPending ? <Spinner label={t('loading')} /> : null}
          {parsed.error ? <ErrorState title={t('viewer.noParsed')} error={parsed.error} /> : null}
          {(parsed.data?.blocks ?? []).map((block) => (
            <p key={block.order} className={styles.block}>
              <Badge appearance="outline">{t(`viewer.kind.${block.kind}`, { defaultValue: block.kind })}</Badge>{' '}
              {block.page !== null ? (
                <Text size={200}>{t('viewer.atPage', { page: count(block.page) + 1 })} </Text>
              ) : null}
              <Text className={styles.text}>{block.text}</Text>
            </p>
          ))}
        </section>
      ) : (
        <div className={styles.split}>
          <section className={styles.source} aria-label={t('viewer.source')}>
            {isPdf ? (
              <PdfViewer
                ref={viewer}
                load={load}
                highlights={highlights}
                selected={selected}
                onSelect={setSelected}
                label={t('viewer.source')}
              />
            ) : (
              <Text className={styles.text} aria-label={t('viewer.sourceText')}>
                {markText(sourceText, selectedChunk?.text).map((part, index) =>
                  part.marked ? (
                    <mark key={index} className={styles.mark}>
                      {part.text}
                    </mark>
                  ) : (
                    <span key={index}>{part.text}</span>
                  ),
                )}
              </Text>
            )}
          </section>
          <section className={styles.list} aria-label={t('viewer.chunksTab')}>
            <div className={styles.row}>
              <Field label={t('chunks.search')}>
                <Input
                  value={search}
                  onChange={(_, data) => {
                    setSearch(data.value);
                  }}
                />
              </Field>
              <Field label={t('viewer.filter')}>
                <Dropdown
                  value={t(`viewer.filters.${filter}`)}
                  selectedOptions={[filter]}
                  onOptionSelect={(_, data) => {
                    setFilter(data.optionValue === 'on' ? 'on' : data.optionValue === 'off' ? 'off' : 'all');
                  }}
                >
                  <Option value="all">{t('viewer.filters.all')}</Option>
                  <Option value="on">{t('viewer.filters.on')}</Option>
                  <Option value="off">{t('viewer.filters.off')}</Option>
                </Dropdown>
              </Field>
              <Button
                onClick={() => {
                  setEditing('new');
                }}
              >
                {t('viewer.add')}
              </Button>
            </div>
            {chunks.isPending ? <Spinner label={t('loading')} /> : null}
            {chunks.error ? <ErrorState title={t('chunks.failed')} error={chunks.error} /> : null}
            {chunks.data && shown.length === 0 ? (
              <EmptyState title={t('chunks.empty')}>{t('chunks.emptyNext')}</EmptyState>
            ) : null}
            {batch.error ? <Text role="alert">{messageOf(batch.error)}</Text> : null}
            {shown.map((chunk) => (
              <article
                key={chunk.id}
                className={mergeClasses(
                  styles.chunk,
                  chunk.id === selected && styles.chosen,
                  !chunk.available && styles.off,
                )}
                aria-label={t('viewer.chunk', { number: count(chunk.ordinal) + 1 })}
                aria-current={chunk.id === selected ? 'true' : undefined}
              >
                <div className={styles.row}>
                  <Button
                    appearance="transparent"
                    onClick={() => {
                      choose(chunk);
                    }}
                  >
                    {t('viewer.chunk', { number: count(chunk.ordinal) + 1 })}
                  </Button>
                  {chunk.manual ? <Badge color="warning">{t('viewer.manual')}</Badge> : null}
                  {!chunk.available ? <Badge color="subtle">{t('viewer.disabled')}</Badge> : null}
                </div>
                <Text className={styles.text}>{chunk.text}</Text>
                {(chunk.keywords ?? []).length > 0 ? (
                  <Text size={200}>{t('viewer.keywordsList', { keywords: (chunk.keywords ?? []).join(', ') })}</Text>
                ) : null}
                <div className={styles.row}>
                  <Switch
                    label={t('viewer.available')}
                    checked={chunk.available}
                    onChange={(_, data) => {
                      batch.mutate({ action: data.checked ? 'enable' : 'disable', chunkIds: [chunk.id] });
                    }}
                  />
                  <Button
                    onClick={() => {
                      setEditing(chunk);
                    }}
                  >
                    {t('viewer.edit')}
                  </Button>
                  <Button
                    onClick={() => {
                      setDeleting(chunk);
                    }}
                  >
                    {t('viewer.delete')}
                  </Button>
                </div>
              </article>
            ))}
          </section>
        </div>
      )}
      {editing ? (
        <ChunkDialog
          dataset={datasetId}
          document={documentId}
          chunk={editing === 'new' ? undefined : editing}
          onClose={() => {
            setEditing(undefined);
          }}
        />
      ) : null}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('viewer.deleteTitle')}
        message={t('viewer.deleteMessage')}
        confirmLabel={t('viewer.delete')}
        onConfirm={() => {
          if (deleting) batch.mutate({ action: 'delete', chunkIds: [deleting.id] });
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
      <ConfirmDialog
        open={reparsing}
        title={t('viewer.reparseTitle')}
        message={editedCount > 0 ? t('viewer.reparseWarning', { count: editedCount }) : t('viewer.reparseNoEdits')}
        confirmLabel={t('viewer.reparse')}
        onConfirm={() => {
          parse.mutate([documentId]);
          setReparsing(false);
        }}
        onCancel={() => {
          setReparsing(false);
        }}
      />
    </main>
  );
}

const list = (text: string) =>
  text
    .split('\n')
    .map((item) => item.trim())
    .filter((item) => item.length > 0);

interface ChunkDialogProps {
  readonly dataset: string;
  readonly document: string;
  readonly chunk: ChunkView | undefined;
  readonly onClose: () => void;
}

/** The dialog that edits a chunk, or adds one: its text, and its keywords, questions and tags, one a line. */
function ChunkDialog({ dataset, document, chunk, onClose }: ChunkDialogProps) {
  const { t } = useTranslation('datasets');
  const update = useUpdateChunk(dataset, document);
  const add = useAddChunk(dataset, document);
  const [text, setText] = useState(chunk?.text ?? '');
  const [keywords, setKeywords] = useState((chunk?.keywords ?? []).join('\n'));
  const [questions, setQuestions] = useState((chunk?.questions ?? []).join('\n'));
  const [tags, setTags] = useState((chunk?.tags ?? []).join('\n'));
  const error = update.error ?? add.error;
  const blank = text.trim().length === 0;

  const save = () => {
    const change = { text, keywords: list(keywords), questions: list(questions), tags: list(tags) };
    if (chunk) {
      update.mutate({ chunk: chunk.id, change }, { onSuccess: onClose });
    } else {
      add.mutate(change, { onSuccess: onClose });
    }
  };

  return (
    <Dialog
      open
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{chunk ? t('viewer.editTitle') : t('viewer.addTitle')}</DialogTitle>
          <DialogContent>
            <Field
              label={t('chunks.text')}
              required
              {...(blank ? { validationMessage: t('viewer.textRequired') } : {})}
            >
              <Textarea
                value={text}
                resize="vertical"
                rows={8}
                onChange={(_, data) => {
                  setText(data.value);
                }}
              />
            </Field>
            <Field label={t('viewer.keywords')} hint={t('viewer.oneALine')}>
              <Textarea
                value={keywords}
                onChange={(_, data) => {
                  setKeywords(data.value);
                }}
              />
            </Field>
            <Field label={t('viewer.questions')} hint={t('viewer.oneALine')}>
              <Textarea
                value={questions}
                onChange={(_, data) => {
                  setQuestions(data.value);
                }}
              />
            </Field>
            <Field label={t('viewer.tags')} hint={t('viewer.oneALine')}>
              <Textarea
                value={tags}
                onChange={(_, data) => {
                  setTags(data.value);
                }}
              />
            </Field>
            {error ? <Text role="alert">{messageOf(error)}</Text> : null}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>{t('viewer.cancel')}</Button>
            <Button appearance="primary" disabled={blank || update.isPending || add.isPending} onClick={save}>
              {t('viewer.save')}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
