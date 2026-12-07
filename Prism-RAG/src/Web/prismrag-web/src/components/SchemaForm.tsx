import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
// From its own module: the package's entry also exports a test helper that imports a validator this client does not use.
import withTheme, { type ThemeProps } from '@rjsf/core/lib/withTheme.js';
import {
  getInputProps,
  getSubmitButtonOptions,
  type ErrorSchema,
  type FieldTemplateProps,
  type ObjectFieldTemplateProps,
  type RJSFSchema,
  type RJSFValidationError,
  type SubmitButtonProps,
  type UiSchema,
  type WidgetProps,
} from '@rjsf/utils';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { schemaValidator } from './schemaValidator';
import { validation } from './validation';

/**
 * A form described by JSON Schema: objects, nested objects, strings, numbers, booleans and choices, as the
 * configuration of plugins, providers and pipelines is described. A string whose format is `secret` is write-only.
 */
export type FormSchema = RJSFSchema;

/** One field of a form described by a schema. */
export type FormField = RJSFSchema;

type Model = Record<string, unknown>;

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  group: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    border: 'none',
    margin: 0,
    padding: 0,
  },
  actions: { display: 'flex', columnGap: tokens.spacingHorizontalS },
});

function messageOf(props: WidgetProps): string | undefined {
  return props.rawErrors?.[0];
}

/** The description of a field as its hint, which the field ties to its control so that a screen reader reads it too. */
function hintOf(props: WidgetProps): { hint?: string } {
  const description = props.schema.description;
  return description ? { hint: description } : {};
}

/** Text, numbers, email addresses and secrets: a Fluent input in a field that carries the label and the error. */
function BaseInputTemplate(props: WidgetProps) {
  const { label, hideLabel, required, disabled, readonly, onChange, onBlur, onFocus, id, options, schema } = props;
  // The library types a field's value and input type loosely; they are read here as what they may be.
  const value: unknown = props.value;
  const type: unknown = props.type;
  const inputProps = getInputProps(schema, typeof type === 'string' ? type : undefined, options);
  const inputType = inputProps.type as 'text' | 'number' | 'password' | 'email' | 'url';
  return (
    <Field
      {...(hideLabel ? {} : { label })}
      required={required === true}
      {...hintOf(props)}
      {...validation(messageOf(props))}
    >
      <Input
        type={inputType}
        min={inputProps.min}
        max={inputProps.max}
        step={inputProps.step}
        autoComplete={typeof options.autocomplete === 'string' ? options.autocomplete : undefined}
        disabled={disabled === true || readonly === true}
        value={typeof value === 'string' || typeof value === 'number' ? String(value) : ''}
        onChange={(_, data) => {
          onChange(data.value === '' ? options.emptyValue : data.value);
        }}
        onBlur={(event) => {
          onBlur(id, event.target.value);
        }}
        onFocus={(event) => {
          onFocus(id, event.target.value);
        }}
      />
    </Field>
  );
}

function CheckboxWidget(props: WidgetProps) {
  const { label, disabled, readonly, onChange } = props;
  const value: unknown = props.value;
  return (
    <Field {...hintOf(props)} {...validation(messageOf(props))}>
      <Checkbox
        label={label}
        checked={value === true}
        disabled={disabled === true || readonly === true}
        onChange={(_, data) => {
          onChange(data.checked === true);
        }}
      />
    </Field>
  );
}

function SelectWidget(props: WidgetProps) {
  const { label, required, disabled, readonly, onChange, options } = props;
  const value: unknown = props.value;
  const choices = options.enumOptions ?? [];
  const selected = choices.find((choice) => choice.value === value);
  return (
    <Field label={label} required={required === true} {...hintOf(props)} {...validation(messageOf(props))}>
      <Dropdown
        value={selected ? selected.label : ''}
        selectedOptions={selected ? [String(selected.value)] : []}
        disabled={disabled === true || readonly === true}
        onOptionSelect={(_, data) => {
          onChange(choices.find((choice) => String(choice.value) === data.optionValue)?.value);
        }}
      >
        {choices.map((choice) => (
          <Option key={String(choice.value)} value={String(choice.value)}>
            {choice.label}
          </Option>
        ))}
      </Dropdown>
    </Field>
  );
}

/**
 * Each field: its widget carries the label, the description as its hint, and the error, so the template only hides a
 * hidden field.
 */
function FieldTemplate({ hidden, children }: FieldTemplateProps) {
  return hidden ? <div hidden>{children}</div> : <>{children}</>;
}

/** An object: the root form is a stack of its fields, a nested object a titled group. */
function ObjectFieldTemplate({ title, properties, fieldPathId }: ObjectFieldTemplateProps) {
  const styles = useStyles();
  const fields = properties.filter((property) => !property.hidden).map((property) => property.content);
  if (fieldPathId.path.length === 0) {
    return <div className={styles.stack}>{fields}</div>;
  }

  return (
    <fieldset className={styles.group}>
      <legend>
        <Title3 as="h3">{title}</Title3>
      </legend>
      {fields}
    </fieldset>
  );
}

/** The submit button; its label comes from the form's options. */
function SubmitButton({ uiSchema }: SubmitButtonProps) {
  const { submitText, props } = getSubmitButtonOptions(uiSchema);
  return (
    <Button type="submit" appearance="primary" disabled={props?.disabled === true}>
      {submitText}
    </Button>
  );
}

const theme: ThemeProps = {
  widgets: { CheckboxWidget, SelectWidget },
  templates: {
    BaseInputTemplate,
    FieldTemplate,
    ObjectFieldTemplate,
    ButtonTemplates: { SubmitButton },
    // Every error is shown at its field; a list above the form would say it twice.
    ErrorListTemplate: () => null,
    FieldErrorTemplate: () => null,
  },
};

const ThemedForm = withTheme(theme);

/** The fields of a schema whose format is `secret`, at any depth, as paths. */
function secretPaths(schema: RJSFSchema, path: readonly string[] = []): string[][] {
  return Object.entries(schema.properties ?? {}).flatMap(([name, field]) => {
    if (typeof field !== 'object') {
      return [];
    }

    return field.format === 'secret' ? [[...path, name]] : secretPaths(field, [...path, name]);
  });
}

/** The UI hints the schema implies: a secret is a password field the browser does not fill in. */
function uiSchemaOf(schema: RJSFSchema, submitLabel: string, busy: boolean): UiSchema {
  const ui: UiSchema = { 'ui:submitButtonOptions': { submitText: submitLabel, props: { disabled: busy } } };
  for (const path of secretPaths(schema)) {
    let node = ui;
    for (const name of path) {
      node[name] ??= {};
      node = node[name] as UiSchema;
    }

    node['ui:widget'] = 'password';
    node['ui:autocomplete'] = 'new-password';
  }

  return ui;
}

/** The initial values, without the secrets, which are written and never shown back. */
function withoutSecrets(model: Readonly<Model>, schema: RJSFSchema): Model {
  const copy: Model = structuredClone({ ...model });
  for (const path of secretPaths(schema)) {
    let node: Record<string, unknown> | undefined = copy;
    for (const name of path.slice(0, -1)) {
      const next: unknown = node?.[name];
      node = typeof next === 'object' && next !== null ? (next as Record<string, unknown>) : undefined;
    }

    const last = path[path.length - 1];
    if (node && last !== undefined) {
      Reflect.deleteProperty(node, last);
    }
  }

  return copy;
}

/** Server messages by field, as `a.b` paths, in the shape the form shows. */
function errorSchemaOf(errors: Readonly<Record<string, string>>): ErrorSchema {
  const schema: Record<string, unknown> = {};
  for (const [field, message] of Object.entries(errors)) {
    let node = schema;
    for (const name of field.split('.')) {
      node[name] ??= {};
      node = node[name] as Record<string, unknown>;
    }

    node.__errors = [message];
  }

  return schema as ErrorSchema;
}

interface SchemaFormProps {
  readonly schema: FormSchema;
  readonly initial?: Readonly<Model>;
  readonly submitLabel: string;
  readonly busy?: boolean;
  /** Field errors from the server, by field; a nested field is written `settings.retries`. */
  readonly errors?: Readonly<Record<string, string>>;
  readonly onSubmit: (model: Record<string, unknown>) => void;
}

/**
 * A form built from a JSON Schema with the JSON-Schema form library and the design system's controls: the schema's
 * own rules are checked before the model is emitted, and the server's messages are shown at their fields.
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
  const uiSchema = useMemo(() => uiSchemaOf(schema, submitLabel, busy), [schema, submitLabel, busy]);
  // The initial values are read once: a parent that renders again does not reset what the user has typed.
  const [formData] = useState(() => withoutSecrets(initial, schema));
  const extraErrors = useMemo(() => errorSchemaOf(errors), [errors]);
  const transformErrors = (failures: RJSFValidationError[]) =>
    failures.map((failure) => (failure.name === 'required' ? { ...failure, message: t('required') } : failure));

  return (
    <ThemedForm
      schema={schema}
      uiSchema={uiSchema}
      formData={formData}
      validator={schemaValidator}
      extraErrors={extraErrors}
      transformErrors={transformErrors}
      showErrorList={false}
      noHtml5Validate
      onSubmit={({ formData: model }) => {
        onSubmit((model ?? {}) as Record<string, unknown>);
      }}
    />
  );
}
