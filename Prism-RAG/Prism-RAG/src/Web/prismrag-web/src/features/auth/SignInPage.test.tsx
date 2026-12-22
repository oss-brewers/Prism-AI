import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, problem, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';

import {
  AcceptInvitationPage,
  BootstrapPage,
  ConfirmEmailPage,
  ForgotPasswordPage,
  RegisterPage,
  ResetPasswordPage,
  SignInPage,
} from './AuthPages';

const routes = [
  { path: '/sign-in', element: <SignInPage /> },
  { path: '/register', element: <RegisterPage /> },
  { path: '/bootstrap', element: <BootstrapPage /> },
  { path: '/forgot-password', element: <ForgotPasswordPage /> },
  { path: '/reset-password', element: <ResetPasswordPage /> },
  { path: '/confirm-email', element: <ConfirmEmailPage /> },
  { path: '/accept-invitation', element: <AcceptInvitationPage /> },
  { path: '/', element: <p>Home page</p> },
  { path: '/elsewhere', element: <p>Where I was going</p> },
];

describe('SignInPageTests', () => {
  it('renders idle without accessibility violations', async () => {
    signedIn(null);

    const { container } = renderRoutes(routes, '/sign-in');

    expect(screen.getByRole('button', { name: 'Sign in' })).toBeEnabled();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('signs in, sending the anti-forgery token, and goes where the user was going', async () => {
    signedIn(null);
    const requests = answer('post', '/api/v1/auth/sign-in', null, 204);

    renderRoutes(routes, '/sign-in?returnTo=%2Felsewhere');
    await userEvent.type(screen.getByLabelText(/Email address/), 'priya@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText('Where I was going')).toBeInTheDocument();
    expect(requests[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    expect(await requests[0]?.json()).toEqual({ email: 'priya@example.com', password: 'a long enough passphrase' });
  });

  it('shows the uniform error of a failed sign-in, and is busy while it runs', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/sign-in', async () => {
      await new Promise((resolve) => setTimeout(resolve, 50));
      return problem(401, 'auth.invalid_credentials', 'The email or the password is wrong.');
    });

    renderRoutes(routes, '/sign-in');
    await userEvent.type(screen.getByLabelText(/Email address/), 'priya@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'wrong');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('button', { name: 'Signing in…' })).toBeDisabled();
    expect(await screen.findByText('The email or the password is wrong.')).toBeInTheDocument();
  });

  it('offers each configured provider, which starts its sign-in and comes back where the user was going', async () => {
    signedIn(null);
    answer('get', '/api/v1/auth/external', [
      { id: 'corp', displayName: 'Contoso', kind: 'microsoft' },
      { id: 'github', displayName: 'GitHub', kind: 'github' },
    ]);

    const { container } = renderRoutes(routes, '/sign-in?returnTo=%2Felsewhere');

    const contoso = await screen.findByRole('link', { name: 'Continue with Contoso' });
    expect(contoso).toHaveAttribute('href', '/api/v1/auth/external/corp/start?returnUrl=%2Felsewhere');
    expect(screen.getByRole('link', { name: 'Continue with GitHub' })).toHaveAttribute(
      'href',
      '/api/v1/auth/external/github/start?returnUrl=%2Felsewhere',
    );
    expect(screen.getByRole('navigation', { name: 'Other ways to sign in' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('explains the error a sign-in through a provider came back with', async () => {
    signedIn(null);

    renderRoutes(routes, '/sign-in?error=auth.external_email_unverified');

    expect(
      await screen.findByText(
        'The provider did not confirm an email address for you, so no account can be opened or linked with it.',
      ),
    ).toBeInTheDocument();
  });

  it('offers a new confirmation link when the address waits for confirmation', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/sign-in', () =>
      problem(403, 'auth.email_unconfirmed', 'Confirm your email address first.'),
    );
    const resent = answer('post', '/api/v1/auth/email/resend', null, 202);

    renderRoutes(routes, '/sign-in');
    await userEvent.type(screen.getByLabelText(/Email address/), 'priya@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Send a new confirmation link' }));

    expect(
      await screen.findByText('If the address waits for confirmation, a new link is on its way.'),
    ).toBeInTheDocument();
    expect(await resent[0]?.json()).toEqual({ email: 'priya@example.com' });
  });

  it('confirms an address with the token of its link', async () => {
    signedIn(null);
    const confirmed = answer('post', '/api/v1/auth/email/confirm', null, 204);

    renderRoutes(routes, '/confirm-email?token=confirm-token');
    await userEvent.click(screen.getByRole('button', { name: 'Confirm address' }));

    expect(await screen.findByText('Your address is confirmed. You can sign in now.')).toBeInTheDocument();
    expect(await confirmed[0]?.json()).toEqual({ token: 'confirm-token' });
  });

  it('shows validation messages by field', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/register', () =>
      problem(400, 'validation.failed', 'Check the fields.', { password: ['Use at least 12 characters.'] }),
    );

    renderRoutes(routes, '/register');
    await userEvent.type(screen.getByLabelText(/Email address/), 'sam@example.com');
    await userEvent.click(screen.getByRole('button', { name: 'Create account' }));

    expect(await screen.findByText('Use at least 12 characters.')).toBeInTheDocument();
  });
});

describe('AuthPagesTests', () => {
  it('registers, and says to confirm the address', async () => {
    signedIn(null);
    const requests = answer('post', '/api/v1/auth/register', null, 202);

    renderRoutes(routes, '/register?invitation=tok');
    await userEvent.type(screen.getByLabelText(/Name/), 'Sam');
    await userEvent.type(screen.getByLabelText(/Email address/), 'sam@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Create account' }));

    expect(await screen.findByText(/Check your email/)).toBeInTheDocument();
    expect(await requests[0]?.json()).toMatchObject({ invitationToken: 'tok' });
  });

  it('creates the administrator with the bootstrap code, then goes to sign in', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/bootstrap', null, 204);

    renderRoutes(routes, '/bootstrap');
    await userEvent.type(screen.getByLabelText(/Bootstrap code/), 'code');
    await userEvent.type(screen.getByLabelText(/Name/), 'Admin');
    await userEvent.type(screen.getByLabelText(/Email address/), 'admin@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Create administrator' }));

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  });

  it('asks for a reset link, and sets a new password with the token of the link', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/password/reset-request', null, 202);
    const resets = answer('post', '/api/v1/auth/password/reset', null, 204);

    const { unmount } = renderRoutes(routes, '/forgot-password');
    await userEvent.type(screen.getByLabelText(/Email address/), 'priya@example.com');
    await userEvent.click(screen.getByRole('button', { name: 'Send reset link' }));
    expect(await screen.findByText(/a reset link is on its way/)).toBeInTheDocument();
    unmount();

    renderRoutes(routes, '/reset-password?token=reset-token');
    await userEvent.type(screen.getByLabelText(/New password/), 'another long passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Set password' }));

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(await resets[0]?.json()).toEqual({ token: 'reset-token', newPassword: 'another long passphrase' });
  });

  it('accepts an invitation once signed in, and asks to sign in first otherwise', async () => {
    signedIn(null);
    const { unmount } = renderRoutes(routes, '/accept-invitation?token=inv');
    expect(await screen.findByRole('link', { name: /Sign in with the invited address/ })).toHaveAttribute(
      'href',
      '/sign-in?returnTo=%2Faccept-invitation%3Ftoken%3Dinv',
    );
    unmount();

    signedIn();
    const accepted = answer('post', '/api/v1/invitations/inv/accept', {
      id: 'ws_team',
      name: 'Team',
      isPersonal: false,
      role: 'editor',
      ownerUserId: 'usr_02',
      createdAt: '2026-11-26T09:00:00Z',
    });
    renderRoutes(routes, '/accept-invitation?token=inv');
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Accept invitation' })).toBeEnabled();
    });
    await userEvent.click(screen.getByRole('button', { name: 'Accept invitation' }));

    expect(await screen.findByText('Home page')).toBeInTheDocument();
    expect(accepted).toHaveLength(1);
  });
});

describe('SecondFactorStepTests', () => {
  it('asks for the code of an account with a second factor, and then goes where the user was going', async () => {
    signedIn(null);
    answer('post', '/api/v1/auth/sign-in', () =>
      problem(401, 'auth.second_factor_required', 'Finish signing in with your second factor.'),
    );
    answer('get', '/api/v1/auth/second-factor', { methods: ['totp', 'recovery_code'] });
    const verified = answer('post', '/api/v1/auth/second-factor', null, 204);

    const { container } = renderRoutes(routes, '/sign-in?returnTo=%2Felsewhere');
    await userEvent.type(screen.getByLabelText(/Email address/), 'priya@example.com');
    await userEvent.type(screen.getByLabelText(/Password/), 'a long enough passphrase');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('heading', { name: 'Two-step verification' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
    await userEvent.type(await screen.findByLabelText(/Code from your authenticator app/), '123456');
    await userEvent.click(screen.getByRole('button', { name: 'Verify' }));

    expect(await screen.findByText('Where I was going')).toBeInTheDocument();
    expect(await verified[0]?.json()).toEqual({ method: 'totp', code: '123456' });
    expect(verified[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
  });

  it('takes a recovery code instead, and says when a code is wrong', async () => {
    signedIn(null);
    answer('get', '/api/v1/auth/second-factor', { methods: ['totp', 'recovery_code'] });
    const verified = answer('post', '/api/v1/auth/second-factor', () =>
      problem(401, 'auth.second_factor_invalid', 'The second factor is not right.'),
    );

    renderRoutes(routes, '/sign-in?step=second-factor');
    await userEvent.click(await screen.findByRole('button', { name: 'Use a recovery code instead' }));
    await userEvent.type(screen.getByLabelText(/Recovery code/), 'abcde-fghjk');
    await userEvent.click(screen.getByRole('button', { name: 'Verify' }));

    expect(await screen.findByText('That did not work. Check the code and try again.')).toBeInTheDocument();
    expect(await verified[0]?.json()).toEqual({ method: 'recovery_code', code: 'abcde-fghjk' });
  });

  it('starts again when the sign-in waited too long for its second step', async () => {
    signedIn(null);
    answer('get', '/api/v1/auth/second-factor', () =>
      problem(401, 'auth.second_factor_expired', 'No sign-in is waiting for a second factor.'),
    );

    renderRoutes(routes, '/sign-in?step=second-factor');

    expect(await screen.findByText('The sign-in waited too long for its second step.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeEnabled();
  });
});
