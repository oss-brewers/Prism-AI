// A secret field (design 12, section 5.3; L10, sections 5 and 12): write-only. Empty when shown, labelled "Set" or "Replace"; uncontrolled,
// so that its value never enters the form's state, the recovery copy or a cache: it is read at submission, sent, and the input cleared.
import { useContext, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Field, Input } from '@/ui/primitives';
import { fieldId } from './StudioFormView';
import { SecretsContext } from './useStudioForm';

export interface SecretFieldProps {
  name: string;
  /** What the secret is ("API key"). */
  label: string;
  /** A value is already set, so the field replaces it. */
  isSet: boolean;
  help?: string;
}

export function SecretField({ name, label, isSet, help }: SecretFieldProps) {
  const { t } = useTranslation();
  const registry = useContext(SecretsContext);
  const input = useRef<HTMLInputElement | null>(null);
  // Clearing remounts the input, so that no copy of the value survives in the input's own state either.
  const [generation, setGeneration] = useState(0);
  useEffect(() => {
    if (registry === null) return undefined;
    return registry.register(name, () => input.current?.value ?? '', () => setGeneration((g) => g + 1));
  }, [name, registry]);
  return (
    <Field label={isSet ? t('form.secret.replace', { label }) : t('form.secret.set', { label })} hint={help ?? (isSet ? t('form.secret.isSet') : null)}>
      <Input key={generation} id={fieldId(name)} ref={(el: HTMLInputElement | null) => { input.current = el; }} type="password" name={name} defaultValue="" autoComplete="new-password" spellCheck={false} />
    </Field>
  );
}
