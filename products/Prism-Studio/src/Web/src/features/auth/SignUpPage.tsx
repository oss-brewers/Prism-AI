// Creating an account (L08, section 1.1; FR-ID-004): a name, an address and a password, with the token of an invitation when the person
// came from one, which registration by invitation only needs. Studio answers a new address and a taken one alike, and emails the address
// a link to confirm it when it sends email, so the page says what to do next either way and can send the link again.
import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { safeReturn } from '@/lib/returnTo';
import { Button, Field, Input, Text } from '@/ui/primitives';
import {
  AuthFrame, minimumPasswordLength, PageLink, PasswordField, ResendLink, useAuthOptions, useAuthStyles, usePasswordCheck, useRefusal,
} from './AuthFrame';

const fields = ['displayName', 'email', 'password'] as const;

export default function SignUpPage() {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const [params] = useSearchParams();
  const invitation = params.get('invitation');
  const target = safeReturn(params.get('return'), '');
  const signInPath = target === '' ? '/sign-in' : `/sign-in?return=${encodeURIComponent(target)}`;
  const options = useAuthOptions();
  const checkPassword = usePasswordCheck();
  const [name, setName] = useState('');
  const [email, setEmail] = useState(params.get('email') ?? '');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState<string | null>(null);
  const refusal = useRefusal(fields);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    const short = checkPassword(password);
    if (short !== undefined) {
      refusal.place({ password: short });
      return;
    }
    void (async () => {
      setBusy(true);
      refusal.clear();
      try {
        await api.POST('/api/v1/auth/register', {
          body: { displayName: name.trim(), email: email.trim(), password, ...(invitation ? { invitationToken: invitation } : {}) },
        });
        setPassword('');
        setSent(email.trim());
      } catch (error) {
        refusal.show(error);
      } finally {
        setBusy(false);
      }
    })();
  };

  if (sent !== null) {
    return (
      <AuthFrame title={t('signIn.sentTitle')}>
        <Text role="status">{t('signUp.sent', { email: sent })}</Text>
        <ResendLink email={sent} />
        <PageLink to={signInPath}>{t('signUp.toSignIn')}</PageLink>
      </AuthFrame>
    );
  }

  return (
    <AuthFrame title={invitation ? t('signUp.titleInvited') : t('signUp.title')}>
      {invitation && <Text>{t('signUp.invitedIntro')}</Text>}
      <form className={styles.form} onSubmit={submit} aria-label={t('signUp.title')} noValidate>
        <Field label={t('signUp.name')} hint={t('signUp.nameHint')} validationMessage={refusal.field('displayName')} required>
          <Input value={name} onChange={(_, d) => setName(d.value)} autoComplete="name" />
        </Field>
        <Field label={t('signIn.email')} validationMessage={refusal.field('email')} required>
          <Input type="email" value={email} onChange={(_, d) => setEmail(d.value)} autoComplete="username" />
        </Field>
        <PasswordField label={t('signIn.password')} value={password} onChange={setPassword} autoComplete="new-password"
          hint={t('signUp.passwordHint', { n: minimumPasswordLength })} validationMessage={refusal.field('password')} />
        {refusal.refusal?.message != null && <Text role="alert" className={styles.error}>{refusal.refusal.message}</Text>}
        <Button type="submit" appearance="primary" disabled={busy || options.isPending || name.trim() === '' || email.trim() === '' || password === ''}>
          {t('signUp.submit')}
        </Button>
      </form>
      <Text>
        {t('signUp.haveAccount')} <PageLink to={signInPath}>{t('signIn.submit')}</PageLink>
      </Text>
    </AuthFrame>
  );
}
