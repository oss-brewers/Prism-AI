import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { mockCode, mockPassword } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { installPasskeys, removePasskeys } from '@/test/passkeys';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

afterEach(() => removePasskeys());

async function fill(user: ReturnType<typeof renderApp>['user'], email: string, password: string) {
  await user.type(await screen.findByRole('textbox', { name: /^Email/ }), email);
  await user.type(screen.getByLabelText(/^Password/), password);
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('Sign-in', () => {
  it('signs in and returns to the address the person came from', async () => {
    const { user, router } = renderApp('/sign-in?return=%2Fw%2Fdefault%2Fruns');
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in to Prism AI Studio' })).toBeInTheDocument();
    await expectAccessible();
    await fill(user, 'dana@example.test', mockPassword);
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/runs'));
  });

  it('says the same thing for an unknown account and a wrong password', async () => {
    const { user } = renderApp('/sign-in');
    await fill(user, 'nobody@example.test', 'guess');
    const first = (await screen.findByRole('alert')).textContent;
    await user.clear(screen.getByRole('textbox', { name: /^Email/ }));
    await fill(user, 'dana@example.test', 'wrong');
    await waitFor(() => expect(screen.getByRole('alert').textContent).toBe(first));
    expect(first).toBe("That email and password don't match an account. Check them and try again.");
  });

  it('counts down after repeated failures and holds the button until then', async () => {
    const { user } = renderApp('/sign-in');
    await fill(user, 'throttled@example.test', 'anything');
    expect(await screen.findByRole('alert')).toHaveTextContent(/Too many attempts. Try again in [12] seconds./);
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled();
  });

  it('asks for the second factor, with a recovery code as the way round', async () => {
    const { user, router } = renderApp('/sign-in?return=%2Fme');
    await fill(user, 'mfa@example.test', mockPassword);
    expect(await screen.findByRole('heading', { level: 1, name: "Confirm it's you" })).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /^Code/ }), '000000');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Use a recovery code' }));
    await user.type(screen.getByRole('textbox', { name: /^Recovery code/ }), 'abcd-efgh');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/me'));
  });

  it('accepts the authenticator code', async () => {
    const { user, router } = renderApp('/sign-in');
    await fill(user, 'mfa@example.test', mockPassword);
    await user.type(await screen.findByRole('textbox', { name: /^Code/ }), mockCode);
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await waitFor(() => expect(router.state.location.pathname).not.toBe('/sign-in'));
  });

  it('signs in with a passkey', async () => {
    const { get } = installPasskeys();
    const { user, router } = renderApp('/sign-in?return=%2Fw%2Fdefault');
    await user.click(await screen.findByRole('button', { name: 'Sign in with a passkey' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default'));
    expect(get).toHaveBeenCalledOnce();
  });

  it('offers each identity provider, keeping the return address, and never returns to another site', async () => {
    renderApp('/sign-in?return=https%3A%2F%2Fevil.example%2F');
    const provider = await screen.findByRole('link', { name: 'Continue with Contoso Entra ID' });
    expect(provider).toHaveAttribute('href', '/api/v1/auth/oidc/entra?return=%2F');
  });

  it('sends a reset link without saying whether the account exists', async () => {
    const { user } = renderApp('/sign-in');
    await user.click(await screen.findByRole('button', { name: 'Forgot password?' }));
    await user.type(screen.getByRole('textbox', { name: /^Email/ }), 'someone@example.test');
    await user.click(screen.getByRole('button', { name: 'Send the link' }));
    expect(await screen.findByRole('status')).toHaveTextContent('If someone@example.test has an account');
  });

  it('is skipped in single tenancy mode', async () => {
    server.use(http.get(`${testOrigin}/api/v1/auth/options`, () => HttpResponse.json({ tenancy: 'single', password: false, passkeys: false, providers: [] })));
    const { router } = renderApp('/sign-in?return=%2Fw%2Fdefault');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default'));
  });

  it('shows the password on request', async () => {
    const { user } = renderApp('/sign-in');
    const password = await screen.findByLabelText(/^Password/);
    expect(password).toHaveAttribute('type', 'password');
    await user.click(screen.getByRole('button', { name: 'Show' }));
    expect(password).toHaveAttribute('type', 'text');
    expect(screen.getByRole('button', { name: 'Hide' })).toHaveAttribute('aria-pressed', 'true');
    vi.restoreAllMocks();
  });
});
