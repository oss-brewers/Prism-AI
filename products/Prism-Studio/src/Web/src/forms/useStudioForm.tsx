// Ordinary forms (L10, section 5; design 12, section 5.3): react-hook-form with a zod schema. Validation on blur, then on change once a field
// has been left, and on submit; the server's field errors on their fields and the rest in a summary, the first field with an error focused;
// submit enabled when the form is dirty and valid; leaving a dirty form asks; the values of an unsubmitted form kept in session storage under
// the route and restored on reload, secret fields never; one Idempotency-Key per submission, reused by its retries.
import { zodResolver } from '@hookform/resolvers/zod';
import { createContext, useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { get, useForm, type DefaultValues, type FieldValues, type Path, type UseFormReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useBlocker, useLocation } from 'react-router';
import type { z } from 'zod';
import { idempotencyKey } from '@/api/client';
import { describeProblem } from '@/lib/problemMessages';
import { readJson, removeKey, writeJson } from '@/lib/storage';
import { fieldProblems, placeProblems, type FieldProblem } from './serverErrors';

export const recoveryPrefix = 'prism.studio.form:';
const recoveryDelayMs = 300;

/** The secret fields of a form: each gives its value at submission and is cleared after, so no value enters the form's state. */
export interface SecretRegistry {
  register(name: string, read: () => string, clear: () => void): () => void;
}
export const SecretsContext = createContext<SecretRegistry | null>(null);

export interface SubmitContext {
  idempotencyKey: string;
  /** The secret fields' values, read at submission. */
  secrets: Readonly<Record<string, string>>;
}

export interface StudioFormOptions<T extends FieldValues> {
  defaultValues: DefaultValues<T>;
  onSubmit: (values: T, context: SubmitContext) => Promise<unknown>;
  /** Keeps unsubmitted values under the route with this name; without it nothing is kept. */
  recoveryKey?: string;
  /** Server field names that differ from the form's. */
  fieldMap?: Readonly<Record<string, string>>;
  /** Asks before leaving a dirty form (default true). */
  guardLeave?: boolean;
}

export interface StudioForm<T extends FieldValues> {
  form: UseFormReturn<T>;
  submit: (event?: FormEvent) => Promise<void>;
  /** The errors not placed on a field, and the problem's sentence when it has no field errors. */
  summary: { message: string | null; fields: FieldProblem[] };
  submitting: boolean;
  canSubmit: boolean;
  /** Values were restored from a previous visit. */
  recovered: boolean;
  discardRecovered: () => void;
  blocker: ReturnType<typeof useBlocker>;
  secrets: SecretRegistry;
}

export function useStudioForm<S extends z.ZodType<FieldValues, FieldValues>>(schema: S, options: StudioFormOptions<z.infer<S>>): StudioForm<z.infer<S>> {
  type T = z.infer<S>;
  const { t } = useTranslation();
  const location = useLocation();
  const form = useForm<T>({
    // The schema's input and output are the form's values.
    resolver: zodResolver(schema as never) as never,
    defaultValues: options.defaultValues,
    mode: 'onTouched',
    reValidateMode: 'onChange',
  });
  const [summary, setSummary] = useState<{ message: string | null; fields: FieldProblem[] }>({ message: null, fields: [] });
  const [submitting, setSubmitting] = useState(false);
  const [recovered, setRecovered] = useState(false);
  const attempt = useRef<{ key: string; body: string } | null>(null);
  const secretFields = useRef(new Map<string, { read: () => string; clear: () => void }>());
  const pendingWrite = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const storageKey = options.recoveryKey === undefined ? undefined : `${recoveryPrefix}${location.pathname}:${options.recoveryKey}`;

  // Recovery: restore once, then keep the values as they change.
  useEffect(() => {
    if (storageKey === undefined) return undefined;
    const stored = readJson<T>('session', storageKey);
    if (stored !== undefined) {
      form.reset(options.defaultValues as T, { keepDefaultValues: true });
      for (const [name, value] of Object.entries(stored)) form.setValue(name as Path<T>, value as never, { shouldDirty: true });
      setRecovered(true);
    }
    // react-hook-form's watch is outside what the React compiler memoises; the subscription is an effect's, which is what it needs.
    // eslint-disable-next-line react-hooks/incompatible-library
    const subscription = form.watch((values, change) => {
      // Only the person's own changes are kept; a reset (after a submission, or "Start again") is not.
      if (change.name === undefined) return;
      clearTimeout(pendingWrite.current);
      pendingWrite.current = setTimeout(() => writeJson('session', storageKey, values), recoveryDelayMs);
    });
    return () => {
      clearTimeout(pendingWrite.current);
      subscription.unsubscribe();
    };
    // Runs once per form and route.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storageKey]);

  const discardRecovered = useCallback(() => {
    clearTimeout(pendingWrite.current);
    if (storageKey !== undefined) removeKey('session', storageKey);
    form.reset(options.defaultValues as T);
    setRecovered(false);
  }, [form, options.defaultValues, storageKey]);

  const { isDirty, isValid } = form.formState;
  const guard = options.guardLeave ?? true;
  // The guard reads a ref, not the state: a submission that navigates (to the page of what it made) can do so before React has drawn the
  // form again with submitting set, and the guard must already know.
  const submittingNow = useRef(false);
  const blocker = useBlocker(({ currentLocation, nextLocation }) =>
    guard && isDirty && !submittingNow.current && currentLocation.pathname !== nextLocation.pathname);

  const secrets = useMemo<SecretRegistry>(() => ({
    register: (name, read, clear) => {
      secretFields.current.set(name, { read, clear });
      return () => { secretFields.current.delete(name); };
    },
  }), []);

  const submit = useCallback(async (event?: FormEvent) => {
    event?.preventDefault();
    setSummary({ message: null, fields: [] });
    await form.handleSubmit(async (values) => {
      const body = JSON.stringify(values);
      if (attempt.current === null || attempt.current.body !== body) attempt.current = { key: idempotencyKey(), body };
      const secretValues = Object.fromEntries([...secretFields.current].map(([name, f]) => [name, f.read()]));
      setSubmitting(true);
      submittingNow.current = true;
      try {
        await options.onSubmit(values, { idempotencyKey: attempt.current.key, secrets: secretValues });
        attempt.current = null;
        clearTimeout(pendingWrite.current);
        if (storageKey !== undefined) removeKey('session', storageKey);
        form.reset(values);
        setRecovered(false);
      } catch (error) {
        const { placed, unplaced } = placeProblems(fieldProblems(error), (path) => get(form.getValues(), path) !== undefined || path in (options.fieldMap ?? {}), options.fieldMap);
        placed.forEach((p, i) => form.setError(p.field as Path<T>, { type: 'server', message: p.message }, { shouldFocus: i === 0 }));
        const described = describeProblem(error);
        const sentence = described.text === null ? (described.detail ?? t('problem.internal')) : t(described.text, described.values);
        setSummary({ message: placed.length > 0 && unplaced.length === 0 ? null : sentence, fields: unplaced });
      } finally {
        for (const f of secretFields.current.values()) f.clear();
        submittingNow.current = false;
        setSubmitting(false);
      }
    }, () => {
      // Client-side errors: react-hook-form focuses the first field.
    })();
  }, [form, options, storageKey, t]);

  return {
    form, submit, summary, submitting, canSubmit: isDirty && isValid && !submitting, recovered, discardRecovered, blocker, secrets,
  };
}
