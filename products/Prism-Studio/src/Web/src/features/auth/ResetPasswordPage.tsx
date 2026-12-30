// The link of the password reset email (L08, section 1.1): /reset-password?token=…. A new password with Show; Studio sets it once and ends
// every session of the account, so the page then offers sign-in. A link that has expired or was used already says so and offers a new one.
import { useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import { Button, Text } from '@/ui/primitives';
import { AuthFrame, minimumPasswordLength, PageLink, PasswordField, useAuthOptions, useAuthStyles, usePasswordCheck, useRefusal } from './AuthFrame';

const fields = ['newPassword'] as const;

export default function ResetPasswordPage() {
  const { t } = useTranslation();
  const styles = useAuthStyles();
  const client = useQueryClient();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const options = useAuthOptions();
  const checkPassword = usePasswordCheck();
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);
  const refusal = useRefusal(fields);
  const expired = token === '' || refusal.refusal?.code === 'studio.auth.token_invalid';

  const submit = (e: FormEvent) => {
    e.preventDefault();
    const short = checkPassword(password);
    if (short !== undefined) {
      refusal.place({ newPassword: short });
      return;
    }
    void (async () => {
      setBusy(true);
      refusal.clear();
      try {
        await api.POST('/api/v1/auth/password/reset', { body: { token, newPassword: password } });
        setPassword('');
        // Every session of the account has ended, this browser's too if it had one.
        client.removeQueries({ queryKey: key(outsideWorkspace, 'me'), exact: true });
        setDone(true);
      } catch (error) {
        refusal.show(error);
      } finally {
        setBusy(false);
      }
    })();
  };

  if (done) {
    return (
      <AuthFrame title={t('emailLink.resetDoneTitle')}>
        <Text role="status">{t('emailLink.resetDone')}</Text>
        <PageLink to="/sign-in">{t('emailLink.toSignIn')}</PageLink>
      </AuthFrame>
    );
  }
  if (expired) {
    return (
      <AuthFrame title={t('signIn.forgotTitle')}>
        <Text role="alert" className={styles.error}>{t('problem.tokenInvalid')}</Text>
        <PageLink to="/sign-in?step=forgot">{t('emailLink.askAgain')}</PageLink>
      </AuthFrame>
    );
  }
  return (
    <AuthFrame title={t('emailLink.resetTitle')}>
      <form className={styles.form} onSubmit={submit} aria-label={t('emailLink.resetTitle')} noValidate>
        <PasswordField label={t('emailLink.newPassword')} value={password} onChange={setPassword} autoComplete="new-password"
          hint={t('signUp.passwordHint', { n: minimumPasswordLength })} validationMessage={refusal.field('newPassword')} />
        {refusal.refusal?.message != null && <Text role="alert" className={styles.error}>{refusal.refusal.message}</Text>}
        <Button type="submit" appearance="primary" disabled={busy || options.isPending || password === ''}>{t('emailLink.resetSubmit')}</Button>
      </form>
      <PageLink to="/sign-in">{t('signIn.back')}</PageLink>
    </AuthFrame>
  );
}
