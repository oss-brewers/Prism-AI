// Sign-in (design 12, section 6.1; L08, section 1.1): a password with Show, a passkey, one button for each identity provider the deployment
// trusts, the second factor when it is required, and "Forgot password". The same message for an unknown account and a wrong password; the
// delay after repeated failures counts down; the return address is kept. In single tenancy mode the page is skipped.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { EyeOffRegular, EyeRegular, KeyRegular, PersonPasskeyRegular } from '@fluentui/react-icons';
import { useEffect, useId, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate, useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { AuthOptions, Me, PasskeyOptions, SignInResult } from '@/api/pending';
import { describeProblem } from '@/lib/problemMessages';
import { safeReturn } from '@/lib/returnTo';
import { getAssertion, passkeysSupported, wasDismissed } from '@/lib/webauthn';
import { Button, Card, Divider, Field, Input, Link, makeStyles, Text, Title3, tokens } from '@/ui/primitives';
import { SkeletonBlock, useDelayed } from '@/ui/States';
import { PageLink, ResendLink } from './AuthFrame';

const useStyles = makeStyles({
  root: { display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground2 },
  card: { maxWidth: '420px', width: '100%', display: 'grid', gap: tokens.spacingVerticalL, padding: tokens.spacingHorizontalXXL, boxSizing: 'border-box' },
  mark: { width: '40px', height: '40px' },
  form: { display: 'grid', gap: tokens.spacingVerticalM },
  error: { color: tokens.colorPaletteRedForeground1 },
  row: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  wide: { width: '100%' },
});

type Step = { kind: 'credentials' } | { kind: 'second'; methods: string[] } | { kind: 'forgot' } | { kind: 'sent'; email: string };

function isSecondFactor(result: SignInResult): result is Extract<SignInResult, { mfaRequired: true }> {
  return 'mfaRequired' in result && result.mfaRequired;
}

/** A refusal in words, counting down when Studio asks to wait. */
function useRefusal() {
  const { t } = useTranslation();
  const [refusal, setRefusal] = useState<{ code: string; text: string; waitUntil: number } | null>(null);
  const [now, setNow] = useState(() => Date.now());
  const waiting = refusal !== null && refusal.waitUntil > now;
  useEffect(() => {
    if (!waiting) return undefined;
    const timer = setTimeout(() => setNow(Date.now()), 1000);
    return () => clearTimeout(timer);
  }, [waiting, now]);
  const seconds = refusal === null ? 0 : Math.max(0, Math.ceil((refusal.waitUntil - now) / 1000));
  return {
    message: refusal === null ? null : seconds > 0 ? t('signIn.wait', { n: seconds }) : refusal.text,
    code: refusal?.code,
    waiting,
    clear: () => setRefusal(null),
    show: (error: unknown) => {
      const p = describeProblem(error);
      const text = p.code === 'studio.auth.sign_in_failed' ? t('signIn.failed') : p.text === null ? (p.detail ?? t('problem.internal')) : t(p.text, p.values);
      const started = Date.now();
      setNow(started);
      setRefusal({ code: p.code, text, waitUntil: started + (p.retryAfterSeconds ?? 0) * 1000 });
    },
  };
}

export default function SignInPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const [params] = useSearchParams();
  const target = safeReturn(params.get('return'));
  const [step, setStep] = useState<Step>(() => (params.get('step') === 'forgot' ? { kind: 'forgot' } : { kind: 'credentials' }));
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [code, setCode] = useState('');
  const [recovery, setRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const refusal = useRefusal();
  const errorId = useId();

  const options = useQuery({
    queryKey: key(outsideWorkspace, 'me', 'sign-in-options'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/auth/options', { signal })).data as AuthOptions,
    staleTime: Infinity,
  });
  const loading = useDelayed(options.isPending);
  useEffect(() => { document.title = t('page.documentTitle', { title: t('signIn.title') }); }, [t]);

  const signedIn = (me: Me) => {
    client.setQueryData(key(outsideWorkspace, 'me'), me);
    void navigate(target, { replace: true });
  };
  const attempt = async (call: () => Promise<void>) => {
    setBusy(true);
    refusal.clear();
    try {
      await call();
    } catch (error) {
      if (!wasDismissed(error)) refusal.show(error);
    } finally {
      setBusy(false);
    }
  };

  const signIn = (e: FormEvent) => {
    e.preventDefault();
    void attempt(async () => {
      const result = (await api.POST('/api/v1/auth/sign-in', { body: { email, password } })).data as SignInResult;
      setPassword('');
      if (isSecondFactor(result)) setStep({ kind: 'second', methods: result.methods });
      else signedIn(result);
    });
  };
  const withPasskey = () => void attempt(async () => {
    const challenge = (await api.POST('/api/v1/auth/passkey/options', { body: email === '' ? {} : { email } })).data as PasskeyOptions;
    const assertion = await getAssertion(challenge);
    signedIn((await api.POST('/api/v1/auth/passkey', { body: { assertion } })).data as Me);
  });
  const secondFactor = (e: FormEvent) => {
    e.preventDefault();
    void attempt(async () => {
      signedIn((await api.POST('/api/v1/auth/mfa', { body: { method: recovery ? 'recovery' : 'totp', code: code.trim() } })).data as Me);
    });
  };
  const secondWithPasskey = () => void attempt(async () => {
    const challenge = (await api.POST('/api/v1/auth/passkey/options', { body: {} })).data as PasskeyOptions;
    const assertion = await getAssertion(challenge);
    signedIn((await api.POST('/api/v1/auth/mfa', { body: { method: 'passkey', assertion } })).data as Me);
  });
  const forgot = (e: FormEvent) => {
    e.preventDefault();
    void attempt(async () => {
      await api.POST('/api/v1/auth/forgot-password', { body: { email } });
      setStep({ kind: 'sent', email });
    });
  };

  if (options.data?.tenancy === 'single') return <Navigate to={target} replace />;

  const error = refusal.message !== null && <Text id={errorId} role="alert" className={styles.error}>{refusal.message}</Text>;
  const passkeys = options.data?.passkeys === true && passkeysSupported();

  return (
    <main className={styles.root}>
      <Card className={styles.card}>
        <img src="/prism.svg" alt="" className={styles.mark} />
        {step.kind === 'credentials' && (
          <>
            <Title3 as="h1">{t('signIn.title')}</Title3>
            {options.isPending && loading && <SkeletonBlock lines={4} label={t('app.loading')} />}
            {options.data && (
              <>
                {options.data.password && (
                  <form className={styles.form} onSubmit={signIn} aria-label={t('signIn.title')} noValidate>
                    <Field label={t('signIn.email')} required>
                      <Input type="email" autoComplete="username webauthn" value={email} onChange={(_, d) => setEmail(d.value)} />
                    </Field>
                    <Field label={t('signIn.password')} required>
                      <Input type={showPassword ? 'text' : 'password'} autoComplete="current-password" value={password}
                        onChange={(_, d) => setPassword(d.value)} aria-describedby={refusal.message === null ? undefined : errorId}
                        contentAfter={
                          <Button appearance="transparent" size="small" icon={showPassword ? <EyeOffRegular /> : <EyeRegular />}
                            aria-pressed={showPassword} onClick={() => setShowPassword((v) => !v)}>
                            {showPassword ? t('signIn.hide') : t('signIn.show')}
                          </Button>
                        } />
                    </Field>
                    {error}
                    {refusal.code === 'studio.auth.email_unconfirmed' && <ResendLink key={email} email={email.trim()} />}
                    <Button type="submit" appearance="primary" disabled={busy || refusal.waiting || email === '' || password === ''}>{t('signIn.submit')}</Button>
                    <div className={styles.row}>
                      <Link as="button" type="button" onClick={() => { refusal.clear(); setStep({ kind: 'forgot' }); }}>{t('signIn.forgot')}</Link>
                    </div>
                  </form>
                )}
                {(passkeys || options.data.providers.length > 0) && <Divider>{t('signIn.or')}</Divider>}
                {passkeys && (
                  <Button className={styles.wide} icon={<PersonPasskeyRegular />} onClick={withPasskey} disabled={busy || refusal.waiting}>{t('signIn.passkey')}</Button>
                )}
                {options.data.providers.map((p) => (
                  <Button key={p.id} className={styles.wide} as="a" icon={<KeyRegular />}
                    href={`/api/v1/auth/oidc/${encodeURIComponent(p.id)}?return=${encodeURIComponent(target)}`}>
                    {t('signIn.provider', { name: p.name })}
                  </Button>
                ))}
                {!options.data.password && error}
                {options.data.registration === 'open' && (
                  <Text>{t('signIn.noAccount')} <PageLink to={target === '/' ? '/sign-up' : `/sign-up?return=${encodeURIComponent(target)}`}>{t('signIn.createAccount')}</PageLink></Text>
                )}
                {options.data.bootstrap !== false && (
                  <Text size={200}>{t('signIn.firstTime')} <PageLink to="/setup">{t('signIn.setUp')}</PageLink></Text>
                )}
              </>
            )}
            {options.isError && <Text role="alert" className={styles.error}>{t('problem.unreachable')}</Text>}
          </>
        )}
        {step.kind === 'second' && (
          <form className={styles.form} onSubmit={secondFactor} aria-label={t('signIn.secondTitle')} noValidate>
            <Title3 as="h1">{t('signIn.secondTitle')}</Title3>
            <Text>{recovery ? t('signIn.recoveryIntro') : t('signIn.secondIntro')}</Text>
            <Field label={recovery ? t('signIn.recoveryCode') : t('signIn.code')} required>
              <Input value={code} onChange={(_, d) => setCode(d.value)} autoComplete="one-time-code" inputMode={recovery ? 'text' : 'numeric'} />
            </Field>
            {error}
            <Button type="submit" appearance="primary" disabled={busy || refusal.waiting || code.trim() === ''}>{t('signIn.verify')}</Button>
            <div className={styles.row}>
              {step.methods.includes('passkey') && passkeysSupported() && (
                <Link as="button" type="button" onClick={secondWithPasskey}>{t('signIn.usePasskey')}</Link>
              )}
              {step.methods.includes('recovery') && (
                <Link as="button" type="button" onClick={() => { setCode(''); setRecovery((r) => !r); }}>
                  {recovery ? t('signIn.useCode') : t('signIn.useRecovery')}
                </Link>
              )}
            </div>
          </form>
        )}
        {step.kind === 'forgot' && (
          <form className={styles.form} onSubmit={forgot} aria-label={t('signIn.forgotTitle')} noValidate>
            <Title3 as="h1">{t('signIn.forgotTitle')}</Title3>
            <Text>{t('signIn.forgotIntro')}</Text>
            <Field label={t('signIn.email')} required>
              <Input type="email" autoComplete="username" value={email} onChange={(_, d) => setEmail(d.value)} />
            </Field>
            {error}
            <Button type="submit" appearance="primary" disabled={busy || email === ''}>{t('signIn.sendLink')}</Button>
            <Link as="button" type="button" onClick={() => setStep({ kind: 'credentials' })}>{t('signIn.back')}</Link>
          </form>
        )}
        {step.kind === 'sent' && (
          <>
            <Title3 as="h1">{t('signIn.sentTitle')}</Title3>
            <Text role="status">{t('signIn.sent', { email: step.email })}</Text>
            <Link as="button" type="button" onClick={() => setStep({ kind: 'credentials' })}>{t('signIn.back')}</Link>
          </>
        )}
      </Card>
    </main>
  );
}
