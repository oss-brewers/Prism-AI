import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Select,
  Spinner,
  Switch,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ApiError } from '@prismrag/client';
import { useQueryClient } from '@tanstack/react-query';
import { useId, useState, type ChangeEvent, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import {
  assistantKeys,
  avatarMaximumBytes,
  avatarTypes,
  useAssistant,
  useAgenticTemplate,
  useChangeAvatar,
  useSetAgenticTemplate,
  useUpdateAssistant,
  useWebSearchProviders,
  type Assistant,
  type AssistantRequest,
  type PromptVariable,
} from '@/api/assistants';
import { useSessionStore } from '@/api/client';
import { count, useDatasets, type Dataset } from '@/api/datasets';
import { fieldErrors, messageOf } from '@/api/hooks';
import { useDefaultModels, useUsableModels } from '@/api/models';
import {
  EmptyState,
  ErrorState,
  ModelSelector,
  RetrievalOptions,
  inputsOf,
  optionProblems,
  settingsOf,
} from '@/components';

import { AssistantAvatar } from './AssistantAvatar';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
    maxWidth: '760px',
  },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'end', flexWrap: 'wrap' },
  variable: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  error: { color: tokens.colorPaletteRedForeground1 },
  hidden: { display: 'none' },
  fieldset: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    padding: tokens.spacingHorizontalM,
    margin: 0,
  },
});

/** The generation presets and the values each stands for, as the API resolves them (design 06 §12). */
export const presets = {
  precise: { temperature: 0.2, topP: 0.75, presencePenalty: 0.5, frequencyPenalty: 0.5 },
  balanced: { temperature: 0.5, topP: 0.85, presencePenalty: 0.2, frequencyPenalty: 0.3 },
  creative: { temperature: 0.8, topP: 0.9, presencePenalty: 0.1, frequencyPenalty: 0.1 },
} as const;

export type Preset = keyof typeof presets | 'manual';

const presetNames: readonly Preset[] = ['precise', 'balanced', 'creative', 'manual'];

type GenerationField = 'temperature' | 'topP' | 'presencePenalty' | 'frequencyPenalty';

const generationFields: readonly { readonly name: GenerationField; readonly min: number; readonly max: number }[] = [
  { name: 'temperature', min: 0, max: 2 },
  { name: 'topP', min: 0, max: 1 },
  { name: 'presencePenalty', min: -2, max: 2 },
  { name: 'frequencyPenalty', min: -2, max: 2 },
];

type RetrievalField = 'similarityThreshold' | 'keywordWeight' | 'rerankCandidates' | 'topN';

/** The embedding models of the datasets chosen; more than one is refused (FR-CHAT-004). */
export function embeddingModelsOf(chosen: readonly string[], datasets: readonly Dataset[]): readonly string[] {
  const models = new Set<string>();
  for (const dataset of datasets) {
    if (chosen.includes(dataset.id) && dataset.embeddingModel) {
      models.add(dataset.embeddingModel);
    }
  }

  return [...models];
}

/** Whether a variable's key is one the API takes: a letter or underscore, then letters, digits or underscores; not `knowledge`. */
export function isVariableKey(key: string): boolean {
  return /^[A-Za-z_][A-Za-z0-9_]*$/.test(key) && key !== 'knowledge';
}

const text = (value: number | string) => String(typeof value === 'number' ? value : Number(value));

/** The assistant's settings (FR-CHAT-001…005): read once, changed in a form, and saved with the version they were read at. */
export function AssistantSettingsPanel() {
  const { t } = useTranslation('chat');
  const { assistantId = '' } = useParams();
  const loaded = useAssistant(assistantId);
  // A save reads the new version, which starts the form again; the notice that it was saved outlives it.
  const [saved, setSaved] = useState(false);
  if (loaded.error) {
    return <ErrorState title={t('settings.failed')} error={loaded.error} />;
  }

  if (!loaded.data) {
    return <Spinner label={t('loading')} />;
  }

  return (
    <SettingsForm
      key={loaded.data.etag}
      assistant={loaded.data.assistant}
      etag={loaded.data.etag}
      saved={saved}
      onSaved={() => {
        setSaved(true);
      }}
    />
  );
}

function SettingsForm({
  assistant,
  etag,
  saved,
  onSaved,
}: {
  readonly assistant: Assistant;
  readonly etag: string;
  readonly saved: boolean;
  readonly onSaved: () => void;
}) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const queryClient = useQueryClient();
  const workspace = useSessionStore((state) => state.workspace);
  const update = useUpdateAssistant(assistant.id);
  const avatar = useChangeAvatar(assistant.id);
  const models = useUsableModels();
  const defaults = useDefaultModels();
  const datasets = useDatasets();
  const fileInput = useId();

  const [name, setName] = useState(assistant.name);
  const [description, setDescription] = useState(assistant.description ?? '');
  const [greeting, setGreeting] = useState(assistant.greeting ?? '');
  const [chatModel, setChatModel] = useState<string | null>(assistant.chatModel);
  const [preset, setPreset] = useState<Preset>(
    presetNames.find((candidate) => candidate === assistant.generation.preset) ?? 'precise',
  );
  const [generation, setGeneration] = useState<Record<GenerationField, string>>({
    temperature: text(assistant.generation.temperature),
    topP: text(assistant.generation.topP),
    presencePenalty: text(assistant.generation.presencePenalty),
    frequencyPenalty: text(assistant.generation.frequencyPenalty),
  });
  const [maxOutputTokens, setMaxOutputTokens] = useState(text(assistant.generation.maxOutputTokens));
  const [chosen, setChosen] = useState<readonly string[]>(assistant.datasets.map(String));
  const [systemPrompt, setSystemPrompt] = useState(assistant.systemPrompt);
  const [variables, setVariables] = useState<readonly PromptVariable[]>(assistant.variables);
  const [options, setOptions] = useState(inputsOf(assistant.retrieval));
  const [retrieval, setRetrieval] = useState<Record<RetrievalField, string>>({
    similarityThreshold: text(assistant.retrieval.similarityThreshold ?? 0.2),
    keywordWeight: text(assistant.retrieval.keywordWeight ?? 0.7),
    rerankCandidates: text(assistant.retrieval.rerankCandidates ?? 64),
    topN: text(assistant.retrieval.topN ?? 8),
  });
  const [emptyResponse, setEmptyResponse] = useState(assistant.emptyResponse ?? '');
  const [citations, setCitations] = useState(assistant.features.citations);
  const [relatedQuestions, setRelatedQuestions] = useState(assistant.features.relatedQuestions);
  const [textToSpeech, setTextToSpeech] = useState(assistant.features.textToSpeech);
  const providers = useWebSearchProviders();
  const [webProvider, setWebProvider] = useState(assistant.webSearch?.provider ?? '');
  const [webResults, setWebResults] = useState(String(assistant.webSearch?.maxResults ?? 5));
  const [webKey, setWebKey] = useState('');
  const [effort, setEffort] = useState(assistant.agentic?.effort ?? 'medium');
  const [local, setLocal] = useState<Record<string, string>>({});
  const [avatarProblem, setAvatarProblem] = useState<string | undefined>(undefined);

  const conflict = update.error instanceof ApiError && update.error.status === 412;
  const errors: Record<string, string> = { ...fieldErrors(update.error), ...local };
  const mixed = embeddingModelsOf(chosen, datasets.data ?? []);

  const choosePreset = (next: Preset) => {
    setPreset(next);
    // A preset stands for its values, which the form shows; manual keeps the values shown, to change.
    if (next !== 'manual') {
      const values = presets[next];
      setGeneration({
        temperature: String(values.temperature),
        topP: String(values.topP),
        presencePenalty: String(values.presencePenalty),
        frequencyPenalty: String(values.frequencyPenalty),
      });
    }
  };

  const check = (): Record<string, string> => {
    const found: Record<string, string> = {};
    for (const field of generationFields) {
      const value = Number(generation[field.name]);
      if (preset === 'manual' && (!Number.isFinite(value) || value < field.min || value > field.max)) {
        found[field.name] = t('settings.range', { min: field.min, max: field.max });
      }
    }

    const tokens = Number(maxOutputTokens);
    if (!Number.isInteger(tokens) || tokens < 1 || tokens > 1_000_000) {
      found.maxOutputTokens = t('settings.range', { min: 1, max: 1_000_000 });
    }

    for (const field of ['similarityThreshold', 'keywordWeight'] as const) {
      const value = Number(retrieval[field]);
      if (!Number.isFinite(value) || value < 0 || value > 1) found[`retrieval.${field}`] = t('settings.unit');
    }

    const candidates = Number(retrieval.rerankCandidates);
    if (!Number.isInteger(candidates) || candidates < 1 || candidates > 1024) {
      found['retrieval.rerankCandidates'] = t('settings.range', { min: 1, max: 1024 });
    }

    const topN = Number(retrieval.topN);
    if (!Number.isInteger(topN) || topN < 1 || topN > candidates) {
      found['retrieval.topN'] = t('settings.range', { min: 1, max: Number.isInteger(candidates) ? candidates : 1024 });
    }

    for (const [name, message] of Object.entries(optionProblems(options))) {
      found[`retrieval.${name}`] = t(message, { ns: 'common' });
    }

    const keys = variables.map((variable) => variable.key);
    if (keys.some((key) => !isVariableKey(key))) found.variables = t('settings.variableInvalid');
    else if (new Set(keys).size !== keys.length) found.variables = t('settings.variableDuplicate');
    if (mixed.length > 1) found.datasets = t('settings.mixedModels', { models: mixed.join(', ') });
    return found;
  };

  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    const found = check();
    setLocal(found);
    if (Object.keys(found).length > 0) return;
    const request: AssistantRequest = {
      name,
      description: description || null,
      ...(chatModel ? { chatModel } : {}),
      preset,
      ...(preset === 'manual'
        ? {
            temperature: Number(generation.temperature),
            topP: Number(generation.topP),
            presencePenalty: Number(generation.presencePenalty),
            frequencyPenalty: Number(generation.frequencyPenalty),
          }
        : {}),
      maxOutputTokens: Number(maxOutputTokens),
      greeting: greeting || null,
      datasets: [...chosen],
      systemPrompt,
      variables: [...variables],
      retrieval: {
        ...assistant.retrieval,
        similarityThreshold: Number(retrieval.similarityThreshold),
        keywordWeight: Number(retrieval.keywordWeight),
        rerankCandidates: Number(retrieval.rerankCandidates),
        topN: Number(retrieval.topN),
        ...settingsOf(options),
      },
      emptyResponse: emptyResponse || null,
      features: { ...assistant.features, citations, relatedQuestions, textToSpeech },
      // The web search is kept as it is unless changed; a key left empty keeps the one kept for the same provider.
      webSearch: webProvider
        ? { provider: webProvider, maxResults: Number(webResults), ...(webKey.trim() ? { apiKey: webKey.trim() } : {}) }
        : null,
      agentic: { ...assistant.agentic, effort },
    };
    update.mutate({ request, etag }, { onSuccess: onSaved });
  };

  const chooseAvatar = (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    if (file.size > avatarMaximumBytes) {
      setAvatarProblem(t('settings.avatarTooLarge'));
      return;
    }

    if (!(avatarTypes as readonly string[]).includes(file.type)) {
      setAvatarProblem(t('settings.avatarType'));
      return;
    }

    setAvatarProblem(undefined);
    avatar.mutate(file);
  };

  const field = (name: string) => (errors[name] ? { validationMessage: errors[name] } : {});

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('settings.title', { name: assistant.name })}</Title2>
      <Link to={`/chat/${assistant.id}`}>{t('settings.back')}</Link>
      {saved && !update.isPending && !update.error ? (
        <div role="status">
          <EmptyState title={t('settings.saved')} />
        </div>
      ) : null}
      {conflict ? (
        <ErrorState
          title={t('settings.conflictTitle')}
          message={t('settings.conflict')}
          actions={
            <Button
              onClick={() => {
                void queryClient.invalidateQueries({ queryKey: assistantKeys.one(workspace, assistant.id) });
              }}
            >
              {t('settings.reload')}
            </Button>
          }
        />
      ) : null}
      {assistant.warnings.length > 0 ? (
        <section aria-label={t('settings.warnings')}>
          {assistant.warnings.map((warning) => (
            <Text key={warning} block>
              {warning}
            </Text>
          ))}
        </section>
      ) : null}
      <form className={styles.section} onSubmit={submit} noValidate>
        <section className={styles.section} aria-labelledby="settings-general">
          <Title3 as="h2" id="settings-general">
            {t('settings.general')}
          </Title3>
          <Field label={t('settings.name')} required {...field('name')}>
            <Input
              value={name}
              onChange={(_, data) => {
                setName(data.value);
              }}
            />
          </Field>
          <Field label={t('settings.description')} {...field('description')}>
            <Textarea
              value={description}
              onChange={(_, data) => {
                setDescription(data.value);
              }}
            />
          </Field>
          <fieldset className={styles.fieldset}>
            <legend>{t('settings.avatar')}</legend>
            <div className={styles.row}>
              <AssistantAvatar assistant={assistant} size={64} />
              <input
                id={fileInput}
                className={styles.hidden}
                type="file"
                accept={avatarTypes.join(',')}
                aria-label={t('settings.avatarChoose')}
                onChange={chooseAvatar}
              />
              <Button
                disabled={avatar.isPending}
                onClick={() => {
                  document.getElementById(fileInput)?.click();
                }}
              >
                {t('settings.avatarChoose')}
              </Button>
              {assistant.hasAvatar ? (
                <Button
                  disabled={avatar.isPending}
                  onClick={() => {
                    avatar.mutate(null);
                  }}
                >
                  {t('settings.avatarRemove')}
                </Button>
              ) : null}
            </div>
            <Text size={200}>{t('settings.avatarHint')}</Text>
            {avatarProblem ? (
              <Text role="alert" className={styles.error}>
                {avatarProblem}
              </Text>
            ) : null}
            {avatar.error ? <Text className={styles.error}>{messageOf(avatar.error)}</Text> : null}
          </fieldset>
          <Field label={t('settings.greeting')} {...field('greeting')}>
            <Textarea
              value={greeting}
              onChange={(_, data) => {
                setGreeting(data.value);
              }}
            />
          </Field>
        </section>

        <section className={styles.section} aria-labelledby="settings-model">
          <Title3 as="h2" id="settings-model">
            {t('settings.model')}
          </Title3>
          <ModelSelector
            label={t('settings.chatModel')}
            capability="chat"
            models={models.data ?? []}
            value={chatModel}
            defaultModel={defaults.data?.find((entry) => entry.capability === 'chat')?.model ?? null}
            {...(errors.chatModel ? { error: errors.chatModel } : {})}
            onChange={setChatModel}
          />
          <Field label={t('settings.preset')} {...field('preset')}>
            <Dropdown
              value={t(`settings.presets.${preset}`)}
              selectedOptions={[preset]}
              onOptionSelect={(_, data) => {
                const next = presetNames.find((candidate) => candidate === data.optionValue);
                if (next) choosePreset(next);
              }}
            >
              {presetNames.map((option) => (
                <Option key={option} value={option}>
                  {t(`settings.presets.${option}`)}
                </Option>
              ))}
            </Dropdown>
          </Field>
          <div className={styles.row}>
            {generationFields.map(({ name: fieldName }) => (
              <Field key={fieldName} label={t(`settings.${fieldName}`)} {...field(fieldName)}>
                <Input
                  type="number"
                  step="0.05"
                  value={generation[fieldName]}
                  readOnly={preset !== 'manual'}
                  onChange={(_, data) => {
                    setGeneration((current) => ({ ...current, [fieldName]: data.value }));
                  }}
                />
              </Field>
            ))}
            <Field label={t('settings.maxOutputTokens')} {...field('maxOutputTokens')}>
              <Input
                type="number"
                step="1"
                value={maxOutputTokens}
                onChange={(_, data) => {
                  setMaxOutputTokens(data.value);
                }}
              />
            </Field>
          </div>
        </section>

        <section className={styles.section} aria-labelledby="settings-knowledge">
          <Title3 as="h2" id="settings-knowledge">
            {t('settings.knowledge')}
          </Title3>
          <fieldset className={styles.fieldset}>
            <legend>{t('settings.datasets')}</legend>
            <Text size={200}>{t('settings.datasetsHint')}</Text>
            {datasets.data?.map((dataset) => (
              <Checkbox
                key={dataset.id}
                label={t('settings.datasetOption', {
                  name: dataset.name,
                  model: dataset.embeddingModel,
                  chunks: count(dataset.stats.chunks),
                })}
                checked={chosen.includes(dataset.id)}
                onChange={(_, data) => {
                  setChosen((current) =>
                    data.checked === true
                      ? [...current, dataset.id]
                      : current.filter((candidate) => candidate !== dataset.id),
                  );
                }}
              />
            ))}
            {mixed.length > 1 || errors.datasets ? (
              <Text role="alert" className={styles.error}>
                {errors.datasets ?? t('settings.mixedModels', { models: mixed.join(', ') })}
              </Text>
            ) : null}
          </fieldset>
          <div className={styles.row}>
            {(['similarityThreshold', 'keywordWeight', 'rerankCandidates', 'topN'] as const).map((fieldName) => (
              <Field key={fieldName} label={t(`settings.${fieldName}`)} {...field(`retrieval.${fieldName}`)}>
                <Input
                  type="number"
                  step={fieldName === 'similarityThreshold' || fieldName === 'keywordWeight' ? '0.05' : '1'}
                  value={retrieval[fieldName]}
                  onChange={(_, data) => {
                    setRetrieval((current) => ({ ...current, [fieldName]: data.value }));
                  }}
                />
              </Field>
            ))}
          </div>
          <RetrievalOptions
            value={options}
            onChange={setOptions}
            errors={Object.fromEntries(
              Object.entries(errors)
                .filter(([key]) => key.startsWith('retrieval.'))
                .map(([key, message]) => [key.slice('retrieval.'.length), message]),
            )}
          />
          <Field label={t('settings.emptyResponse')} hint={t('settings.emptyResponseHint')} {...field('emptyResponse')}>
            <Textarea
              value={emptyResponse}
              onChange={(_, data) => {
                setEmptyResponse(data.value);
              }}
            />
          </Field>
          <Switch
            label={t('settings.citations')}
            checked={citations}
            onChange={(_, data) => {
              setCitations(data.checked);
            }}
          />
          <Switch
            label={t('settings.relatedQuestions')}
            checked={relatedQuestions}
            onChange={(_, data) => {
              setRelatedQuestions(data.checked);
            }}
          />
          <Switch
            label={t('settings.textToSpeech')}
            checked={textToSpeech}
            onChange={(_, data) => {
              setTextToSpeech(data.checked);
            }}
          />
          <Field label={t('settings.webSearchProvider')} {...field('webSearch.provider')}>
            <Dropdown
              aria-label={t('settings.webSearch')}
              value={
                providers.data?.find((provider) => provider.id === webProvider)?.displayName ??
                (webProvider || t('settings.webSearchNone'))
              }
              selectedOptions={[webProvider]}
              onOptionSelect={(_, data) => {
                setWebProvider(data.optionValue ?? '');
              }}
            >
              <Option value="">{t('settings.webSearchNone')}</Option>
              {(providers.data ?? []).map((provider) => (
                <Option key={provider.id} value={provider.id}>
                  {provider.displayName}
                </Option>
              ))}
            </Dropdown>
          </Field>
          {webProvider ? (
            <>
              <Field label={t('settings.webSearchMaxResults')} {...field('webSearch.maxResults')}>
                <Input
                  type="number"
                  min={1}
                  max={10}
                  value={webResults}
                  onChange={(_, data) => {
                    setWebResults(data.value);
                  }}
                />
              </Field>
              <Field
                label={t('settings.webSearchKey')}
                {...(assistant.webSearch?.hasApiKey && assistant.webSearch.provider === webProvider
                  ? { hint: t('settings.webSearchKeyKept') }
                  : {})}
                {...field('webSearch.apiKey')}
              >
                <Input
                  type="password"
                  value={webKey}
                  onChange={(_, data) => {
                    setWebKey(data.value);
                  }}
                />
              </Field>
            </>
          ) : null}
        </section>

        <section className={styles.section} aria-labelledby="settings-prompt">
          <Title3 as="h2" id="settings-prompt">
            {t('settings.prompt')}
          </Title3>
          <Field label={t('settings.systemPrompt')} hint={t('settings.systemPromptHint')} {...field('systemPrompt')}>
            <Textarea
              rows={8}
              value={systemPrompt}
              onChange={(_, data) => {
                setSystemPrompt(data.value);
              }}
            />
          </Field>
          <fieldset className={styles.fieldset}>
            <legend>{t('settings.variables')}</legend>
            {variables.map((variable, index) => (
              <div key={index} className={styles.variable}>
                <Input
                  aria-label={t('settings.variableKey')}
                  value={variable.key}
                  onChange={(_, data) => {
                    setVariables((current) =>
                      current.map((item, at) => (at === index ? { ...item, key: data.value } : item)),
                    );
                  }}
                />
                <Checkbox
                  label={t('settings.variableOptional')}
                  checked={variable.optional}
                  onChange={(_, data) => {
                    setVariables((current) =>
                      current.map((item, at) => (at === index ? { ...item, optional: data.checked === true } : item)),
                    );
                  }}
                />
                <Button
                  size="small"
                  onClick={() => {
                    setVariables((current) => current.filter((_, at) => at !== index));
                  }}
                >
                  {t('settings.variableRemove', { key: variable.key })}
                </Button>
              </div>
            ))}
            <Button
              size="small"
              onClick={() => {
                setVariables((current) => [...current, { key: '', optional: false }]);
              }}
            >
              {t('settings.variableAdd')}
            </Button>
            {errors.variables ? (
              <Text role="alert" className={styles.error}>
                {errors.variables}
              </Text>
            ) : null}
          </fieldset>
        </section>

        <section className={styles.section} aria-labelledby="settings-agentic">
          <Title3 as="h2" id="settings-agentic">
            {t('settings.agentic')}
          </Title3>
          <Field
            label={t('settings.agenticEffort')}
            hint={t('settings.agenticEffortHint')}
            {...field('agentic.effort')}
          >
            <Select
              value={effort}
              onChange={(_, data) => {
                setEffort(data.value);
              }}
            >
              <option value="low">{t('chat.effortLow')}</option>
              <option value="medium">{t('chat.effortMedium')}</option>
              <option value="high">{t('chat.effortHigh')}</option>
              <option value="ultra">{t('chat.effortUltra')}</option>
            </Select>
          </Field>
          <AgenticTemplateEditor assistant={assistant.id} />
        </section>

        {update.error && !conflict && Object.keys(fieldErrors(update.error)).length === 0 ? (
          <Text className={styles.error}>{messageOf(update.error)}</Text>
        ) : null}
        <Button appearance="primary" type="submit" disabled={update.isPending}>
          {t('settings.save')}
        </Button>
      </form>
    </main>
  );
}

/**
 * The agentic instruction template (FR-RET-052), saved on its own: the assistant's own template, or the shipped one,
 * which a reset brings back.
 */
function AgenticTemplateEditor({ assistant }: { readonly assistant: string }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const current = useAgenticTemplate(assistant);
  const change = useSetAgenticTemplate(assistant);
  const [draft, setDraft] = useState<string | undefined>(undefined);
  const shown = draft ?? current.data?.template ?? '';
  const problem = change.error ? (fieldErrors(change.error).template ?? messageOf(change.error)) : undefined;
  return (
    <fieldset className={styles.fieldset}>
      <legend>{t('settings.agenticTemplate')}</legend>
      <Text size={200}>
        {current.data?.isDefault === false ? t('settings.agenticTemplateCustom') : t('settings.agenticTemplateDefault')}
      </Text>
      <Textarea
        aria-label={t('settings.agenticTemplate')}
        rows={10}
        value={shown}
        disabled={current.isLoading}
        onChange={(_, data) => {
          setDraft(data.value);
        }}
      />
      {problem ? (
        <Text role="alert" className={styles.error}>
          {problem}
        </Text>
      ) : null}
      <div className={styles.variable}>
        <Button
          size="small"
          disabled={draft === undefined || change.isPending}
          onClick={() => {
            change.mutate(shown, {
              onSuccess: () => {
                setDraft(undefined);
                void current.refetch();
              },
            });
          }}
        >
          {t('settings.agenticTemplateSave')}
        </Button>
        <Button
          size="small"
          disabled={current.data?.isDefault !== false || change.isPending}
          onClick={() => {
            change.mutate(null, {
              onSuccess: () => {
                setDraft(undefined);
                void current.refetch();
              },
            });
          }}
        >
          {t('settings.agenticTemplateReset')}
        </Button>
      </div>
    </fieldset>
  );
}
