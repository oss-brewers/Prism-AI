// The first administrator (L08, section 1.1; FR-ID-006): while no account exists, the person who installed Studio gives the one-time code
// the host printed to its log, their name, address and password. Studio makes the account, its address confirmed, and does not sign it in:
// the page then signs in with the same address and password and goes on to the workspaces, where the first one is created.
import { useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { SignInResult } from '@/api/pending';
import { isApiError } from '@/api/problems';
import { Button, Field, Input, Text } from '@/ui/primitives';
import { AuthFrame, minimumPasswordLength, PageLink, PasswordField, useAuthOptions, useAuthStyles, usePasswordCheck, useRefusal } from './AuthFrame';

const fields = ['code', 'displayName', 'email', 'password'] as const;
const afterwards = `/sign-in?return=${encodeURIComponent('/workspaces')}`;

export default function SetupPage() {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const navigate = useNavigate();
  const client = useQueryClient();
  const options = useAuthOptions();
  const checkPassword = usePasswordCheck();
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const refusal = useRefusal(fields);
  const over = refusal.refusal?.code === 'studio.auth.bootstrap_unavailable' || options.data?.bootstrap === false;

  const signIn = async () => {
    // The account exists; signing in with it is the last step, and a refusal there leaves the sign-in page to finish.
    try {
      const result = (await api.POST('/api/v1/auth/sign-in', { body: { email: email.trim(), password } })).data as SignInResult;
      if ('mfaRequired' in result) {
        void navigate(afterwards, { replace: true });
        return;
      }
      client.setQueryData(key(outsideWorkspace, 'me'), result);
      void navigate('/workspaces', { replace: true });
    } catch {
      void navigate(afterwards, { replace: true });
    }
  };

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
        await api.POST('/api/v1/auth/bootstrap', { body: { code: code.trim(), email: email.trim(), password, displayName: name.trim() } });
      } catch (error) {
        refusal.show(error, isApiError(error, 'studio.auth.bootstrap_code_invalid') ? { code: t('problem.bootstrapCodeInvalid') } : {});
        setBusy(false);
        return;
      }
      await signIn();
    })();
  };

  if (over) {
    return (
      <AuthFrame title={t('bootstrap.title')}>
        <Text role="alert">{t('problem.bootstrapUnavailable')}</Text>
        <PageLink to="/sign-in">{t('signIn.back')}</PageLink>
      </AuthFrame>
    );
  }

  return (
    <AuthFrame title={t('bootstrap.title')}>
      <Text>{t('bootstrap.intro')}</Text>
      <form className={styles.form} onSubmit={submit} aria-label={t('bootstrap.title')} noValidate>
        <Field label={t('bootstrap.code')} hint={t('bootstrap.codeHint')} validationMessage={refusal.field('code')} required>
          <Input value={code} onChange={(_, d) => setCode(d.value)} autoComplete="off" spellCheck={false} />
        </Field>
        <Field label={t('signUp.name')} validationMessage={refusal.field('displayName')} required>
          <Input value={name} onChange={(_, d) => setName(d.value)} autoComplete="name" />
        </Field>
        <Field label={t('signIn.email')} validationMessage={refusal.field('email')} required>
          <Input type="email" value={email} onChange={(_, d) => setEmail(d.value)} autoComplete="username" />
        </Field>
        <PasswordField label={t('signIn.password')} value={password} onChange={setPassword} autoComplete="new-password"
          hint={t('signUp.passwordHint', { n: minimumPasswordLength })} validationMessage={refusal.field('password')} />
        {refusal.refusal?.message != null && <Text role="alert" className={styles.error}>{refusal.refusal.message}</Text>}
        <Button type="submit" appearance="primary"
          disabled={busy || options.isPending || code.trim() === '' || name.trim() === '' || email.trim() === '' || password === ''}>
          {t('bootstrap.submit')}
        </Button>
      </form>
      <PageLink to="/sign-in">{t('signIn.back')}</PageLink>
    </AuthFrame>
  );
}
