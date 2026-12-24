import { Dropdown, Field, Option, OptionGroup, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

import { validation } from './validation';

const useStyles = makeStyles({
  empty: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
});

/** A model a selector offers, as `/api/v1/models` lists it. */
export interface SelectableModel {
  readonly reference: string;
  readonly name: string;
  readonly instanceName: string;
  readonly providerId: string;
  readonly capabilities: readonly string[];
}

/** The capabilities a model needs for each capability a feature asks for; vision needs a chat model that sees. */
const needs: Readonly<Record<string, readonly string[]>> = {
  vision: ['chat', 'vision'],
  'speech-to-text': ['speech-to-text'],
  'text-to-speech': ['text-to-speech'],
  'document-ocr': ['document-ocr'],
};

/** Whether a model can do a capability. */
export function canDo(model: SelectableModel, capability: string): boolean {
  return (needs[capability] ?? [capability]).every((required) => model.capabilities.includes(required));
}

interface ModelSelectorProps {
  readonly label: string;
  readonly capability: string;
  readonly models: readonly SelectableModel[];
  readonly value: string | null | undefined;
  /** The workspace's default model of the capability, marked in the list. */
  readonly defaultModel?: string | null;
  readonly disabled?: boolean;
  readonly error?: string;
  readonly onChange: (reference: string) => void;
}

/**
 * Chooses a model that can do a capability, grouped by provider and instance, with the workspace's default marked.
 * With no model to offer, it says where models are set up.
 */
export function ModelSelector({
  label,
  capability,
  models,
  value,
  defaultModel,
  disabled = false,
  error,
  onChange,
}: ModelSelectorProps) {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const able = models.filter((model) => canDo(model, capability));
  if (able.length === 0) {
    return (
      <div role="status" className={styles.empty}>
        <Text weight="semibold">{label}</Text>
        <Text>{t('models.none')}</Text>
        <Link to="/settings/models">{t('models.setUp')}</Link>
      </div>
    );
  }

  const groups = new Map<string, SelectableModel[]>();
  for (const model of able) {
    const group = `${model.providerId} · ${model.instanceName}`;
    groups.set(group, [...(groups.get(group) ?? []), model]);
  }

  const nameOf = (model: SelectableModel) =>
    model.reference === defaultModel ? t('models.default', { name: model.name }) : model.name;
  const chosen = able.find((model) => model.reference === value);
  return (
    <Field label={label} {...validation(error)}>
      <Dropdown
        value={chosen ? nameOf(chosen) : ''}
        selectedOptions={chosen ? [chosen.reference] : []}
        placeholder={t('models.choose')}
        disabled={disabled}
        onOptionSelect={(_, data) => {
          if (data.optionValue) {
            onChange(data.optionValue);
          }
        }}
      >
        {[...groups.entries()].map(([group, members]) => (
          <OptionGroup key={group} label={group}>
            {members.map((model) => (
              <Option key={model.reference} value={model.reference} text={nameOf(model)}>
                {nameOf(model)}
              </Option>
            ))}
          </OptionGroup>
        ))}
      </Dropdown>
    </Field>
  );
}
