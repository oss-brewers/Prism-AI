// The link of the confirmation email (FR-ID-004): /confirm-email?token=…. The page confirms the address as it opens, once, and then offers
// sign-in; a link that has expired or was used already says so and sends a new one to the address the person gives.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { Button, Field, Input, Text } from '@/ui/primitives';
import { SkeletonBlock } from '@/ui/States';
import { AuthFrame, PageLink, useAuthOptions, useAuthStyles, useProblemText } from './AuthFrame';

type State = { kind: 'confirming' } | { kind: 'confirmed' } | { kind: 'failed'; error: unknown };

export default function ConfirmEmailPage() {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const problemText = useProblemText();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const options = useAuthOptions();
  const [state, setState] = useState<State>(() => (token === '' ? { kind: 'failed', error: null } : { kind: 'confirming' }));
  const started = useRef(false);

  // Once the options are read (which hands this browser its forgery token), the token is sent once, even when React runs the effect twice.
  const ready = !options.isPending;
  useEffect(() => {
    if (!ready || started.current || token === '') return;
    started.current = true;
    api.POST('/api/v1/auth/email/confirm', { body: { token } }).then(
      () => setState({ kind: 'confirmed' }),
      (error: unknown) => setState({ kind: 'failed', error }),
    );
  }, [ready, token]);

  if (state.kind === 'confirming') {
    return (
      <AuthFrame title={t('emailLink.confirmTitle')}>
        <SkeletonBlock lines={2} label={t('emailLink.confirming')} />
      </AuthFrame>
    );
  }
  if (state.kind === 'confirmed') {
    return (
      <AuthFrame title={t('emailLink.confirmedTitle')}>
        <Text role="status">{t('emailLink.confirmed')}</Text>
        <PageLink to="/sign-in">{t('emailLink.toSignIn')}</PageLink>
      </AuthFrame>
    );
  }
  return (
    <AuthFrame title={t('emailLink.confirmTitle')}>
      <Text role="alert" className={styles.error}>{state.error === null ? t('problem.tokenInvalid') : problemText(state.error)}</Text>
      <ResendForm />
      <PageLink to="/sign-in">{t('signIn.back')}</PageLink>
    </AuthFrame>
  );
}

/** A new confirmation link, sent to the address given; the answer is the same whether or not it has an account to confirm. */
function ResendForm() {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const problemText = useProblemText();
  const [email, setEmail] = useState('');
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    void (async () => {
      setBusy(true);
      setError(null);
      try {
        await api.POST('/api/v1/auth/email/resend', { body: { email: email.trim() } });
        setSent(email.trim());
      } catch (failure) {
        setError(failure);
      } finally {
        setBusy(false);
      }
    })();
  };
  if (sent !== null) return <Text role="status">{t('emailLink.resent', { email: sent })}</Text>;
  return (
    <form className={styles.form} onSubmit={submit} aria-label={t('emailLink.newLink')} noValidate>
      <Text>{t('emailLink.newLinkIntro')}</Text>
      <Field label={t('signIn.email')} required>
        <Input type="email" autoComplete="username" value={email} onChange={(_, d) => setEmail(d.value)} />
      </Field>
      {error !== null && <Text role="alert" className={styles.error}>{problemText(error)}</Text>}
      <Button type="submit" appearance="primary" disabled={busy || email.trim() === ''}>{t('emailLink.newLink')}</Button>
    </form>
  );
}
