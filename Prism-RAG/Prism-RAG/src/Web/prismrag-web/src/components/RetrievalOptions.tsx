import { Dropdown, Field, Input, Option, Switch, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { type components } from '@prismrag/client';

type Schemas = components['schemas'];

/** The settings of design 06 §1.1 beyond the numbers: the model-backed steps, the metadata filter, expansion and highlighting. */
export type RetrievalOptionValues = Pick<
  Schemas['RetrievalSettings'],
  | 'rerankModel'
  | 'queryModel'
  | 'multiTurn'
  | 'keywordAnalysis'
  | 'crossLanguages'
  | 'metadataFilter'
  | 'expandParents'
  | 'highlight'
  | 'kinds'
>;

/** The metadata filter's modes, and none. */
export type FilterMode = 'none' | 'manual' | 'auto' | 'semi';

/** The operators of design 06 §4, longest first so that a line is read with the longest that fits. */
export const metadataOperators = [
  'not contains',
  'is not empty',
  'starts with',
  'ends with',
  'is empty',
  'contains',
  'not in',
  'in',
  '≠',
  '≥',
  '≤',
  '=',
  '>',
  '<',
] as const;

/** What the person types, as the controls hold it before it becomes settings. */
export interface RetrievalOptionInputs {
  readonly rerankModel: string;
  readonly queryModel: string;
  readonly multiTurn: boolean;
  readonly keywordAnalysis: boolean;
  readonly crossLanguages: string;
  readonly kinds: string;
  readonly expandParents: boolean;
  readonly highlight: boolean;
  readonly filterMode: FilterMode;
  readonly filterLogic: 'and' | 'or';
  readonly conditions: string;
  readonly filterFields: string;
}

const list = (text: string) =>
  text
    .split(',')
    .map((item) => item.trim())
    .filter((item) => item.length > 0);

type Condition = Schemas['MetadataCondition'];

/** A line of conditions, `key operator value`, as a condition; the value read as JSON where it is, as text otherwise. */
export function parseCondition(line: string): Condition | undefined {
  const text = line.trim();
  for (const operator of metadataOperators) {
    const at = text.indexOf(` ${operator}`);
    if (at <= 0) continue;
    const key = text.slice(0, at).trim();
    const rest = text.slice(at + operator.length + 1).trim();
    if (operator === 'is empty' || operator === 'is not empty') {
      return rest.length === 0 ? { key, operator } : undefined;
    }

    if (rest.length === 0) return undefined;
    let value: unknown;
    try {
      value = JSON.parse(rest) as unknown;
    } catch {
      value = rest;
    }

    return { key, operator, value };
  }

  return undefined;
}

/** The lines of conditions that are not one. */
export function badConditions(text: string): readonly string[] {
  return text
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0 && parseCondition(line) === undefined);
}

/** The inputs of saved settings. */
export function inputsOf(settings: Partial<RetrievalOptionValues> | undefined): RetrievalOptionInputs {
  const filter = settings?.metadataFilter ?? undefined;
  return {
    rerankModel: settings?.rerankModel ?? '',
    queryModel: settings?.queryModel ?? '',
    multiTurn: settings?.multiTurn ?? false,
    keywordAnalysis: settings?.keywordAnalysis ?? false,
    crossLanguages: (settings?.crossLanguages ?? []).join(', '),
    kinds: (settings?.kinds ?? []).join(', '),
    expandParents: settings?.expandParents ?? true,
    highlight: settings?.highlight ?? true,
    filterMode: (filter?.mode as FilterMode | undefined) ?? 'none',
    filterLogic: filter?.logic === 'or' ? 'or' : 'and',
    conditions: (filter?.conditions ?? [])
      .map((condition) =>
        condition.value === undefined || condition.value === null
          ? `${condition.key} ${condition.operator}`
          : `${condition.key} ${condition.operator} ${typeof condition.value === 'string' ? condition.value : JSON.stringify(condition.value)}`,
      )
      .join('\n'),
    filterFields: (filter?.fields ?? []).join(', '),
  };
}

/** The settings of the inputs; what is empty is left out, so that the server's default applies. */
export function settingsOf(inputs: RetrievalOptionInputs): RetrievalOptionValues {
  const conditions = inputs.conditions
    .split('\n')
    .map(parseCondition)
    .filter((condition): condition is Condition => condition !== undefined);
  const languages = list(inputs.crossLanguages);
  const kinds = list(inputs.kinds);
  return {
    rerankModel: inputs.rerankModel.trim() || null,
    queryModel: inputs.queryModel.trim() || null,
    multiTurn: inputs.multiTurn,
    keywordAnalysis: inputs.keywordAnalysis,
    crossLanguages: languages.length > 0 ? languages : null,
    kinds: kinds.length > 0 ? kinds : null,
    expandParents: inputs.expandParents,
    highlight: inputs.highlight,
    metadataFilter:
      inputs.filterMode === 'none'
        ? null
        : {
            mode: inputs.filterMode,
            logic: inputs.filterLogic,
            conditions: inputs.filterMode === 'manual' ? conditions : null,
            fields: inputs.filterMode === 'semi' ? list(inputs.filterFields) : null,
          },
  };
}

/** The key of the message of a problem of the inputs. */
export type OptionProblem = 'retrievalOptions.invalidConditions' | 'retrievalOptions.invalidFields';

/** The problems of the inputs, by control, as keys of the messages. */
export function optionProblems(
  inputs: RetrievalOptionInputs,
): Partial<Record<'conditions' | 'filterFields', OptionProblem>> {
  const found: Partial<Record<'conditions' | 'filterFields', OptionProblem>> = {};
  if (
    inputs.filterMode === 'manual' &&
    (badConditions(inputs.conditions).length > 0 || inputs.conditions.trim().length === 0)
  ) {
    found.conditions = 'retrievalOptions.invalidConditions';
  }

  if (inputs.filterMode === 'semi' && list(inputs.filterFields).length === 0) {
    found.filterFields = 'retrievalOptions.invalidFields';
  }

  return found;
}

const useStyles = makeStyles({
  options: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalM, alignItems: 'end', flexWrap: 'wrap' },
});

interface RetrievalOptionsProps {
  readonly value: RetrievalOptionInputs;
  readonly onChange: (value: RetrievalOptionInputs) => void;
  /** Messages of the server for a field, by its name in the settings. */
  readonly errors?: Readonly<Record<string, string | undefined>>;
}

/**
 * The retrieval settings of design 06 §1.1 beyond the numbers, for the retrieval test page and an assistant's settings:
 * the rerank model and the model of the query steps, the multi-turn rewrite, keyword analysis, the languages the question
 * is also searched in, the metadata filter (manual conditions, one a line as `key operator value`, or the automatic and
 * semi-automatic modes), parent expansion, the kinds of chunk, and highlighting.
 */
export function RetrievalOptions({ value, onChange, errors = {} }: RetrievalOptionsProps) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const problems = optionProblems(value);
  const change = (patch: Partial<RetrievalOptionInputs>) => {
    onChange({ ...value, ...patch });
  };
  const message = (name: string, problem?: OptionProblem) => {
    const text = problem ? t(problem) : errors[name];
    return text ? { validationMessage: text } : {};
  };

  return (
    <fieldset className={styles.options} aria-label={t('retrievalOptions.legend')}>
      <div className={styles.row}>
        <Field
          label={t('retrievalOptions.rerankModel')}
          hint={t('retrievalOptions.modelHint')}
          {...message('rerankModel')}
        >
          <Input
            value={value.rerankModel}
            onChange={(_, data) => {
              change({ rerankModel: data.value });
            }}
          />
        </Field>
        <Field
          label={t('retrievalOptions.queryModel')}
          hint={t('retrievalOptions.modelHint')}
          {...message('queryModel')}
        >
          <Input
            value={value.queryModel}
            onChange={(_, data) => {
              change({ queryModel: data.value });
            }}
          />
        </Field>
      </div>
      <div className={styles.row}>
        <Switch
          label={t('retrievalOptions.multiTurn')}
          checked={value.multiTurn}
          onChange={(_, data) => {
            change({ multiTurn: data.checked });
          }}
        />
        <Switch
          label={t('retrievalOptions.keywordAnalysis')}
          checked={value.keywordAnalysis}
          onChange={(_, data) => {
            change({ keywordAnalysis: data.checked });
          }}
        />
        <Switch
          label={t('retrievalOptions.expandParents')}
          checked={value.expandParents}
          onChange={(_, data) => {
            change({ expandParents: data.checked });
          }}
        />
        <Switch
          label={t('retrievalOptions.highlight')}
          checked={value.highlight}
          onChange={(_, data) => {
            change({ highlight: data.checked });
          }}
        />
      </div>
      <div className={styles.row}>
        <Field
          label={t('retrievalOptions.crossLanguages')}
          hint={t('retrievalOptions.listHint')}
          {...message('crossLanguages')}
        >
          <Input
            value={value.crossLanguages}
            onChange={(_, data) => {
              change({ crossLanguages: data.value });
            }}
          />
        </Field>
        <Field label={t('retrievalOptions.kinds')} hint={t('retrievalOptions.kindsHint')} {...message('kinds')}>
          <Input
            value={value.kinds}
            onChange={(_, data) => {
              change({ kinds: data.value });
            }}
          />
        </Field>
      </div>
      <div className={styles.row}>
        <Field label={t('retrievalOptions.filterMode')} {...message('metadataFilter')}>
          <Dropdown
            value={t(`retrievalOptions.modes.${value.filterMode}`)}
            selectedOptions={[value.filterMode]}
            onOptionSelect={(_, data) => {
              const mode = (['none', 'manual', 'auto', 'semi'] as const).find(
                (candidate) => candidate === data.optionValue,
              );
              if (mode) change({ filterMode: mode });
            }}
          >
            {(['none', 'manual', 'auto', 'semi'] as const).map((mode) => (
              <Option key={mode} value={mode}>
                {t(`retrievalOptions.modes.${mode}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        {value.filterMode === 'manual' ? (
          <Field label={t('retrievalOptions.logic')}>
            <Dropdown
              value={t(`retrievalOptions.logics.${value.filterLogic}`)}
              selectedOptions={[value.filterLogic]}
              onOptionSelect={(_, data) => {
                change({ filterLogic: data.optionValue === 'or' ? 'or' : 'and' });
              }}
            >
              <Option value="and">{t('retrievalOptions.logics.and')}</Option>
              <Option value="or">{t('retrievalOptions.logics.or')}</Option>
            </Dropdown>
          </Field>
        ) : null}
      </div>
      {value.filterMode === 'manual' ? (
        <Field
          label={t('retrievalOptions.conditions')}
          hint={t('retrievalOptions.conditionsHint')}
          {...message('conditions', problems.conditions)}
        >
          <Textarea
            value={value.conditions}
            onChange={(_, data) => {
              change({ conditions: data.value });
            }}
          />
        </Field>
      ) : null}
      {value.filterMode === 'semi' ? (
        <Field
          label={t('retrievalOptions.filterFields')}
          hint={t('retrievalOptions.listHint')}
          {...message('filterFields', problems.filterFields)}
        >
          <Input
            value={value.filterFields}
            onChange={(_, data) => {
              change({ filterFields: data.value });
            }}
          />
        </Field>
      ) : null}
    </fieldset>
  );
}
