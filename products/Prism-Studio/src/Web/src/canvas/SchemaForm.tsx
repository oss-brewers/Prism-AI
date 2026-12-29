// A node's settings, generated from its configuration schema (L10, section 6.6; STU-CNV-1). The editor of a field follows its annotation:
// a template with the reference picker, a reference, a rule, a design of the solution; `x-advanced` fields sit in a collapsed section.
// Written for Studio rather than over @rjsf/core: its validator compiles schemas with `new Function`, which the content security policy
// forbids (L10, section 12), and validation is the canvas's own (passes 3 and 4).
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Button, Caption1, Field, Input, makeStyles, Select, Switch, Textarea, tokens } from '@/ui/primitives';
import { ChevronDownRegular, ChevronRightRegular } from '@fluentui/react-icons';
import { RuleBuilder, type Rule } from './RuleBuilder';
import { VariablePicker } from './VariablePicker';

export interface FieldSchema {
  type?: string;
  title?: string;
  description?: string;
  enum?: unknown[];
  default?: unknown;
  minimum?: number;
  maximum?: number;
  items?: FieldSchema;
  properties?: Record<string, FieldSchema>;
  required?: string[];
  'x-accepts'?: string;
  'x-advanced'?: boolean;
  'x-editor'?: string;
}

export interface DesignOption {
  slug: string;
  name: string;
  kind: string;
}

const useStyles = makeStyles({
  form: { display: 'grid', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalXS, alignItems: 'flex-start' },
  grow: { flexGrow: 1 },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  advanced: { justifySelf: 'start' },
  nested: { display: 'grid', gap: tokens.spacingVerticalS, paddingInlineStart: tokens.spacingHorizontalM, borderLeft: `2px solid ${tokens.colorNeutralStroke2}` },
});

function labelOf(name: string, schema: FieldSchema): string {
  return schema.title ?? name;
}

function FieldEditor({ nodeId, name, schema, value, required, designs, error, onChange }: {
  nodeId: string; name: string; schema: FieldSchema; value: unknown; required: boolean; designs: readonly DesignOption[]; error?: string | undefined;
  onChange: (value: unknown) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const label = required ? labelOf(name, schema) : t('form.optional', { label: labelOf(name, schema) });
  const accepts = schema['x-accepts'] ?? '';
  const field = (control: ReactNode) => (
    <Field label={label} hint={schema.description ?? null} validationMessage={error ?? null} validationState={error ? 'error' : 'none'} required={required}>
      {control}
    </Field>
  );

  if (accepts === 'template' || accepts === 'reference') {
    const text = typeof value === 'string' ? value : '';
    return field(
      <div className={styles.row}>
        {accepts === 'template'
          ? <Textarea className={styles.grow} value={text} resize="vertical" onChange={(_, d) => onChange(d.value)} />
          : <Input className={styles.grow} value={text} onChange={(_, d) => onChange(d.value)} />}
        <VariablePicker nodeId={nodeId} label={t('canvas.picker.insertInto', { field: labelOf(name, schema) })}
          onPick={(reference) => onChange(accepts === 'reference' ? reference : `${text}${text && !text.endsWith(' ') ? ' ' : ''}${reference}`)} />
      </div>,
    );
  }
  if (accepts === 'rule') {
    return field(<RuleBuilder nodeId={nodeId} value={(value ?? { all: [] }) as Rule} onChange={onChange} />);
  }
  if (accepts.startsWith('design:')) {
    const kinds = accepts.slice('design:'.length).split(',');
    const options = designs.filter((d) => kinds.includes(d.kind));
    return field(
      <Select value={typeof value === 'string' ? value : ''} onChange={(_, d) => onChange(d.value === '' ? undefined : d.value)}>
        <option value="">{t('canvas.form.choose')}</option>
        {options.map((d) => <option key={d.slug} value={d.slug}>{d.name}</option>)}
        {typeof value === 'string' && value !== '' && !options.some((d) => d.slug === value) && <option value={value}>{value}</option>}
      </Select>,
    );
  }
  if (schema.enum) {
    return field(
      <Select value={value === undefined ? '' : String(value)} onChange={(_, d) => onChange(d.value === '' ? undefined : schema.enum!.find((e) => String(e) === d.value))}>
        {!required && <option value="">{t('form.none')}</option>}
        {schema.enum.map((e) => <option key={String(e)} value={String(e)}>{String(e)}</option>)}
      </Select>,
    );
  }
  if (schema.type === 'boolean') {
    return <Switch label={labelOf(name, schema)} checked={value === true} onChange={(_, d) => onChange(d.checked)} />;
  }
  if (schema.type === 'number' || schema.type === 'integer') {
    return field(
      <Input type="number" value={value === undefined ? '' : String(value)} {...(schema.minimum !== undefined ? { min: schema.minimum } : {})} {...(schema.maximum !== undefined ? { max: schema.maximum } : {})}
        onChange={(_, d) => onChange(d.value === '' ? undefined : Number(d.value))} />,
    );
  }
  if (schema.type === 'array' && (schema.items?.type ?? 'string') === 'string') {
    return field(
      <Input value={Array.isArray(value) ? value.join(', ') : ''} onChange={(_, d) => onChange(d.value.split(',').map((x) => x.trim()).filter(Boolean))} aria-description={t('canvas.form.list')} />,
    );
  }
  if (schema.type === 'object' && schema.properties) {
    const object = (value ?? {}) as Record<string, unknown>;
    return (
      <fieldset className={styles.nested}>
        <legend><Caption1>{labelOf(name, schema)}</Caption1></legend>
        {Object.entries(schema.properties).map(([key, sub]) => (
          <FieldEditor key={key} nodeId={nodeId} name={key} schema={sub} value={object[key]} required={schema.required?.includes(key) ?? false} designs={designs}
            onChange={(v) => onChange({ ...object, [key]: v })} />
        ))}
      </fieldset>
    );
  }
  if (schema.type === 'array' || schema.type === 'object') {
    return field(<Textarea className={styles.mono} value={JSON.stringify(value ?? (schema.type === 'array' ? [] : {}), null, 2)} resize="vertical"
      onChange={(_, d) => { try { onChange(JSON.parse(d.value)); } catch { /* kept until it parses */ } }} />);
  }
  return field(<Input value={typeof value === 'string' ? value : value === undefined ? '' : String(value)} onChange={(_, d) => onChange(d.value)} />);
}

export interface SchemaFormProps {
  nodeId: string;
  schema: FieldSchema;
  value: Record<string, unknown>;
  designs: readonly DesignOption[];
  /** Messages by field name, from the node's findings. */
  errors?: Readonly<Record<string, string>>;
  onChange: (value: Record<string, unknown>, field: string) => void;
}

export function SchemaForm({ nodeId, schema, value, designs, errors = {}, onChange }: SchemaFormProps) {
  const { t } = useTranslation();
  const styles = useStyles();
  const [advanced, setAdvanced] = useState(false);
  const entries = Object.entries(schema.properties ?? {});
  const main = entries.filter(([, s]) => !s['x-advanced']);
  const more = entries.filter(([, s]) => s['x-advanced']);
  const render = ([name, s]: [string, FieldSchema]) => (
    <FieldEditor key={name} nodeId={nodeId} name={name} schema={s} value={value[name]} required={schema.required?.includes(name) ?? false} designs={designs}
      error={errors[name]} onChange={(v) => {
        const next = { ...value };
        if (v === undefined) delete next[name];
        else next[name] = v;
        onChange(next, name);
      }} />
  );
  return (
    <div className={styles.form}>
      {main.map(render)}
      {more.length > 0 && (
        <>
          <Button className={styles.advanced} appearance="subtle" icon={advanced ? <ChevronDownRegular /> : <ChevronRightRegular />} aria-expanded={advanced}
            onClick={() => setAdvanced((a) => !a)}>
            {t('canvas.form.advanced')}
          </Button>
          {advanced && more.map(render)}
        </>
      )}
    </div>
  );
}
