// The fields of an ordinary form (design 12, section 5.3): a label above, in sentence case, with "(optional)" for an optional field; a short
// help line under it; the field's error in place of the help once there is one. Each is bound to the form by name.
import { useController, useFormContext, type FieldValues, type Path } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Field, Input, Select, Switch, Textarea } from '@/ui/primitives';
import { fieldId } from './StudioFormView';

interface FieldProps<T extends FieldValues> {
  name: Path<T>;
  label: string;
  help?: string;
  optional?: boolean;
}

/** The field's binding, without its ref object, which is passed on and never read during render. */
function useField<T extends FieldValues>(name: Path<T>) {
  const { control } = useFormContext<T>();
  const { field, fieldState } = useController({ name, control });
  const { ref, ...bound } = field;
  return { field: bound, ref, error: fieldState.error?.message ?? null };
}

function labelOf(label: string, optional: boolean | undefined, t: (k: 'form.optional', o: { label: string }) => string): string {
  return optional ? t('form.optional', { label }) : label;
}

export function TextField<T extends FieldValues>({ name, label, help, optional, type = 'text', autoComplete }: FieldProps<T> & { type?: 'text' | 'email' | 'url' | 'number'; autoComplete?: string }) {
  const { t } = useTranslation();
  const { field, ref, error } = useField<T>(name);
  return (
    <Field label={labelOf(label, optional, t)} hint={help ?? null} validationMessage={error} required={!optional}>
      <Input id={fieldId(name)} type={type} name={field.name} value={(field.value as string | number | undefined)?.toString() ?? ''} ref={ref}
        onChange={(_, d) => field.onChange(type === 'number' ? (d.value === '' ? undefined : Number(d.value)) : d.value)} onBlur={field.onBlur}
        {...(autoComplete ? { autoComplete } : {})} />
    </Field>
  );
}

export function TextAreaField<T extends FieldValues>({ name, label, help, optional, rows = 4 }: FieldProps<T> & { rows?: number }) {
  const { t } = useTranslation();
  const { field, ref, error } = useField<T>(name);
  return (
    <Field label={labelOf(label, optional, t)} hint={help ?? null} validationMessage={error} required={!optional}>
      <Textarea id={fieldId(name)} name={field.name} value={(field.value as string | undefined) ?? ''} ref={ref} rows={rows} resize="vertical"
        onChange={(_, d) => field.onChange(d.value)} onBlur={field.onBlur} />
    </Field>
  );
}

export function SelectField<T extends FieldValues>({ name, label, help, optional, options }: FieldProps<T> & { options: readonly { value: string; label: string }[] }) {
  const { t } = useTranslation();
  const { field, ref, error } = useField<T>(name);
  return (
    <Field label={labelOf(label, optional, t)} hint={help ?? null} validationMessage={error} required={!optional}>
      <Select id={fieldId(name)} name={field.name} value={(field.value as string | undefined) ?? ''} ref={ref}
        onChange={(_, d) => field.onChange(d.value)} onBlur={field.onBlur}>
        {optional && <option value="">{t('form.none')}</option>}
        {options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
      </Select>
    </Field>
  );
}

export function SwitchField<T extends FieldValues>({ name, label, help }: Omit<FieldProps<T>, 'optional'>) {
  const { field, ref, error } = useField<T>(name);
  return (
    <Field hint={help ?? null} validationMessage={error}>
      <Switch id={fieldId(name)} name={field.name} checked={field.value === true} ref={ref} label={label}
        onChange={(_, d) => field.onChange(d.checked)} onBlur={field.onBlur} />
    </Field>
  );
}
