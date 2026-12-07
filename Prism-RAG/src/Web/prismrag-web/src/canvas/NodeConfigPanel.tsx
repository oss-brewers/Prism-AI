import { Button, Dropdown, Field, Option, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import { SchemaForm, type FormSchema } from '@/components/SchemaForm';

import { useCanvas, useCanvasStoreApi } from './canvasStore';
import type { NodeType } from './document';
import {
  CommitInput,
  ConditionBuilder,
  HeadingRuleEditor,
  SkillSpaceSelector,
  StructuredOutputEditor,
  ToolSelector,
} from './panels';
import { VariablePicker } from './VariablePicker';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  header: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: tokens.spacingHorizontalS },
  id: { color: tokens.colorNeutralForeground3 },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'flex-end' },
});

type Json = Record<string, unknown>;

function objectOf(value: unknown): Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Json) : {};
}

/** The properties of a node type's schema. */
function propertiesOf(type: NodeType | undefined): Record<string, Json> {
  const properties = objectOf(objectOf(type?.configSchema).properties);
  return Object.fromEntries(Object.entries(properties).map(([name, property]) => [name, objectOf(property)]));
}

/** The configuration properties a custom panel edits for a node type, which the generated form leaves out. */
export function customFields(typeId: string): readonly string[] {
  switch (typeId) {
    case 'switch':
      return ['cases'];
    case 'agent':
      return ['tools', 'mcpTools', 'outputSchema', 'skillSpaces'];
    case 'chunker.title':
      return ['ruleSets', 'customRuleSets'];
    default:
      return [];
  }
}

/**
 * The text fields of an agent canvas's node: every text value of its configuration is a template (design 04, section
 * 4), so each plain text property — not a choice, not a model, dataset, tool or credential — gets the variable picker.
 */
export function templateFields(type: NodeType | undefined, kind: string): string[] {
  if (kind !== 'agent') {
    return [];
  }

  return Object.entries(propertiesOf(type))
    .filter(
      ([, property]) =>
        property.type === 'string' && property.enum === undefined && property['x-prismrag-resource'] === undefined,
    )
    .map(([name]) => name);
}

const errorActions = ['fail', 'default', 'branch'] as const;

/**
 * The configuration panel of the node being configured (design 08, section 4.3): its name; the text fields with the
 * variable picker; the custom panels of the types that need them (the cases of a Switch, an Agent node's tools and
 * structured output, a title chunker's heading rules); the error policy of an agent canvas's node; and a form generated
 * from the rest of the type's schema. Each change is one step of the undo history.
 */
export function NodeConfigPanel({ onClose }: { readonly onClose?: () => void }) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const id = useCanvas((state) => state.configuringId);
  const node = useCanvas((state) => state.nodes.find((candidate) => candidate.id === state.configuringId));
  const kind = useCanvas((state) => state.kind);
  const type = useCanvas((state) => (node ? state.catalogue.get(node.data.nodeType) : undefined));
  const config = node?.data.config;
  const texts = useMemo(() => templateFields(type, kind), [type, kind]);
  const form = useMemo(() => {
    if (!node) {
      return undefined;
    }

    const skipped = new Set([...customFields(node.data.nodeType), ...texts]);
    const properties = Object.fromEntries(Object.entries(propertiesOf(type)).filter(([name]) => !skipped.has(name)));
    const schema = objectOf(type?.configSchema);
    const required = Array.isArray(schema.required)
      ? schema.required.filter((name): name is string => typeof name === 'string' && name in properties)
      : [];
    return Object.keys(properties).length === 0
      ? undefined
      : { schema: { type: 'object', properties, required } satisfies FormSchema, names: Object.keys(properties) };
  }, [node, type, texts]);

  if (!node || !id || !config) {
    return null;
  }

  const update = (patch: Json) => {
    const next: Json = { ...config };
    for (const [name, value] of Object.entries(patch)) {
      if (value === undefined) {
        Reflect.deleteProperty(next, name);
      } else {
        next[name] = value;
      }
    }

    store.getState().updateConfig(id, next);
  };
  const properties = propertiesOf(type);
  const policy = objectOf(config.onError);
  const action = typeof policy.action === 'string' ? policy.action : 'fail';
  const formValues = form
    ? Object.fromEntries(form.names.filter((name) => name in config).map((name) => [name, config[name]]))
    : {};

  return (
    <section
      className={styles.panel}
      aria-label={t('config.title', { name: node.data.name ?? type?.displayName ?? id })}
    >
      <div className={styles.header}>
        <Title3 as="h2">{type?.displayName ?? node.data.nodeType}</Title3>
        {onClose ? <Button onClick={onClose}>{t('config.close')}</Button> : null}
      </div>
      <Text className={styles.id}>{t('config.id', { id })}</Text>
      {type?.description ? <Text>{type.description}</Text> : null}
      <CommitInput
        label={t('config.name')}
        value={node.data.name ?? ''}
        onCommit={(name) => {
          store.getState().rename(id, name);
        }}
      />
      {texts.map((name) => (
        <VariablePicker
          key={`${id}:${name}`}
          label={typeof properties[name]?.title === 'string' ? properties[name].title : name}
          nodeId={id}
          value={typeof config[name] === 'string' ? config[name] : ''}
          fieldType="string"
          onCommit={(value) => {
            update({ [name]: value.length > 0 ? value : undefined });
          }}
        />
      ))}
      {node.data.nodeType === 'switch' ? (
        <ConditionBuilder
          value={config.cases}
          onChange={(cases) => {
            update({ cases });
          }}
        />
      ) : null}
      {node.data.nodeType === 'agent' ? (
        <>
          <ToolSelector
            tools={config.tools}
            mcpTools={config.mcpTools}
            onChange={(next) => {
              update({
                tools: next.tools.length > 0 ? next.tools : undefined,
                mcpTools: next.mcpTools.length > 0 ? next.mcpTools : undefined,
              });
            }}
          />
          <SkillSpaceSelector
            value={config.skillSpaces}
            onChange={(skillSpaces) => {
              update({ skillSpaces: skillSpaces.length > 0 ? skillSpaces : undefined });
            }}
          />
          <StructuredOutputEditor
            value={config.outputSchema}
            onChange={(outputSchema) => {
              update({ outputSchema });
            }}
          />
        </>
      ) : null}
      {node.data.nodeType === 'chunker.title' ? (
        <HeadingRuleEditor
          ruleSets={config.ruleSets}
          customRuleSets={config.customRuleSets}
          onChange={(next) => {
            update({
              ruleSets: next.ruleSets.length > 0 ? next.ruleSets : undefined,
              customRuleSets: Object.keys(next.customRuleSets).length > 0 ? next.customRuleSets : undefined,
            });
          }}
        />
      ) : null}
      {kind === 'agent' && node.data.nodeType !== 'begin' ? (
        <div className={styles.row}>
          <Field label={t('config.onError')}>
            <Dropdown
              value={t(`config.errorActions.${action}` as 'config.errorActions.fail')}
              selectedOptions={[action]}
              onOptionSelect={(_, data) => {
                const chosen = data.optionValue ?? 'fail';
                update({
                  onError:
                    chosen === 'fail' && policy.retries === undefined ? undefined : { ...policy, action: chosen },
                });
              }}
            >
              {errorActions.map((item) => (
                <Option key={item} value={item}>
                  {t(`config.errorActions.${item}`)}
                </Option>
              ))}
            </Dropdown>
          </Field>
          <CommitInput
            label={t('config.retries')}
            value={typeof policy.retries === 'number' ? String(policy.retries) : ''}
            onCommit={(value) => {
              const retries = Number.parseInt(value, 10);
              update({
                onError: Number.isNaN(retries) ? { ...policy, retries: undefined } : { ...policy, action, retries },
              });
            }}
          />
        </div>
      ) : null}
      {form ? (
        <SchemaForm
          key={`${id}:${JSON.stringify(formValues)}`}
          schema={form.schema}
          initial={formValues}
          submitLabel={t('config.apply')}
          onSubmit={(model) => {
            update(Object.fromEntries(form.names.map((name) => [name, model[name]])));
          }}
        />
      ) : null}
    </section>
  );
}
