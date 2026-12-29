import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { usePreferences } from '@/lib/preferences';
import { db } from '@/mocks/db';
import { mockCode } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { installPasskeys, removePasskeys } from '@/test/passkeys';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

afterEach(() => removePasskeys());

describe('Account', () => {
  it('renames the person in place, and keeps theme and density', async () => {
    const { user } = renderApp('/me');
    expect(await screen.findByRole('heading', { level: 1, name: 'Account' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Name: Dana Ilić. Edit' }));
    const input = screen.getByRole('textbox', { name: 'Name' });
    await user.clear(input);
    await user.type(input, 'Dana Ilić-Novak{Enter}');
    await waitFor(() => expect(db.list('me')[0]!.name).toBe('Dana Ilić-Novak'));
    expect(await screen.findByRole('button', { name: 'Account of Dana Ilić-Novak' })).toBeInTheDocument();
    await user.click(screen.getByRole('radio', { name: 'Dark' }));
    await user.click(screen.getByRole('radio', { name: 'Compact' }));
    expect(usePreferences.getState()).toMatchObject({ theme: 'dark', density: 'compact' });
    await expectAccessible();
  });

  it('sets up an authenticator app, placing a wrong code on its field, and shows the recovery codes once', async () => {
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Set up' }));
    const dialog = await screen.findByRole('dialog', { name: 'Set up an authenticator app' });
    expect(within(dialog).getByText('JBSWY3DPEHPK3PXP')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Code from the app/ }), '000000');
    await user.click(within(dialog).getByRole('button', { name: 'Turn on' }));
    expect(await within(dialog).findByText('That code is not right. Codes change every 30 seconds.')).toBeInTheDocument();
    const code = within(dialog).getByRole('textbox', { name: /^Code from the app/ });
    await user.clear(code);
    await user.type(code, mockCode);
    await user.click(within(dialog).getByRole('button', { name: 'Turn on' }));
    const codes = await screen.findByRole('alertdialog', { name: 'Your recovery codes' });
    expect((within(codes).getByLabelText('Value') as HTMLInputElement).value).toContain('abcd-efgh');
    await user.click(within(codes).getByRole('checkbox', { name: 'I have copied it' }));
    await user.click(within(codes).getByRole('button', { name: 'Close' }));
    expect(await screen.findByText('On')).toBeInTheDocument();
  });

  it('adds a passkey with the browser and removes one after confirming', async () => {
    const { create } = installPasskeys();
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Add a passkey' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a passkey' });
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await user.clear(name);
    await user.type(name, 'Phone');
    await user.click(within(dialog).getByRole('button', { name: 'Make passkey' }));
    const table = await screen.findByRole('table', { name: 'Passkeys' });
    await waitFor(() => expect(within(table).getByText('Phone')).toBeInTheDocument());
    expect(create).toHaveBeenCalledOnce();
    await user.click(within(table).getByRole('button', { name: 'Actions for Work laptop' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Remove passkey' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Remove the passkey Work laptop?' });
    await user.click(await within(confirm).findByRole('button', { name: 'Remove passkey' }));
    await waitFor(() => expect(within(table).queryByText('Work laptop')).not.toBeInTheDocument());
  });

  it('shows the recovery codes once when a passkey is the first second factor', async () => {
    installPasskeys();
    server.use(http.post(`${testOrigin}/api/v1/me/passkeys`, () => HttpResponse.json(
      { id: 'pk-first', name: 'Phone', createdAt: new Date().toISOString(), lastUsedAt: null, recoveryCodes: ['abcd-efgh', 'ijkl-mnop'] }, { status: 201 })));
    const { user } = renderApp('/me');
    await user.click(await screen.findByRole('button', { name: 'Add a passkey' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a passkey' });
    await user.click(within(dialog).getByRole('button', { name: 'Make passkey' }));
    const codes = await screen.findByRole('alertdialog', { name: 'Your recovery codes' });
    expect((within(codes).getByLabelText('Value') as HTMLInputElement).value).toBe('abcd-efgh  ijkl-mnop');
    await user.click(within(codes).getByRole('checkbox', { name: 'I have copied it' }));
    await user.click(within(codes).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog', { name: 'Your recovery codes' })).not.toBeInTheDocument());
  });

  it('cannot make a passkey in a browser without them, and says so', async () => {
    renderApp('/me');
    expect(await screen.findByRole('button', { name: 'Add a passkey' })).toBeDisabled();
    expect(screen.getByText("This browser can't make passkeys.")).toBeInTheDocument();
  });

  it('signs out another device, and everywhere after confirming', async () => {
    const { user, router } = renderApp('/me');
    const table = await screen.findByRole('table', { name: "Where you're signed in" });
    expect(within(table).getByText('This device')).toBeInTheDocument();
    await user.click(within(table).getByRole('button', { name: 'Actions for Safari on iPhone' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Sign out this device' }));
    await waitFor(() => expect(within(table).queryByText('Safari on iPhone')).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'Sign out everywhere' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Sign out everywhere?' });
    await user.click(await within(dialog).findByRole('button', { name: 'Sign out everywhere' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/sign-in'));
  });
});

describe('The session\'s time limit', () => {
  it('warns two minutes ahead and stays signed in on request', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const soon = () => new Date(Date.now() + 2 * 60_000 + 500).toISOString();
      let reads = 0;
      server.use(http.get(`${testOrigin}/api/v1/me`, () => {
        reads += 1;
        const row = db.list('me')[0]!;
        return HttpResponse.json({ ...row, session: { idleExpiresAt: reads === 1 ? soon() : new Date(Date.now() + 8 * 3600_000).toISOString(), absoluteExpiresAt: soon() } });
      }));
      const { user } = renderApp();
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await act(async () => { await vi.advanceTimersByTimeAsync(1000); });
      expect(await screen.findByText('Your session ends in 2 minutes')).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Stay signed in' }));
      await waitFor(() => expect(screen.queryByText('Your session ends in 2 minutes')).not.toBeInTheDocument());
    } finally {
      vi.useRealTimers();
    }
  });
});
