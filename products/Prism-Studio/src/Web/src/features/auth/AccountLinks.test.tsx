import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { problem, mockBootstrapCode, mockPassword } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const signedOut = () => server.use(http.get(`${testOrigin}/api/v1/me`, () => problem('studio.auth.required', 'Sign in first.', 401)));

describe('The first administrator', () => {
  it('is offered from sign-in, sets up the account, signs in and goes to the workspaces', async () => {
    let sent: Record<string, unknown> = {};
    server.use(http.post(`${testOrigin}/api/v1/auth/bootstrap`, async ({ request }) => {
      sent = await request.json() as Record<string, unknown>;
      return new HttpResponse(null, { status: 201 });
    }));
    const { user, router } = renderApp('/sign-in');
    await user.click(await screen.findByRole('link', { name: 'Set up the first administrator' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Set up the first administrator' })).toBeInTheDocument();
    await expectAccessible();
    await user.type(screen.getByRole('textbox', { name: /^Set-up code/ }), mockBootstrapCode);
    await user.type(screen.getByRole('textbox', { name: /^Your name/ }), 'Ola Nordmann');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'dana@example.test');
    await user.type(screen.getByLabelText(/^Password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Create administrator and sign in' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces'));
    expect(sent).toEqual({ code: mockBootstrapCode, email: 'dana@example.test', password: mockPassword, displayName: 'Ola Nordmann' });
  });

  it('places a wrong code and a short password on their fields, and says when set-up is over', async () => {
    const { user } = renderApp('/setup');
    await user.type(await screen.findByRole('textbox', { name: /^Set-up code/ }), 'WRONG');
    await user.type(screen.getByRole('textbox', { name: /^Your name/ }), 'Ola');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'ola@example.test');
    await user.type(screen.getByLabelText(/^Password/), 'short');
    await user.click(screen.getByRole('button', { name: 'Create administrator and sign in' }));
    expect(await screen.findByText('Use at least 12 characters.')).toBeInTheDocument();
    await user.type(screen.getByLabelText(/^Password/), ' but longer now');
    await user.click(screen.getByRole('button', { name: 'Create administrator and sign in' }));
    expect(await screen.findByText('The set-up code is not right.')).toBeInTheDocument();
    server.use(http.post(`${testOrigin}/api/v1/auth/bootstrap`, () => problem('studio.auth.bootstrap_unavailable', 'Bootstrap is over.', 409)));
    await user.click(screen.getByRole('button', { name: 'Create administrator and sign in' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Studio already has its first administrator.');
    expect(screen.getByRole('link', { name: 'Back to sign-in' })).toBeInTheDocument();
  });
});

describe('Sign-up', () => {
  it('is offered from sign-in when registration is open, and says to confirm the address', async () => {
    const { user } = renderApp('/sign-in');
    await user.click(await screen.findByRole('link', { name: 'Create an account' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Create your account' })).toBeInTheDocument();
    await expectAccessible();
    await user.type(screen.getByRole('textbox', { name: /^Your name/ }), 'Lee Park');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'lee@example.test');
    await user.type(screen.getByLabelText(/^Password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Create account' }));
    expect(await screen.findByRole('status')).toHaveTextContent('If lee@example.test can be used for a new account');
    await user.click(screen.getByRole('button', { name: 'Send the confirmation link again' }));
    expect(await screen.findByText('If lee@example.test still needs confirming, a new link is on its way.')).toBeInTheDocument();
  });

  it('is not offered when the deployment does not say registration is open, and says when it is closed', async () => {
    server.use(http.get(`${testOrigin}/api/v1/auth/options`, () => HttpResponse.json({ tenancy: 'multi', password: true, passkeys: false, providers: [] })));
    const first = renderApp('/sign-in');
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Create an account' })).not.toBeInTheDocument();
    first.unmount();
    server.use(http.post(`${testOrigin}/api/v1/auth/register`, () => problem('studio.auth.registration_closed', 'Registration is not open.', 403)));
    const { user } = renderApp('/sign-up');
    await user.type(await screen.findByRole('textbox', { name: /^Your name/ }), 'Lee Park');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'lee@example.test');
    await user.type(screen.getByLabelText(/^Password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Create account' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('New accounts are not being created here.');
  });
});

describe('The confirmation link', () => {
  it('confirms the address as the page opens and offers sign-in', async () => {
    renderApp('/confirm-email?token=good');
    expect(await screen.findByRole('heading', { level: 1, name: 'Email address confirmed' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Sign in' })).toHaveAttribute('href', '/sign-in');
    await expectAccessible();
  });

  it('says when the link has expired and sends a new one', async () => {
    const { user } = renderApp('/confirm-email?token=expired');
    expect(await screen.findByRole('alert')).toHaveTextContent('This link has expired or was already used.');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'lee@example.test');
    await user.click(screen.getByRole('button', { name: 'Send a new link' }));
    expect(await screen.findByRole('status')).toHaveTextContent('If lee@example.test still needs confirming');
  });

  it('is offered again where sign-in finds the address unconfirmed', async () => {
    let resent: unknown;
    server.use(http.post(`${testOrigin}/api/v1/auth/email/resend`, async ({ request }) => {
      resent = await request.json();
      return new HttpResponse(null, { status: 202 });
    }));
    const { user } = renderApp('/sign-in');
    await user.type(await screen.findByRole('textbox', { name: /^Email/ }), 'unconfirmed@example.test');
    await user.type(screen.getByLabelText(/^Password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Confirm your email address first');
    await user.click(screen.getByRole('button', { name: 'Send the confirmation link again' }));
    expect(await screen.findByRole('status')).toHaveTextContent('If unconfirmed@example.test still needs confirming');
    expect(resent).toEqual({ email: 'unconfirmed@example.test' });
  });
});

describe('The password reset link', () => {
  it('sets a new password and offers sign-in', async () => {
    let sent: unknown;
    server.use(http.post(`${testOrigin}/api/v1/auth/password/reset`, async ({ request }) => {
      sent = await request.json();
      return new HttpResponse(null, { status: 204 });
    }));
    const { user } = renderApp('/reset-password?token=abc');
    expect(await screen.findByRole('heading', { level: 1, name: 'Choose a new password' })).toBeInTheDocument();
    await expectAccessible();
    await user.type(screen.getByLabelText(/^New password/), 'short');
    await user.click(screen.getByRole('button', { name: 'Set password' }));
    expect(await screen.findByText('Use at least 12 characters.')).toBeInTheDocument();
    await user.type(screen.getByLabelText(/^New password/), ' and now long enough');
    await user.click(screen.getByRole('button', { name: 'Set password' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Your password is changed');
    expect(sent).toEqual({ token: 'abc', newPassword: 'short and now long enough' });
  });

  it('says when the link has expired and leads to a new one', async () => {
    const { user } = renderApp('/reset-password?token=expired');
    await user.type(await screen.findByLabelText(/^New password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Set password' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('This link has expired or was already used.');
    await user.click(screen.getByRole('link', { name: 'Ask for a new link' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Reset your password' })).toBeInTheDocument();
  });
});

describe('The invitation link', () => {
  it('accepts the invitation of the person signed in and goes to the workspace', async () => {
    let sent: unknown;
    server.use(http.post(`${testOrigin}/api/v1/invitations:accept`, async ({ request }) => {
      sent = await request.json();
      return HttpResponse.json({ id: 'wsp_finance', slug: 'finance', name: 'Finance operations', state: 'active', role: 'builder' });
    }));
    const { router } = renderApp('/accept-invitation?token=tok-1');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/finance'));
    expect(sent).toEqual({ token: 'tok-1' });
  });

  it('says when the invitation was sent to another address', async () => {
    renderApp('/accept-invitation?token=elsewhere');
    expect(await screen.findByRole('alert')).toHaveTextContent('This invitation was sent to another address, not dana@example.test.');
    expect(screen.getByRole('button', { name: 'Sign in with another account' })).toBeInTheDocument();
  });

  it('says when the invitation is no longer valid', async () => {
    renderApp('/accept-invitation?token=expired');
    expect(await screen.findByRole('alert')).toHaveTextContent('This invitation has expired, was revoked or was already used.');
  });

  it('offers sign-in, coming back to the invitation, or an account made with it, when signed out', async () => {
    signedOut();
    const { user, router } = renderApp('/accept-invitation?token=tok-2');
    expect(await screen.findByRole('heading', { level: 1, name: 'Join a workspace' })).toBeInTheDocument();
    await expectAccessible();
    expect(screen.getByRole('link', { name: 'Create one with this invitation' }))
      .toHaveAttribute('href', `/sign-up?invitation=tok-2&return=${encodeURIComponent('/accept-invitation?token=tok-2')}`);
    await user.click(screen.getByRole('button', { name: 'Sign in to accept' }));
    await waitFor(() => expect(router.state.location.search).toBe(`?return=${encodeURIComponent('/accept-invitation?token=tok-2')}`));
  });

  it('makes an account with the invitation token', async () => {
    let sent: Record<string, unknown> = {};
    server.use(http.post(`${testOrigin}/api/v1/auth/register`, async ({ request }) => {
      sent = await request.json() as Record<string, unknown>;
      return new HttpResponse(null, { status: 202 });
    }));
    const { user } = renderApp(`/sign-up?invitation=tok-3&return=${encodeURIComponent('/accept-invitation?token=tok-3')}`);
    expect(await screen.findByRole('heading', { level: 1, name: 'Create an account to join' })).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /^Your name/ }), 'Lee Park');
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'lee@example.test');
    await user.type(screen.getByLabelText(/^Password/), mockPassword);
    await user.click(screen.getByRole('button', { name: 'Create account' }));
    expect(await screen.findByRole('link', { name: 'Go to sign-in' }))
      .toHaveAttribute('href', `/sign-in?return=${encodeURIComponent('/accept-invitation?token=tok-3')}`);
    expect(sent).toMatchObject({ invitationToken: 'tok-3', email: 'lee@example.test', displayName: 'Lee Park' });
  });
});
