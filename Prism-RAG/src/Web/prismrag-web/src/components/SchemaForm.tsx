import { Button, Checkbox, Dropdown, Field, Input, Option } from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { validation } from './validation';

/** One field of a form described by a schema: its JSON type and how it is shown. */
export interface FormField {
  readonly type: 'string' | 'number' | 'integer' | 'boolean';
  readonly title: string;
  readonly enum?: readonly string[];
  /** A secret is written, never shown back: the form starts it empty whatever the model holds. */
  readonly format?: 'secret' | 'email';
  readonly minimum?: number;
  readonly maximum?: number;
}

/** A form described by a subset of JSON Schema: an object of flat fields, some required. */
export interface FormSchema {
  readonly properties: Readonly<Record<string, FormField>>;
  readonly required?: readonly string[];
}

type Value = string | number | boolean | undefined;

interface SchemaFormProps {
  readonly schema: FormSchema;
  readonly initial?: Readonly<Record<string, Value>>;
  readonly submitLabel: string;
  readonly busy?: boolean;
  /** Field errors from the server, by field. */
  readonly errors?: Readonly<Record<string, string>>;
  readonly onSubmit: (model: Record<string, Value>) => void;
}

/**
 * A form built from a schema (the configuration of plugins, providers and pipelines is described this way):
 * strings, numbers, booleans, choices and secrets, with the required fields checked before the model is emitted.
 */
export function SchemaForm({
  schema,
  initial = {},
  submitLabel,
  busy = false,
  errors = {},
  onSubmit,
}: SchemaFormProps) {
  const { t } = useTranslation('common');
  const [model, setModel] = useState<Record<string, Value>>(() =>
    Object.fromEntries(
      Object.entries(schema.properties).map(([name, field]) => [
        name,
        field.format === 'secret' ? undefined : initial[name],
      ]),
    ),
  );
  const [missing, setMissing] = useState<readonly string[]>([]);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const empty = (schema.required ?? []).filter((name) => model[name] === undefined || model[name] === '');
    setMissing(empty);
    if (empty.length === 0) {
      onSubmit(model);
    }
  };

  return (
    <form onSubmit={submit} noValidate>
      {Object.entries(schema.properties).map(([name, field]) => {
        const required = schema.required?.includes(name) ?? false;
        const message = missing.includes(name) ? t('required') : errors[name];
        const set = (value: Value) => {
          setModel((current) => ({ ...current, [name]: value }));
        };
        if (field.type === 'boolean') {
          return (
            <Field key={name} {...validation(message)}>
              <Checkbox
                label={field.title}
                checked={model[name] === true}
                onChange={(_, data) => {
                  set(data.checked === true);
                }}
              />
            </Field>
          );
        }

        if (field.enum) {
          return (
            <Field key={name} label={field.title} required={required} {...validation(message)}>
              <Dropdown
                value={typeof model[name] === 'string' ? model[name] : ''}
                selectedOptions={typeof model[name] === 'string' ? [model[name]] : []}
                onOptionSelect={(_, data) => {
                  set(data.optionValue);
                }}
              >
                {field.enum.map((choice) => (
                  <Option key={choice} value={choice}>
                    {choice}
                  </Option>
                ))}
              </Dropdown>
            </Field>
          );
        }

        const numeric = field.type === 'number' || field.type === 'integer';
        return (
          <Field key={name} label={field.title} required={required} {...validation(message)}>
            <Input
              type={
                field.format === 'secret'
                  ? 'password'
                  : numeric
                    ? 'number'
                    : field.format === 'email'
                      ? 'email'
                      : 'text'
              }
              autoComplete={field.format === 'secret' ? 'new-password' : undefined}
              min={field.minimum}
              max={field.maximum}
              value={model[name] === undefined ? '' : String(model[name])}
              onChange={(_, data) => {
                set(numeric ? (data.value === '' ? undefined : Number(data.value)) : data.value);
              }}
            />
          </Field>
        );
      })}
      <Button type="submit" appearance="primary" disabled={busy}>
        {submitLabel}
      </Button>
    </form>
  );
}
