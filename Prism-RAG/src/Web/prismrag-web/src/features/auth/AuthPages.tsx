import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Text,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState, type SubmitEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useNavigate, useSearchParams } from 'react-router';

import { ApiError } from '@prismrag/client';

import { validation } from '@/components';
import {
  externalSignInUrl,
  fieldErrors,
  messageOf,
  useAcceptInvitation,
  useBootstrap,
  useConfirmEmail,
  useExternalProviders,
  useRegister,
  useRequestPasswordReset,
  useResendConfirmation,
  useResetPassword,
  useSession,
  useSignIn,
} from '@/api/hooks';
import { usePasskeySecondFactor, useSecondFactorMethods, useVerifySecondFactor } from '@/api/mfa';
import { passkeysSupported } from '@/lib/webauthn';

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
  providers: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
});

/** The codes a sign-in through a provider comes back to the sign-in page with, and the message of each. */
const externalErrors = {
  'auth.external_email_unverified': 'external.errors.auth_external_email_unverified',
  'auth.external_state_invalid': 'external.errors.auth_external_state_invalid',
  'auth.external_failed': 'external.errors.auth_external_failed',
  'auth.external_provider_unknown': 'external.errors.auth_external_provider_unknown',
  'auth.registration_closed': 'external.errors.auth_registration_closed',
} as const;

function externalErrorKey(code: string) {
  return Object.hasOwn(externalErrors, code)
    ? externalErrors[code as keyof typeof externalErrors]
    : ('external.errors.other' as const);
}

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

/**
 * Sign in with an email address and a password, or through a configured identity provider (FR-ID-003); then to where
 * the user was going. A provider sends the browser back here with the code of its error, which the page explains; an
 * address that waits for confirmation can ask for a new link (FR-ID-004).
 */
export function SignInPage() {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const signIn = useSignIn();
  const providers = useExternalProviders();
  const resend = useResendConfirmation();
  const { values, bind } = useFields({ email: '', password: '' });
  const errors = fieldErrors(signIn.error);
  const returnTo = search.get('returnTo');
  const externalError = search.get('error');
  const unconfirmed = signIn.error instanceof ApiError && signIn.error.code === 'auth.email_unconfirmed';

  // A right password for an account with a second factor, or a provider's sign-in of one, waits for the second factor.
  const secondFactor =
    (signIn.error instanceof ApiError && signIn.error.code === 'auth.second_factor_required') ||
    search.get('step') === 'second-factor';
  if (secondFactor) {
    return (
      <SecondFactorStep
        onDone={() => void navigate(returnTo ?? '/')}
        onRestart={() => {
          signIn.reset();
          void navigate('/sign-in');
        }}
      />
    );
  }

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    signIn.mutate(values, { onSuccess: () => void navigate(returnTo ?? '/') });
  };

  const error =
    signIn.error && Object.keys(errors).length === 0
      ? messageOf(signIn.error)
      : externalError
        ? t(externalErrorKey(externalError))
        : undefined;

  return (
    <AuthFrame title={t('signIn.title')} error={error} notice={resend.isSuccess ? t('confirm.resent') : undefined}>
      {unconfirmed ? (
        <Button
          appearance="secondary"
          disabled={resend.isPending}
          onClick={() => {
            resend.mutate(values.email);
          }}
        >
          {t('confirm.resend')}
        </Button>
      ) : null}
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
      {providers.data && providers.data.length > 0 ? (
        <nav className={styles.providers} aria-label={t('external.label')}>
          {providers.data.map((provider) => (
            <Button key={provider.id} as="a" href={externalSignInUrl(provider.id, returnTo)}>
              {t('external.continue', { name: provider.displayName })}
            </Button>
          ))}
        </nav>
      ) : null}
      <RouterLink to="/forgot-password">{t('signIn.forgot')}</RouterLink>
      <RouterLink to="/register">{t('signIn.register')}</RouterLink>
    </AuthFrame>
  );
}

/**
 * The second step of signing in to an account with a second factor (FR-ID-005): the authenticator app's code, a
 * recovery code, or a passkey, as the account has them. A sign-in that waited too long starts again.
 */
function SecondFactorStep({ onDone, onRestart }: { readonly onDone: () => void; readonly onRestart: () => void }) {
  const { t } = useTranslation('auth');
  const styles = useStyles();
  const methods = useSecondFactorMethods(true);
  const verify = useVerifySecondFactor();
  const passkey = usePasskeySecondFactor();
  const [recovery, setRecovery] = useState(false);
  const [code, setCode] = useState('');
  const available = methods.data ?? [];
  const expired =
    (methods.error instanceof ApiError && methods.error.code === 'auth.second_factor_expired') ||
    (verify.error instanceof ApiError && verify.error.code === 'auth.second_factor_expired');
  const failure = verify.error ?? passkey.error;
  const error = expired ? t('secondFactor.expired') : failure ? t('secondFactor.invalid') : undefined;
  const byCode = available.includes('totp') && !recovery;

  return (
    <AuthFrame title={t('secondFactor.title')} error={error}>
      {expired ? (
        <Button appearance="primary" onClick={onRestart}>
          {t('secondFactor.restart')}
        </Button>
      ) : (
        <>
          <Text as="p">{t('secondFactor.explain')}</Text>
          {available.includes('passkey') && passkeysSupported() ? (
            <Button
              appearance={byCode || recovery ? 'secondary' : 'primary'}
              disabled={passkey.isPending}
              onClick={() => {
                passkey.mutate(undefined, { onSuccess: onDone });
              }}
            >
              {t('secondFactor.passkey')}
            </Button>
          ) : null}
          {byCode || recovery || !available.includes('passkey') ? (
            <form
              className={styles.form}
              noValidate
              onSubmit={(event: SubmitEvent) => {
                event.preventDefault();
                verify.mutate({ method: byCode ? 'totp' : 'recovery_code', code }, { onSuccess: onDone });
              }}
            >
              <Field label={byCode ? t('secondFactor.code') : t('secondFactor.recoveryCode')} required>
                <Input
                  autoComplete="one-time-code"
                  inputMode={byCode ? 'numeric' : 'text'}
                  value={code}
                  onChange={(_, data) => {
                    setCode(data.value);
                  }}
                />
              </Field>
              <Button type="submit" appearance="primary" disabled={code.trim().length === 0 || verify.isPending}>
                {t('secondFactor.submit')}
              </Button>
            </form>
          ) : null}
          {available.includes('recovery_code') ? (
            <Button
              appearance="subtle"
              onClick={() => {
                setRecovery(!recovery);
                setCode('');
              }}
            >
              {recovery ? t('secondFactor.useApp') : t('secondFactor.useRecovery')}
            </Button>
          ) : null}
        </>
      )}
    </AuthFrame>
  );
}

/** Confirms an address with the token of its email (FR-ID-004), then offers to sign in. */
export function ConfirmEmailPage() {
  const { t } = useTranslation('auth');
  const [search] = useSearchParams();
  const confirm = useConfirmEmail();
  const token = search.get('token') ?? '';

  return (
    <AuthFrame
      title={t('confirm.title')}
      error={confirm.error ? messageOf(confirm.error) : undefined}
      notice={confirm.isSuccess ? t('confirm.done') : undefined}
    >
      {confirm.isSuccess ? (
        <RouterLink to="/sign-in">{t('signIn.title')}</RouterLink>
      ) : (
        <Button
          appearance="primary"
          disabled={confirm.isPending || token.length === 0}
          onClick={() => {
            confirm.mutate(token);
          }}
        >
          {t('confirm.submit')}
        </Button>
      )}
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
