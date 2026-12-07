import {
  Button,
  Checkbox,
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
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ApiError, type components } from '@prismrag/client';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useDatasetEdits } from '@/api/chunks';
import { api, useSessionStore } from '@/api/client';
import { count, useDataset, useDocuments, useParseDocuments, useUpdateDataset, type Dataset } from '@/api/datasets';
import { fieldErrors, messageOf, useApiQuery } from '@/api/hooks';
import { useUsableModels } from '@/api/models';
import { ConfirmDialog, EmptyState, ErrorState, ModelSelector } from '@/components';
import { ResourceGrantsSection } from '@/components/ResourceGrantsSection';

import { DatasetDataSourcesSection } from './DatasetDataSourcesSection';
import { DatasetNavigation } from './DatasetPages';

type Schemas = components['schemas'];
type Template = Schemas['TemplateCatalogItem'];

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 520px) minmax(240px, 1fr)',
    gap: tokens.spacingHorizontalXXL,
  },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  help: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  error: { color: tokens.colorPaletteRedForeground1 },
});

/** The built-in templates (FR-CHUNK-010), in the order the selector lists them. */
export const templates = [
  'general',
  'qa',
  'table',
  'manual',
  'paper',
  'book',
  'laws',
  'presentation',
  'picture',
  'one',
  'audio',
  'email',
] as const;

/** The roles of a Table template's columns (FR-CHUNK-012). */
export const columnRoles = ['auto', 'indexing', 'metadata', 'both'] as const;

const metadataTypes = ['text', 'number', 'date', 'boolean', 'list'] as const;
const embeddable = ['text', 'questions', 'summary'] as const;
const builtIns = ['file_name', 'update_time'] as const;

/** The editor's state of a dataset's settings: what the person types, as text, before it becomes a request. */
export interface SettingsInputs {
  readonly name: string;
  readonly description: string;
  readonly language: string;
  readonly template: string;
  readonly pageRanges: string;
  readonly ocr: boolean;
  readonly vision: boolean;
  readonly visionModel: string;
  readonly visionTables: boolean;
  readonly parserId: string;
  readonly chunkSize: string;
  readonly overlap: string;
  readonly delimiters: string;
  readonly childDelimiters: string;
  readonly roles: readonly (readonly [string, string])[];
  readonly keywords: string;
  readonly questions: string;
  readonly summary: boolean;
  readonly required: boolean;
  readonly builtIn: readonly string[];
  readonly fields: readonly { readonly name: string; readonly type: string; readonly description: string }[];
  readonly filenameWeight: string;
  readonly embedded: readonly string[];
}

/** The inputs of a dataset's settings. */
export function inputsOf(dataset: Dataset): SettingsInputs {
  const mode = dataset.parsingMode;
  const enrichment = mode.enrichment;
  return {
    name: dataset.name,
    description: dataset.description ?? '',
    language: dataset.language,
    template: mode.template,
    pageRanges: mode.parser.pageRanges ?? '',
    ocr: mode.parser.ocr ?? true,
    vision: mode.parser.vision?.enabled ?? false,
    visionModel: mode.parser.vision?.model ?? '',
    visionTables: mode.parser.vision?.tables ?? false,
    parserId: mode.parser.parserId ?? '',
    chunkSize: String(count(mode.chunker.chunkSize)),
    overlap: String(count(mode.chunker.overlapPercent)),
    delimiters: mode.chunker.delimiters.join(' '),
    childDelimiters: mode.chunker.childDelimiters ?? '',
    roles: Object.entries(mode.chunker.columnRoles ?? {}),
    keywords: String(count(enrichment?.keywords)),
    questions: String(count(enrichment?.questions)),
    summary: enrichment?.summary ?? false,
    required: enrichment?.required ?? false,
    builtIn: enrichment?.builtInMetadata ?? [],
    fields: (enrichment?.metadataFields ?? []).map((field) => ({
      name: field.name,
      type: field.type,
      description: field.description ?? '',
    })),
    filenameWeight: String(mode.indexer.filenameWeight),
    embedded: mode.indexer.embeddedFields,
  };
}

/** The problems of the inputs, by field, as keys of their messages. */
export function problemsOf(inputs: SettingsInputs): Partial<Record<string, string>> {
  const found: Partial<Record<string, string>> = {};
  const whole = (text: string, low: number, high: number) => {
    const value = Number(text);
    return Number.isInteger(value) && value >= low && value <= high;
  };
  if (!whole(inputs.chunkSize, 64, 8192)) found.chunkSize = 'settings.chunkSizeRange';
  if (!whole(inputs.overlap, 0, 50)) found.overlapPercent = 'settings.overlapRange';
  if (!whole(inputs.keywords, 0, 30)) found.keywords = 'settings.keywordsRange';
  if (!whole(inputs.questions, 0, 10)) found.questions = 'settings.questionsRange';
  const weight = Number(inputs.filenameWeight);
  if (Number.isNaN(weight) || weight < 0 || weight > 1) found.filenameWeight = 'settings.weightRange';
  if (inputs.embedded.length === 0) found.embedded = 'settings.embeddedRequired';
  if (
    inputs.pageRanges.trim().length > 0 &&
    !/^\s*\d+(\s*-\s*\d+)?(\s*,\s*\d+(\s*-\s*\d+)?)*\s*$/u.test(inputs.pageRanges)
  )
    found.pageRanges = 'settings.pageRangesFormat';
  // Without OCR a scanned page has no text unless a vision model describes it.
  if (!inputs.ocr && !inputs.vision) found.ocr = 'settings.ocrNeedsVision';
  if (inputs.fields.some((field) => !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/u.test(field.name)))
    found.fields = 'settings.fieldNames';
  return found;
}

/** The change of the dataset the inputs give; the embedding model only while it may change. */
export function changeOf(
  inputs: SettingsInputs,
  model: string | null,
  modelMayChange: boolean,
): Schemas['UpdateDatasetRequest'] {
  return {
    name: inputs.name,
    description: inputs.description,
    language: inputs.language,
    template: inputs.template,
    ...(modelMayChange && model ? { embeddingModel: model } : {}),
    parser: {
      pageRanges: inputs.pageRanges.trim() || null,
      ocr: inputs.ocr,
      vision: {
        enabled: inputs.vision,
        model: inputs.visionModel.trim() || null,
        prompt: null,
        tables: inputs.visionTables,
      },
      parserId: inputs.parserId.trim() || null,
      speechModel: null,
    },
    chunker: {
      chunkSize: Number(inputs.chunkSize),
      overlapPercent: Number(inputs.overlap),
      delimiters: inputs.delimiters.split(' ').filter((delimiter) => delimiter.length > 0),
      childDelimiters: inputs.childDelimiters.length > 0 ? inputs.childDelimiters : null,
      columnRoles:
        inputs.roles.length > 0
          ? Object.fromEntries(inputs.roles.filter(([column]) => column.trim().length > 0))
          : null,
    },
    indexer: { filenameWeight: Number(inputs.filenameWeight), embeddedFields: [...inputs.embedded] },
    enrichment: {
      keywords: Number(inputs.keywords),
      questions: Number(inputs.questions),
      summary: inputs.summary,
      required: inputs.required,
      builtInMetadata: [...inputs.builtIn],
      metadataFields: inputs.fields.map((field) => ({
        name: field.name,
        type: field.type,
        description: field.description || null,
        values: null,
      })),
    },
  };
}

function useTemplates() {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<Template[]>(
    ['catalog', 'templates', workspace ?? 'personal'],
    async () => (await api.GET('/api/v1/catalog/templates')).data ?? [],
  );
}

/**
 * The settings of a dataset (FR-DS-002…008, 012): its name and template, with the template's help beside them; the
 * parser (page ranges, OCR, vision enhancement, the parser to use); the chunker (size, overlap, delimiters, child
 * delimiters, and the Table template's column roles); the extractor (keywords, questions, summaries and the metadata it
 * generates); and the indexer (the fields embedded and the weight of the file name). The embedding model changes freely
 * while the dataset has no chunks. Applying the settings to the existing documents parses them again, after saying how
 * many manual chunk changes that drops.
 */
export function DatasetSettingsPage() {
  const { t } = useTranslation('datasets');
  const { datasetId = '' } = useParams();
  const loaded = useDataset(datasetId);
  if (loaded.error) {
    return <ErrorState title={t('settings.failed')} error={loaded.error} />;
  }

  if (!loaded.data) {
    return <Spinner label={t('loading')} />;
  }

  // Keyed by the dataset, not its version: a save gives the dataset a new version, and the form keeps its tab and says it saved.
  return <SettingsForm key={loaded.data.dataset.id} dataset={loaded.data.dataset} etag={loaded.data.etag} />;
}

type TabName = 'general' | 'parser' | 'chunker' | 'extractor' | 'indexer';

function SettingsForm({ dataset, etag }: { readonly dataset: Dataset; readonly etag: string }) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const update = useUpdateDataset(dataset.id);
  const models = useUsableModels();
  const catalogue = useTemplates();
  const edits = useDatasetEdits(dataset.id);
  const documents = useDocuments(dataset.id);
  const parse = useParseDocuments(dataset.id);
  const [inputs, setInputs] = useState(() => inputsOf(dataset));
  const [model, setModel] = useState<string | null>(dataset.embeddingModel);
  const [tab, setTab] = useState<TabName>('general');
  const [local, setLocal] = useState<Partial<Record<string, string>>>({});
  const [applying, setApplying] = useState(false);
  const hasChunks = count(dataset.stats.chunks) > 0;
  const conflict = update.error instanceof ApiError && update.error.status === 412;
  const errors: Partial<Record<string, string>> = { ...fieldErrors(update.error), ...local };
  const change = (patch: Partial<SettingsInputs>) => {
    setInputs((current) => ({ ...current, ...patch }));
  };
  const message = (name: string) => (errors[name] ? { validationMessage: errors[name] } : {});
  const template = catalogue.data?.find((item) => item.id === inputs.template);

  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    const found = problemsOf(inputs);
    setLocal(Object.fromEntries(Object.entries(found).map(([name, key]) => [name, t(key as never)])));
    if (Object.keys(found).length > 0) return;
    update.mutate({ etag, change: changeOf(inputs, model, !hasChunks) });
  };

  const editedChunks = count(edits.data?.total);

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('settings.title', { name: dataset.name })}</Title2>
      <DatasetNavigation dataset={dataset.id} />
      {update.isSuccess ? <EmptyState title={t('settings.saved')} /> : null}
      {conflict ? <ErrorState title={t('settings.conflictTitle')} message={t('settings.conflict')} /> : null}
      <TabList
        selectedValue={tab}
        onTabSelect={(_, data) => {
          setTab(data.value as TabName);
        }}
      >
        <Tab value="general">{t('settings.tabs.general')}</Tab>
        <Tab value="parser">{t('settings.tabs.parser')}</Tab>
        <Tab value="chunker">{t('settings.tabs.chunker')}</Tab>
        <Tab value="extractor">{t('settings.tabs.extractor')}</Tab>
        <Tab value="indexer">{t('settings.tabs.indexer')}</Tab>
      </TabList>
      <div className={styles.layout}>
        <form className={styles.form} onSubmit={submit} aria-label={t('settings.formLabel')}>
          {tab === 'general' ? (
            <>
              <Field label={t('create.name')} required {...message('name')}>
                <Input
                  value={inputs.name}
                  onChange={(_, data) => {
                    change({ name: data.value });
                  }}
                />
              </Field>
              <Field label={t('settings.description')}>
                <Input
                  value={inputs.description}
                  onChange={(_, data) => {
                    change({ description: data.value });
                  }}
                />
              </Field>
              <Field label={t('create.language')}>
                <Input
                  value={inputs.language}
                  onChange={(_, data) => {
                    change({ language: data.value });
                  }}
                />
              </Field>
              <ModelSelector
                label={t('create.embeddingModel')}
                capability="embedding"
                models={models.data ?? []}
                value={model}
                disabled={hasChunks}
                onChange={setModel}
              />
              {hasChunks ? <Text>{t('settings.modelLocked')}</Text> : null}
              <Field label={t('create.template')}>
                <Dropdown
                  value={t(`template.${inputs.template}`, { defaultValue: template?.displayName ?? inputs.template })}
                  selectedOptions={[inputs.template]}
                  onOptionSelect={(_, data) => {
                    change({ template: data.optionValue ?? inputs.template });
                  }}
                >
                  {templates.map((option) => (
                    <Option key={option} value={option}>
                      {t(`template.${option}`)}
                    </Option>
                  ))}
                </Dropdown>
              </Field>
            </>
          ) : null}
          {tab === 'parser' ? (
            <>
              <Field label={t('settings.pageRanges')} hint={t('settings.pageRangesHint')} {...message('pageRanges')}>
                <Input
                  value={inputs.pageRanges}
                  onChange={(_, data) => {
                    change({ pageRanges: data.value });
                  }}
                />
              </Field>
              <Field {...message('ocr')}>
                <Switch
                  label={t('settings.ocr')}
                  checked={inputs.ocr}
                  onChange={(_, data) => {
                    change({ ocr: data.checked });
                  }}
                />
              </Field>
              <Switch
                label={t('settings.vision')}
                checked={inputs.vision}
                onChange={(_, data) => {
                  change({ vision: data.checked });
                }}
              />
              {inputs.vision ? (
                <>
                  <Field label={t('settings.visionModel')} hint={t('settings.modelHint')}>
                    <Input
                      value={inputs.visionModel}
                      onChange={(_, data) => {
                        change({ visionModel: data.value });
                      }}
                    />
                  </Field>
                  <Switch
                    label={t('settings.visionTables')}
                    checked={inputs.visionTables}
                    onChange={(_, data) => {
                      change({ visionTables: data.checked });
                    }}
                  />
                </>
              ) : null}
              <Field label={t('settings.parserId')} hint={t('settings.parserIdHint')}>
                <Input
                  value={inputs.parserId}
                  onChange={(_, data) => {
                    change({ parserId: data.value });
                  }}
                />
              </Field>
            </>
          ) : null}
          {tab === 'chunker' ? (
            <>
              <Field label={t('settings.chunkSize')} {...message('chunkSize')}>
                <Input
                  type="number"
                  value={inputs.chunkSize}
                  onChange={(_, data) => {
                    change({ chunkSize: data.value });
                  }}
                />
              </Field>
              <Field label={t('settings.overlap')} {...message('overlapPercent')}>
                <Input
                  type="number"
                  value={inputs.overlap}
                  onChange={(_, data) => {
                    change({ overlap: data.value });
                  }}
                />
              </Field>
              <Field label={t('settings.delimiters')} hint={t('settings.delimitersHint')}>
                <Input
                  value={inputs.delimiters}
                  onChange={(_, data) => {
                    change({ delimiters: data.value });
                  }}
                />
              </Field>
              <Field label={t('settings.childDelimiters')} hint={t('settings.childDelimitersHint')}>
                <Input
                  value={inputs.childDelimiters}
                  onChange={(_, data) => {
                    change({ childDelimiters: data.value });
                  }}
                />
              </Field>
              {inputs.template === 'table' ? (
                <section aria-label={t('settings.columnRoles')} className={styles.form}>
                  <Title3 as="h2">{t('settings.columnRoles')}</Title3>
                  {inputs.roles.map(([column, role], index) => (
                    <div key={index} className={styles.row}>
                      <Field label={t('settings.column')}>
                        <Input
                          value={column}
                          onChange={(_, data) => {
                            change({
                              roles: inputs.roles.map((entry, at) => (at === index ? [data.value, entry[1]] : entry)),
                            });
                          }}
                        />
                      </Field>
                      <Field label={t('settings.role')}>
                        <Dropdown
                          value={t(`settings.roles.${role}`, { defaultValue: role })}
                          selectedOptions={[role]}
                          onOptionSelect={(_, data) => {
                            change({
                              roles: inputs.roles.map((entry, at) =>
                                at === index ? [entry[0], data.optionValue ?? 'auto'] : entry,
                              ),
                            });
                          }}
                        >
                          {columnRoles.map((option) => (
                            <Option key={option} value={option}>
                              {t(`settings.roles.${option}`)}
                            </Option>
                          ))}
                        </Dropdown>
                      </Field>
                      <Button
                        onClick={() => {
                          change({ roles: inputs.roles.filter((_, at) => at !== index) });
                        }}
                      >
                        {t('settings.removeColumn')}
                      </Button>
                    </div>
                  ))}
                  <Button
                    onClick={() => {
                      change({ roles: [...inputs.roles, ['', 'auto']] });
                    }}
                  >
                    {t('settings.addColumn')}
                  </Button>
                </section>
              ) : null}
            </>
          ) : null}
          {tab === 'extractor' ? (
            <>
              <Field label={t('settings.keywords')} {...message('keywords')}>
                <Input
                  type="number"
                  value={inputs.keywords}
                  onChange={(_, data) => {
                    change({ keywords: data.value });
                  }}
                />
              </Field>
              <Field label={t('settings.questions')} {...message('questions')}>
                <Input
                  type="number"
                  value={inputs.questions}
                  onChange={(_, data) => {
                    change({ questions: data.value });
                  }}
                />
              </Field>
              <Switch
                label={t('settings.summary')}
                checked={inputs.summary}
                onChange={(_, data) => {
                  change({ summary: data.checked });
                }}
              />
              <Switch
                label={t('settings.required')}
                checked={inputs.required}
                onChange={(_, data) => {
                  change({ required: data.checked });
                }}
              />
              <div role="group" aria-label={t('settings.builtIn')}>
                {builtIns.map((name) => (
                  <Checkbox
                    key={name}
                    label={t(`settings.builtInFields.${name}`)}
                    checked={inputs.builtIn.includes(name)}
                    onChange={(_, data) => {
                      change({
                        builtIn:
                          data.checked === true
                            ? [...inputs.builtIn, name]
                            : inputs.builtIn.filter((item) => item !== name),
                      });
                    }}
                  />
                ))}
              </div>
              <section aria-label={t('settings.metadataFields')} className={styles.form}>
                <Title3 as="h2">{t('settings.metadataFields')}</Title3>
                {errors.fields ? <Text className={styles.error}>{errors.fields}</Text> : null}
                {inputs.fields.map((field, index) => (
                  <div key={index} className={styles.row}>
                    <Field label={t('settings.fieldName')}>
                      <Input
                        value={field.name}
                        onChange={(_, data) => {
                          change({
                            fields: inputs.fields.map((entry, at) =>
                              at === index ? { ...entry, name: data.value } : entry,
                            ),
                          });
                        }}
                      />
                    </Field>
                    <Field label={t('settings.fieldType')}>
                      <Dropdown
                        value={t(`metadata.types.${field.type}`, { defaultValue: field.type })}
                        selectedOptions={[field.type]}
                        onOptionSelect={(_, data) => {
                          change({
                            fields: inputs.fields.map((entry, at) =>
                              at === index ? { ...entry, type: data.optionValue ?? 'text' } : entry,
                            ),
                          });
                        }}
                      >
                        {metadataTypes.map((type) => (
                          <Option key={type} value={type}>
                            {t(`metadata.types.${type}`)}
                          </Option>
                        ))}
                      </Dropdown>
                    </Field>
                    <Field label={t('settings.fieldDescription')}>
                      <Textarea
                        value={field.description}
                        onChange={(_, data) => {
                          change({
                            fields: inputs.fields.map((entry, at) =>
                              at === index ? { ...entry, description: data.value } : entry,
                            ),
                          });
                        }}
                      />
                    </Field>
                    <Button
                      onClick={() => {
                        change({ fields: inputs.fields.filter((_, at) => at !== index) });
                      }}
                    >
                      {t('settings.removeField')}
                    </Button>
                  </div>
                ))}
                <Button
                  onClick={() => {
                    change({ fields: [...inputs.fields, { name: '', type: 'text', description: '' }] });
                  }}
                >
                  {t('settings.addField')}
                </Button>
              </section>
            </>
          ) : null}
          {tab === 'indexer' ? (
            <>
              <div role="group" aria-label={t('settings.embedded')}>
                {embeddable.map((name) => (
                  <Checkbox
                    key={name}
                    label={t(`settings.embeddedFields.${name}`)}
                    checked={inputs.embedded.includes(name)}
                    onChange={(_, data) => {
                      change({
                        embedded:
                          data.checked === true
                            ? [...inputs.embedded, name]
                            : inputs.embedded.filter((item) => item !== name),
                      });
                    }}
                  />
                ))}
              </div>
              {errors.embedded ? <Text className={styles.error}>{errors.embedded}</Text> : null}
              <Field
                label={t('settings.filenameWeight')}
                hint={t('settings.filenameWeightHint')}
                {...message('filenameWeight')}
              >
                <Input
                  type="number"
                  value={inputs.filenameWeight}
                  onChange={(_, data) => {
                    change({ filenameWeight: data.value });
                  }}
                />
              </Field>
            </>
          ) : null}
          {Object.keys(local).length > 0 ? <Text className={styles.error}>{t('settings.checkTabs')}</Text> : null}
          {update.error && !conflict && Object.keys(errors).length === 0 ? (
            <Text className={styles.error}>{messageOf(update.error)}</Text>
          ) : null}
          <div className={styles.row}>
            <Button appearance="primary" type="submit" disabled={update.isPending}>
              {t('settings.save')}
            </Button>
            <Button
              disabled={(documents.data ?? []).length === 0}
              onClick={() => {
                setApplying(true);
              }}
            >
              {t('settings.apply')}
            </Button>
          </div>
          {parse.isSuccess ? <Text>{t('settings.applying', { count: (documents.data ?? []).length })}</Text> : null}
        </form>
        <aside className={styles.help} aria-label={t('settings.templateHelp')}>
          <Title3 as="h2">
            {t(`template.${inputs.template}`, { defaultValue: template?.displayName ?? inputs.template })}
          </Title3>
          {template ? (
            <>
              {/* The help of a built-in template is the client's, in the user's language; the server's is English. */}
              <Text>{t(`templateHelp.${template.id}.description`, { defaultValue: template.description })}</Text>
              <Text>{t('settings.formats', { formats: template.formats.join(', ') })}</Text>
              <Text>
                {t('settings.example', {
                  example: t(`templateHelp.${template.id}.example`, { defaultValue: template.example }),
                })}
              </Text>
            </>
          ) : null}
        </aside>
      </div>
      <ConfirmDialog
        open={applying}
        title={t('settings.applyTitle')}
        message={
          editedChunks > 0
            ? t('settings.applyWarning', {
                count: (documents.data ?? []).length,
                chunks: editedChunks,
                documents: count(edits.data?.documents),
              })
            : t('settings.applyMessage', { count: (documents.data ?? []).length })
        }
        confirmLabel={t('settings.apply')}
        onConfirm={() => {
          parse.mutate((documents.data ?? []).map((document) => document.id));
          setApplying(false);
        }}
        onCancel={() => {
          setApplying(false);
        }}
      />
      <DatasetDataSourcesSection datasetId={dataset.id} />
      <ResourceGrantsSection kind="datasets" id={dataset.id} />
    </main>
  );
}
