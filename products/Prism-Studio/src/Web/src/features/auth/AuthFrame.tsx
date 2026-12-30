// What the pages a person reaches before signing in share (design 12, section 6.1): the card on its own, the deployment's sign-in options
// (whose read also hands an anonymous visitor the forgery token every POST here needs), a password field with Show, and a refusal in words,
// placed on its field when the server names one.
import { useQuery } from '@tanstack/react-query';
import { EyeOffRegular, EyeRegular } from '@fluentui/react-icons';
import { useEffect, useState, type MouseEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { AuthOptions } from '@/api/pending';
import { fieldProblems } from '@/forms/serverErrors';
import { describeProblem } from '@/lib/problemMessages';
import { Button, Card, Field, Input, Link, makeStyles, Text, Title3, tokens } from '@/ui/primitives';

export const useAuthStyles = makeStyles({
  root: { display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground2 },
  card: { maxWidth: '420px', width: '100%', display: 'grid', gap: tokens.spacingVerticalL, padding: tokens.spacingHorizontalXXL, boxSizing: 'border-box' },
  mark: { width: '40px', height: '40px' },
  form: { display: 'grid', gap: tokens.spacingVerticalM },
  error: { color: tokens.colorPaletteRedForeground1 },
  row: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** The fewest characters a password may have: the host's default (Prism:Studio:Identity:MinimumPasswordLength), which it checks again. */
export const minimumPasswordLength = 12;

/** The deployment's sign-in options, read once; the read also issues the forgery token of an anonymous visitor. */
export function useAuthOptions() {
  return useQuery({
    queryKey: key(outsideWorkspace, 'me', 'sign-in-options'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/auth/options', { signal })).data as AuthOptions,
    staleTime: Infinity,
  });
}

/** A page of its own before sign-in: the mark, the heading and the page's title. */
export function AuthFrame({ title, children }: { title: string; children: ReactNode }) {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  useEffect(() => { document.title = t('page.documentTitle', { title }); }, [t, title]);
  return (
    <main className={styles.root}>
      <Card className={styles.card}>
        <img src="/prism.svg" alt="" className={styles.mark} />
        <Title3 as="h1">{title}</Title3>
        {children}
      </Card>
    </main>
  );
}

/** A link to another page of the client, styled as Fluent's and followed by the router (a modified click opens it as the browser would). */
export function PageLink({ to, children }: { to: string; children: ReactNode }) {
  const navigate = useNavigate();
  return (
    <Link href={to} onClick={(e: MouseEvent) => {
      if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
      e.preventDefault();
      void navigate(to);
    }}>
      {children}
    </Link>
  );
}

/** "Send the link again": the confirmation email of an address, answered alike whether or not it has an account to confirm. */
export function ResendLink({ email }: { email: string }) {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const problemText = useProblemText();
  const [state, setState] = useState<'idle' | 'busy' | 'sent' | { error: unknown }>('idle');
  const resend = async () => {
    setState('busy');
    try {
      await api.POST('/api/v1/auth/email/resend', { body: { email } });
      setState('sent');
    } catch (error) {
      setState({ error });
    }
  };
  if (state === 'sent') return <Text role="status">{t('emailLink.resent', { email })}</Text>;
  return (
    <>
      <Link as="button" type="button" disabled={state === 'busy' || email.trim() === ''} onClick={() => void resend()}>{t('emailLink.resend')}</Link>
      {typeof state === 'object' && <Text role="alert" className={styles.error}>{problemText(state.error)}</Text>}
    </>
  );
}

/** A problem's sentence, or its own detail when the client has no words for its code. */
export function useProblemText(): (error: unknown) => string {
  const { t } = useTranslation();
  return (error) => {
    const p = describeProblem(error);
    return p.text === null ? (p.detail ?? t('problem.internal')) : t(p.text, p.values);
  };
}

export interface PasswordFieldProps {
  label: string;
  value: string;
  onChange: (value: string) => void;
  autoComplete: 'current-password' | 'new-password';
  hint?: string;
  validationMessage?: string | null;
}

/** A password with Show, as sign-in has it. */
export function PasswordField({ label, value, onChange, autoComplete, hint, validationMessage }: PasswordFieldProps) {
  const { t } = useTranslation();
  const [shown, setShown] = useState(false);
  return (
    <Field label={label} hint={hint ?? null} validationMessage={validationMessage ?? null} required>
      <Input type={shown ? 'text' : 'password'} autoComplete={autoComplete} value={value} onChange={(_, d) => onChange(d.value)}
        contentAfter={
          <Button appearance="transparent" size="small" icon={shown ? <EyeOffRegular /> : <EyeRegular />} aria-pressed={shown}
            onClick={() => setShown((v) => !v)}>
            {shown ? t('signIn.hide') : t('signIn.show')}
          </Button>
        } />
    </Field>
  );
}

/** A refusal: the sentences placed on the form's fields, and the rest in words under the form. */
export interface Refusal {
  code: string;
  fields: Record<string, string>;
  message: string | null;
}

/**
 * The form's refusal state. `show` places each field error the server names on a field the form has (and what the caller places itself),
 * and says the rest in words; a refusal whose every error is placed on a field says nothing more.
 */
export function useRefusal(fields: readonly string[]) {
  const problemText = useProblemText();
  const [refusal, setRefusal] = useState<Refusal | null>(null);
  return {
    refusal,
    field: (name: string): string | null => refusal?.fields[name] ?? null,
    clear: () => setRefusal(null),
    /** The client's own findings, on their fields. */
    place: (onFields: Record<string, string>) => setRefusal({ code: 'client', fields: onFields, message: null }),
    show: (error: unknown, placed: Record<string, string> = {}) => {
      const p = describeProblem(error);
      const onFields: Record<string, string> = { ...placed };
      const rest: string[] = [];
      for (const f of fieldProblems(error)) {
        if (fields.includes(f.field)) onFields[f.field] ??= f.message;
        else rest.push(f.message);
      }
      const text = problemText(error);
      setRefusal({ code: p.code, fields: onFields, message: rest[0] ?? (Object.keys(onFields).length > 0 ? null : text) });
    },
  };
}

/** The client's own check of a new password, before the host's: its length, in words, or undefined when it is long enough. */
export function usePasswordCheck(): (password: string) => string | undefined {
  const { t } = useTranslation();
  return (password) => (password.length < minimumPasswordLength ? t('signUp.passwordShort', { n: minimumPasswordLength }) : undefined);
}
