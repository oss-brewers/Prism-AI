import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState, type SubmitEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useSearchParams } from 'react-router';

import { validation } from '@/components';
import {
  fieldErrors,
  messageOf,
  useAcceptInvitation,
  useBootstrap,
  useRegister,
  useRequestPasswordReset,
  useResetPassword,
  useSession,
  useSignIn,
} from '@/api/hooks';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    maxWidth: '420px',
    margin: '0 auto',
    padding: tokens.spacingHorizontalXXL,
  },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
});

/** The frame of an authentication page: a title, the form, and a message of the last failure or success. */
function AuthFrame({
  title,
  children,
  error,
  notice,
}: {
  readonly title: string;
  readonly children: ReactNode;
  readonly error?: string | undefined;
  readonly notice?: string | undefined;
}) {
  const styles = useStyles();
  return (
    <main className={styles.page}>
      <Title2 as="h1">{title}</Title2>
      {error ? (
        <MessageBar intent="error">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      ) : null}
      {notice ? (
        <MessageBar intent="success">
          <MessageBarBody>{notice}</MessageBarBody>
        </MessageBar>
      ) : null}
      {children}
    </main>
  );
}

/** The text fields of a form, kept together with their server-side field errors. */
function useFields<T extends Record<string, string>>(initial: T) {
  const [values, setValues] = useState(initial);
  const bind = (name: keyof T & string) => ({
    value: values[name],
    onChange: (_: unknown, data: { value: string }) => {
      setValues((current) => ({ ...current, [name]: data.value }));
    },
  });
  return { values, bind };
}

/** Sign in with an email address and a password; then to where the user was going. */
export function SignInPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const signIn = useSignIn();
  const { values, bind } = useFields({ email: '', password: '' });
  const errors = fieldErrors(signIn.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    signIn.mutate(values, { onSuccess: () => void navigate(search.get('returnTo') ?? '/') });
  };

  return (
    <AuthFrame
      title={t('signIn.title')}
      error={signIn.error && Object.keys(errors).length === 0 ? messageOf(signIn.error) : undefined}
    >
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('fields.email')} required {...validation(errors.email)}>
          <Input type="email" autoComplete="username" {...bind('email')} />
        </Field>
        <Field label={t('fields.password')} required {...validation(errors.password)}>
          <Input type="password" autoComplete="current-password" {...bind('password')} />
        </Field>
        <Button type="submit" appearance="primary" disabled={signIn.isPending}>
          {signIn.isPending ? t('signIn.busy') : t('signIn.submit')}
        </Button>
      </form>
      <RouterLink to="/forgot-password">{t('signIn.forgot')}</RouterLink>
      <RouterLink to="/register">{t('signIn.register')}</RouterLink>
    </AuthFrame>
  );
}

/** Register an account, where registration is open or by invitation. */
export function RegisterPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const [search] = useSearchParams();
  const register = useRegister();
  const { values, bind } = useFields({ email: '', password: '', displayName: '' });
  const errors = fieldErrors(register.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    register.mutate({ ...values, invitationToken: search.get('invitation') });
  };

  return (
    <AuthFrame
      title={t('register.title')}
      error={register.error && Object.keys(errors).length === 0 ? messageOf(register.error) : undefined}
      notice={register.isSuccess ? t('register.done') : undefined}
    >
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('fields.displayName')} required {...validation(errors.displayName)}>
          <Input autoComplete="name" {...bind('displayName')} />
        </Field>
        <Field label={t('fields.email')} required {...validation(errors.email)}>
          <Input type="email" autoComplete="email" {...bind('email')} />
        </Field>
        <Field label={t('fields.password')} required {...validation(errors.password)}>
          <Input type="password" autoComplete="new-password" {...bind('password')} />
        </Field>
        <Button type="submit" appearance="primary" disabled={register.isPending}>
          {t('register.submit')}
        </Button>
      </form>
    </AuthFrame>
  );
}

/** Create the first platform administrator with the code the host printed. */
export function BootstrapPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const navigate = useNavigate();
  const bootstrap = useBootstrap();
  const { values, bind } = useFields({ code: '', email: '', password: '', displayName: '' });
  const errors = fieldErrors(bootstrap.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    bootstrap.mutate(values, { onSuccess: () => void navigate('/sign-in') });
  };

  return (
    <AuthFrame
      title={t('bootstrap.title')}
      error={bootstrap.error && Object.keys(errors).length === 0 ? messageOf(bootstrap.error) : undefined}
    >
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('fields.code')} hint={t('bootstrap.codeHint')} required>
          <Input autoComplete="off" {...bind('code')} />
        </Field>
        <Field label={t('fields.displayName')} required {...validation(errors.displayName)}>
          <Input {...bind('displayName')} />
        </Field>
        <Field label={t('fields.email')} required {...validation(errors.email)}>
          <Input type="email" {...bind('email')} />
        </Field>
        <Field label={t('fields.password')} required {...validation(errors.password)}>
          <Input type="password" autoComplete="new-password" {...bind('password')} />
        </Field>
        <Button type="submit" appearance="primary" disabled={bootstrap.isPending}>
          {t('bootstrap.submit')}
        </Button>
      </form>
    </AuthFrame>
  );
}

/** Ask for a reset link by email. */
export function ForgotPasswordPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const request = useRequestPasswordReset();
  const { values, bind } = useFields({ email: '' });

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    request.mutate(values);
  };

  return (
    <AuthFrame
      title={t('forgot.title')}
      error={request.error ? messageOf(request.error) : undefined}
      notice={request.isSuccess ? t('forgot.done') : undefined}
    >
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('fields.email')} required>
          <Input type="email" autoComplete="email" {...bind('email')} />
        </Field>
        <Button type="submit" appearance="primary" disabled={request.isPending}>
          {t('forgot.submit')}
        </Button>
      </form>
    </AuthFrame>
  );
}

/** Set a new password with the token of the reset email. */
export function ResetPasswordPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const reset = useResetPassword();
  const { values, bind } = useFields({ newPassword: '' });
  const errors = fieldErrors(reset.error);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    reset.mutate(
      { token: search.get('token') ?? '', newPassword: values.newPassword },
      { onSuccess: () => void navigate('/sign-in') },
    );
  };

  return (
    <AuthFrame
      title={t('reset.title')}
      error={reset.error && Object.keys(errors).length === 0 ? messageOf(reset.error) : undefined}
    >
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field label={t('fields.newPassword')} required {...validation(errors.newPassword)}>
          <Input type="password" autoComplete="new-password" {...bind('newPassword')} />
        </Field>
        <Button type="submit" appearance="primary" disabled={reset.isPending}>
          {t('reset.submit')}
        </Button>
      </form>
    </AuthFrame>
  );
}

/** Accept the invitation of the link, once signed in with the invited address. */
export function AcceptInvitationPage() {
  const { t } = useTranslation('auth');
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const session = useSession();
  const accept = useAcceptInvitation();
  const token = search.get('token') ?? '';

  if (session.data === null) {
    return (
      <AuthFrame title={t('invitation.title')}>
        <RouterLink to={`/sign-in?returnTo=${encodeURIComponent(`/accept-invitation?token=${token}`)}`}>
          {t('invitation.signInFirst')}
        </RouterLink>
      </AuthFrame>
    );
  }

  return (
    <AuthFrame title={t('invitation.title')} error={accept.error ? messageOf(accept.error) : undefined}>
      <Button
        appearance="primary"
        disabled={accept.isPending || session.isLoading}
        onClick={() => {
          accept.mutate(token, { onSuccess: () => void navigate('/') });
        }}
      >
        {t('invitation.accept')}
      </Button>
    </AuthFrame>
  );
}
