// Fields from a JSON schema of an object (an approval's changed arguments, a question's answer, a guardrail's settings): a text, number,
// switch or choice per property; anything that is not a flat object is edited as JSON.
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Field, Input, Select, Switch, Textarea } from '@/ui/primitives';

const shown = (v: unknown) => (typeof v === 'string' ? v : JSON.stringify(v));

export interface FieldSpec { name: string; title: string; type: string; enum?: unknown[]; required: boolean }

/** The fields of an object schema, for the forms of changed arguments and of answers. Anything else is edited as JSON. */
export function fieldsOf(schema: Record<string, unknown> | undefined): FieldSpec[] | null {
  if (!schema || schema.type !== 'object' || typeof schema.properties !== 'object' || schema.properties === null) return null;
  const required = new Set(Array.isArray(schema.required) ? schema.required.map(String) : []);
  return Object.entries(schema.properties as Record<string, Record<string, unknown>>).map(([name, p]) => ({
    name, title: typeof p.title === 'string' ? p.title : name, type: typeof p.type === 'string' ? p.type : 'string',
    ...(Array.isArray(p.enum) ? { enum: p.enum } : {}), required: required.has(name),
  }));
}

export function SchemaFields({ schema, value, onChange }: { schema: Record<string, unknown> | undefined; value: Record<string, unknown>; onChange: (v: Record<string, unknown>) => void }) {
  const { t } = useTranslation();
  const fields = fieldsOf(schema);
  const [json, setJson] = useState(() => JSON.stringify(value, null, 2));
  if (!fields) {
    return (
      <Field label={t('form.json')}>
        <Textarea value={json} rows={8} onChange={(_, d) => { setJson(d.value); try { onChange(JSON.parse(d.value) as Record<string, unknown>); } catch { /* kept until valid */ } }} />
      </Field>
    );
  }
  return (
    <>
      {fields.map((f) => (
        <Field key={f.name} label={f.title} required={f.required}>
          {f.enum ? (
            <Select value={shown(value[f.name] ?? '')} onChange={(_, d) => onChange({ ...value, [f.name]: d.value })}>
              {f.enum.map((o) => <option key={String(o)} value={String(o)}>{String(o)}</option>)}
            </Select>
          ) : f.type === 'boolean' ? (
            <Switch checked={value[f.name] === true} onChange={(_, d) => onChange({ ...value, [f.name]: d.checked })} />
          ) : (
            <Input type={f.type === 'number' || f.type === 'integer' ? 'number' : 'text'} value={value[f.name] === undefined ? '' : shown(value[f.name])}
              onChange={(_, d) => onChange({ ...value, [f.name]: f.type === 'number' || f.type === 'integer' ? (d.value === '' ? undefined : Number(d.value)) : d.value })} />
          )}
        </Field>
      ))}
    </>
  );
}

