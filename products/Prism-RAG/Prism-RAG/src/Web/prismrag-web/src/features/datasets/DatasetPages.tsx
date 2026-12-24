import {
  Button,
  Card,
  CardHeader,
  Checkbox,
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
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';

import {
  count,
  datasetKeys,
  useCancelIngestion,
  useCreateDataset,
  useDataset,
  useDatasets,
  useDocumentBatch,
  useDocuments,
  useIngestionRun,
  useIngestionRuns,
  useParseDocuments,
  useUploadDocuments,
  type Dataset,
  type DatasetDocument,
  type IngestionRun,
  type UploadProgress,
} from '@/api/datasets';
import { useSessionStore } from '@/api/client';
import { fieldErrors, messageOf } from '@/api/hooks';
import { useDefaultModels, useUsableModels } from '@/api/models';
import { ConfirmDialog, DataGrid, EmptyState, ErrorState, ModelSelector } from '@/components';
import { EventStreamSubscription, ProgressCell, UploadDropZone } from '@/components/ingestion';
import { currentFormat } from '@/i18n/format';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  cards: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(260px, 1fr))',
    gap: tokens.spacingHorizontalL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '520px' },
  error: { color: tokens.colorPaletteRedForeground1 },
  messages: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  chunk: { whiteSpace: 'pre-wrap' },
});

/** The datasets of the workspace as cards with their counts, and the dialog that creates one (FR-DS-001, 008). */
export function DatasetListPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const datasets = useDatasets();
  const [creating, setCreating] = useState(false);

  return (
    <main className={styles.page}>
      <div className={styles.row}>
        <Title2 as="h1">{t('list.title')}</Title2>
        <Button
          appearance="primary"
          onClick={() => {
            setCreating(true);
          }}
        >
          {t('list.create')}
        </Button>
      </div>
      {datasets.isPending ? <Spinner label={t('loading')} /> : null}
      {datasets.error ? <ErrorState title={t('list.failed')} error={datasets.error} /> : null}
      {datasets.data?.length === 0 ? <EmptyState title={t('list.empty')}>{t('list.emptyNext')}</EmptyState> : null}
      <div className={styles.cards}>
        {datasets.data?.map((dataset) => (
          <DatasetCard key={dataset.id} dataset={dataset} />
        ))}
      </div>
      <CreateDatasetDialog
        open={creating}
        onClose={() => {
          setCreating(false);
        }}
      />
    </main>
  );
}

function DatasetCard({ dataset }: { readonly dataset: Dataset }) {
  const { t } = useTranslation('datasets');
  return (
    <Card>
      <CardHeader
        header={
          <Link to={`/datasets/${dataset.id}`}>
            <Title3 as="h2">{dataset.name}</Title3>
          </Link>
        }
        description={dataset.description ?? ''}
      />
      <Text>
        {t('list.counts', { documents: count(dataset.stats.documents), chunks: count(dataset.stats.chunks) })}
      </Text>
    </Card>
  );
}

const templates = ['general', 'one'] as const;

/** Creates a dataset: its name, language, embedding model and template (FR-DS-001). */
export function CreateDatasetDialog({ open, onClose }: { readonly open: boolean; readonly onClose: () => void }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const navigate = useNavigate();
  const create = useCreateDataset();
  const models = useUsableModels();
  const defaults = useDefaultModels();
  const [name, setName] = useState('');
  const [language, setLanguage] = useState('en');
  const [model, setModel] = useState<string | null>(null);
  const [template, setTemplate] = useState<string>('general');
  const errors = fieldErrors(create.error);
  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    create.mutate(
      { name, language, template, ...(model ? { embeddingModel: model } : {}) },
      {
        onSuccess: (created) => {
          onClose();
          if (created) void navigate(`/datasets/${created.id}`);
        },
      },
    );
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <form onSubmit={submit}>
          <DialogBody>
            <DialogTitle>{t('create.title')}</DialogTitle>
            <DialogContent className={styles.form}>
              <Field label={t('create.name')} required {...(errors.name ? { validationMessage: errors.name } : {})}>
                <Input
                  value={name}
                  onChange={(_, data) => {
                    setName(data.value);
                  }}
                />
              </Field>
              <Field label={t('create.language')} hint={t('create.languageHint')}>
                <Input
                  value={language}
                  onChange={(_, data) => {
                    setLanguage(data.value);
                  }}
                />
              </Field>
              <ModelSelector
                label={t('create.embeddingModel')}
                capability="embedding"
                models={models.data ?? []}
                value={model}
                defaultModel={defaults.data?.find((entry) => entry.capability === 'embedding')?.model ?? null}
                {...(errors.embeddingModel ? { error: errors.embeddingModel } : {})}
                onChange={setModel}
              />
              <Field label={t('create.template')}>
                <Dropdown
                  value={t(`template.${template}`, { defaultValue: template })}
                  selectedOptions={[template]}
                  onOptionSelect={(_, data) => {
                    setTemplate(data.optionValue ?? 'general');
                  }}
                >
                  {templates.map((option) => (
                    <Option key={option} value={option}>
                      {t(`template.${option}`)}
                    </Option>
                  ))}
                </Dropdown>
              </Field>
              {create.error && Object.keys(errors).length === 0 ? (
                <Text className={styles.error}>{messageOf(create.error)}</Text>
              ) : null}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={onClose}>
                {t('cancel')}
              </Button>
              <Button appearance="primary" type="submit" disabled={create.isPending}>
                {t('create.submit')}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

/** The links between the pages of a dataset. */
export function DatasetNavigation({ dataset }: { readonly dataset: string }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  return (
    <nav className={styles.row} aria-label={t('nav.label')}>
      <Link to={`/datasets/${dataset}`}>{t('nav.documents')}</Link>
      <Link to={`/datasets/${dataset}/log`}>{t('nav.log')}</Link>
      <Link to={`/datasets/${dataset}/test`}>{t('nav.retrieval')}</Link>
      <Link to={`/datasets/${dataset}/metadata`}>{t('nav.metadata')}</Link>
      <Link to={`/datasets/${dataset}/artifacts`}>{t('nav.artifacts')}</Link>
      <Link to={`/datasets/${dataset}/settings`}>{t('nav.settings')}</Link>
    </nav>
  );
}

type BulkAction = 'parse' | 'cancel' | 'enable' | 'disable' | 'delete';

/** The states in which a document's run has ended. */
const finished: readonly string[] = ['succeeded', 'failed', 'cancelled'];

/** How often the list is read again while a document's run has not ended, in case the stream missed its end. */
export const rereadIntervalMs = 3000;

/**
 * Whether an event of a document's run is newer than the one the page knows: a later version of the same run, or a run
 * created later. The stream can deliver an older event after a newer one, which must not take the row back.
 */
function isNewer(run: IngestionRun, known: IngestionRun | undefined): boolean {
  if (!known) return true;
  if (run.id === known.id) return count(run.version) >= count(known.version);
  return Date.parse(run.createdAt) >= Date.parse(known.createdAt);
}

/** The run to show for a document: the stream's, unless the list was read after it and says the document finished. */
function shownRun(document: DatasetDocument, run: IngestionRun | undefined): IngestionRun | undefined {
  if (!run) return undefined;
  const told = Date.parse(run.finishedAt ?? run.startedAt ?? run.createdAt);
  const stale =
    !finished.includes(run.status) && finished.includes(document.status) && Date.parse(document.updatedAt) > told;
  return stale ? undefined : run;
}

/** Reads the documents again every few seconds while one of them has not finished, as a net under the stream. */
function useRereadWhileUnfinished(dataset: string, unfinished: boolean) {
  const queryClient = useQueryClient();
  const workspace = useSessionStore((state) => state.workspace);
  useEffect(() => {
    if (!unfinished) return undefined;
    const timer = setInterval(() => {
      void queryClient.invalidateQueries({ queryKey: datasetKeys.documents(workspace, dataset) });
    }, rereadIntervalMs);
    return () => {
      clearInterval(timer);
    };
  }, [dataset, workspace, unfinished, queryClient]);
}

/**
 * The documents of a dataset (FR-ING-001…004): their state, progress, stage and counts, kept current by the progress
 * stream; uploading several files at once; and parse, cancel, enable, disable and delete for the selected documents.
 * Cancelling and deleting ask first.
 */
export function DocumentsPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '' } = useParams();
  const dataset = useDataset(datasetId);
  const documents = useDocuments(datasetId);
  const upload = useUploadDocuments(datasetId);
  const parse = useParseDocuments(datasetId);
  const cancel = useCancelIngestion(datasetId);
  const batch = useDocumentBatch(datasetId);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [runs, setRuns] = useState<Readonly<Record<string, IngestionRun>>>({});
  const [progress, setProgress] = useState<readonly UploadProgress[]>([]);
  const [uploading, setUploading] = useState(false);
  const [confirming, setConfirming] = useState<'cancel' | 'delete' | null>(null);
  const onRun = useCallback((run: IngestionRun) => {
    setRuns((known) => (isNewer(run, known[run.documentId]) ? { ...known, [run.documentId]: run } : known));
  }, []);
  const shown = (document: DatasetDocument) => shownRun(document, runs[document.id]);
  const unfinished = (documents.data ?? []).some(
    (document) => !finished.includes(shown(document)?.status ?? document.status),
  );
  useRereadWhileUnfinished(datasetId, unfinished);
  const ids = [...selected];
  const failure = parse.error ?? cancel.error ?? batch.error;

  const act = (action: BulkAction) => {
    const done = {
      onSuccess: () => {
        setSelected(new Set());
        setConfirming(null);
      },
    };
    if (action === 'parse') parse.mutate(ids, done);
    else if (action === 'cancel') cancel.mutate(ids, done);
    else batch.mutate({ action, documentIds: ids }, done);
  };

  const toggle = (id: string, on: boolean) => {
    setSelected((current) => {
      const next = new Set(current);
      if (on) next.add(id);
      else next.delete(id);
      return next;
    });
  };

  return (
    <main className={styles.page}>
      <EventStreamSubscription dataset={datasetId} onRun={onRun} />
      <Title2 as="h1">{dataset.data?.dataset.name ?? t('documents.title')}</Title2>
      <DatasetNavigation dataset={datasetId} />
      <UploadDropZone
        busy={uploading}
        progress={progress}
        onFiles={(files) => {
          setUploading(true);
          void upload(files, true, setProgress).finally(() => {
            setUploading(false);
          });
        }}
      />
      <div className={styles.row} role="toolbar" aria-label={t('documents.actions')}>
        <Button
          disabled={ids.length === 0}
          onClick={() => {
            act('parse');
          }}
        >
          {t('documents.parse')}
        </Button>
        <Button
          disabled={ids.length === 0}
          onClick={() => {
            setConfirming('cancel');
          }}
        >
          {t('documents.cancel')}
        </Button>
        <Button
          disabled={ids.length === 0}
          onClick={() => {
            act('enable');
          }}
        >
          {t('documents.enable')}
        </Button>
        <Button
          disabled={ids.length === 0}
          onClick={() => {
            act('disable');
          }}
        >
          {t('documents.disable')}
        </Button>
        <Button
          disabled={ids.length === 0}
          onClick={() => {
            setConfirming('delete');
          }}
        >
          {t('documents.delete')}
        </Button>
      </div>
      {failure ? <ErrorState title={t('documents.actionFailed')} error={failure} /> : null}
      {documents.isPending ? <Spinner label={t('loading')} /> : null}
      {documents.error ? <ErrorState title={t('documents.failed')} error={documents.error} /> : null}
      {documents.data?.length === 0 ? <EmptyState title={t('documents.empty')} /> : null}
      {documents.data && documents.data.length > 0 ? (
        <DataGrid<DatasetDocument>
          label={t('documents.title')}
          items={documents.data}
          rowKey={(document) => document.id}
          columns={[
            {
              key: 'select',
              header: t('documents.select'),
              render: (document) => (
                <Checkbox
                  aria-label={t('documents.selectOne', { name: document.name })}
                  checked={selected.has(document.id)}
                  onChange={(_, data) => {
                    toggle(document.id, data.checked === true);
                  }}
                />
              ),
            },
            {
              key: 'name',
              header: t('documents.name'),
              render: (document) => (
                <Link to={`/datasets/${datasetId}/documents/${document.id}/chunks`}>{document.name}</Link>
              ),
            },
            {
              key: 'status',
              header: t('documents.status'),
              // The stream may tell of a run before the list was read again: its state is the newer, unless the list
              // was read after it and says the document finished.
              render: (document) => {
                const run = shown(document);
                return <ProgressCell status={run?.status ?? document.status} run={run} />;
              },
            },
            { key: 'chunks', header: t('documents.chunks'), render: (document) => count(document.stats.chunks) },
            {
              key: 'enabled',
              header: t('documents.enabled'),
              render: (document) => (document.enabled ? t('yes') : t('no')),
            },
            {
              // Who may read the document at its source (FR-CON-011): open to every reader of the dataset, or restricted.
              key: 'access',
              header: t('documents.access'),
              render: (document) =>
                document.access ? (
                  <span title={document.access.source.join(', ')}>
                    {t('documents.restricted', {
                      principals: document.access.principals,
                      unmapped: document.access.unmapped,
                    })}
                  </span>
                ) : (
                  t('documents.open')
                ),
            },
          ]}
        />
      ) : null}
      <ConfirmDialog
        open={confirming !== null}
        title={confirming === 'delete' ? t('documents.deleteTitle') : t('documents.cancelTitle')}
        message={
          confirming === 'delete'
            ? t('documents.deleteMessage', { count: ids.length })
            : t('documents.cancelMessage', { count: ids.length })
        }
        confirmLabel={confirming === 'delete' ? t('documents.delete') : t('documents.cancel')}
        busy={cancel.isPending || batch.isPending}
        onConfirm={() => {
          if (confirming) act(confirming);
        }}
        onCancel={() => {
          setConfirming(null);
        }}
      />
    </main>
  );
}

const runStatuses = ['queued', 'running', 'succeeded', 'failed', 'cancelled'] as const;

/** The ingestion log of a dataset (FR-ING-010): its runs, filtered by state, and a run's stages and messages. */
export function IngestionLogPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '' } = useParams();
  const [status, setStatus] = useState<string | undefined>(undefined);
  const [open, setOpen] = useState<string | undefined>(undefined);
  const runs = useIngestionRuns(datasetId, status);

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('log.title')}</Title2>
      <DatasetNavigation dataset={datasetId} />
      <Field label={t('log.filter')}>
        <Dropdown
          value={status ? t(`status.${status}`, { defaultValue: status }) : t('log.all')}
          selectedOptions={[status ?? '']}
          onOptionSelect={(_, data) => {
            setStatus(data.optionValue === '' ? undefined : data.optionValue);
          }}
        >
          <Option value="">{t('log.all')}</Option>
          {runStatuses.map((option) => (
            <Option key={option} value={option}>
              {t(`status.${option}`)}
            </Option>
          ))}
        </Dropdown>
      </Field>
      {runs.isPending ? <Spinner label={t('loading')} /> : null}
      {runs.error ? <ErrorState title={t('log.failed')} error={runs.error} /> : null}
      {runs.data?.length === 0 ? <EmptyState title={t('log.empty')}>{t('log.emptyNext')}</EmptyState> : null}
      {runs.data && runs.data.length > 0 ? (
        <DataGrid<IngestionRun>
          label={t('log.title')}
          items={runs.data}
          rowKey={(run) => run.id}
          columns={[
            { key: 'created', header: t('log.created'), render: (run) => currentFormat().dateTime(run.createdAt) },
            {
              key: 'status',
              header: t('documents.status'),
              render: (run) => t(`status.${run.status}`, { defaultValue: run.status }),
            },
            {
              key: 'stage',
              header: t('log.stage'),
              render: (run) => (run.stage ? t(`stage.${run.stage}`, { defaultValue: run.stage }) : ''),
            },
            { key: 'error', header: t('log.error'), render: (run) => run.error ?? '' },
            {
              key: 'detail',
              header: t('log.detail'),
              render: (run) => (
                <Button
                  onClick={() => {
                    setOpen(run.id);
                  }}
                >
                  {t('log.open')}
                </Button>
              ),
            },
          ]}
        />
      ) : null}
      {open ? <RunDetail run={open} /> : null}
    </main>
  );
}

function RunDetail({ run }: { readonly run: string }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const detail = useIngestionRun(run);
  if (!detail.data) {
    return detail.error ? (
      <ErrorState title={t('log.failed')} error={detail.error} />
    ) : (
      <Spinner label={t('loading')} />
    );
  }

  return (
    <section aria-label={t('log.detailOf')}>
      <Title3 as="h2">{t('log.detailOf')}</Title3>
      <DataGrid
        label={t('log.stages')}
        items={detail.data.stages}
        rowKey={(stage) => `${stage.stage}-${stage.startedAt}`}
        columns={[
          {
            key: 'stage',
            header: t('log.stage'),
            render: (stage) => t(`stage.${stage.stage}`, { defaultValue: stage.stage }),
          },
          { key: 'status', header: t('documents.status'), render: (stage) => stage.status },
          {
            key: 'duration',
            header: t('log.duration'),
            render: (stage) => (stage.durationMs === null ? '' : `${String(count(stage.durationMs))} ms`),
          },
          { key: 'error', header: t('log.error'), render: (stage) => stage.error ?? '' },
        ]}
      />
      <ul className={styles.messages} aria-label={t('log.messages')}>
        {detail.data.messages.map((message) => (
          <li key={`${message.at}-${message.text}`}>
            <Text>{`${currentFormat().time(message.at)} ${message.text}`}</Text>
          </li>
        ))}
      </ul>
    </section>
  );
}
