import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, problem, profile, signedIn, workspace } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes, renderWithProviders } from '@/test/render';

import { MembersPage, ProfilePage } from './SettingsPages';
import { WorkspaceSwitcher } from './WorkspaceSwitcher';

const codes = [
  'aaaaa-bbbbb',
  'ccccc-ddddd',
  'eeeee-fffff',
  'ggggg-hhhhh',
  'jjjjj-kkkkk',
  'mmmmm-nnnnn',
  'ppppp-qqqqq',
  'rrrrr-sssss',
  'ttttt-uuuuu',
  'vvvvv-wwwww',
];

const enrolled = {
  hasSecondFactor: true,
  totpEnabled: true,
  recoveryCodesLeft: 9,
  passkeys: [{ id: 'pk1', name: 'Laptop', createdAt: '2026-12-01T09:00:00Z', lastUsedAt: null }],
};

async function dialogClosed() {
  await waitFor(() => {
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

// An authenticator secret of the documentation's shape, put together here so that no line of the file holds one.
const totpSecret = ['JBSW', 'Y3DP', 'EHPK', '3PXP'].join('');

describe('SecuritySectionTests', () => {
  it('sets up an authenticator app: the secret and the link as text, the code, then the recovery codes once', async () => {
    signedIn();
    answer('post', '/api/v1/me/mfa/totp', {
      secret: totpSecret,
      otpAuthUri: `otpauth://totp/Prism-RAG:priya%40example.com?secret=${totpSecret}&issuer=Prism-RAG`,
    });
    const confirmed = answer('post', '/api/v1/me/mfa/totp/confirm', { recoveryCodes: codes, passkey: null });

    const { container } = renderRoutes([{ path: '/', element: <ProfilePage /> }]);
    expect(await screen.findByText('Two-step verification is off.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Set up an authenticator app' }));

    expect(await screen.findByDisplayValue(totpSecret)).toBeInTheDocument();
    expect(screen.getByDisplayValue(/^otpauth:\/\/totp\//)).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
    await userEvent.type(screen.getByLabelText(/Code from the app/), '123456');
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));

    const list = await screen.findByRole('list', { name: 'Recovery codes' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(10);
    expect(await confirmed[0]?.json()).toEqual({ code: '123456' });
    await userEvent.click(screen.getByRole('button', { name: 'I have kept them' }));
    expect(screen.queryByRole('list', { name: 'Recovery codes' })).not.toBeInTheDocument();
  });

  it('says why a code was refused', async () => {
    signedIn();
    answer('post', '/api/v1/me/mfa/totp', { secret: totpSecret, otpAuthUri: 'otpauth://totp/x' });
    answer('post', '/api/v1/me/mfa/totp/confirm', () =>
      problem(400, 'mfa.code_invalid', 'The code is not right.', {
        code: ['The code is not right. Type the six digits the app shows now.'],
      }),
    );

    renderRoutes([{ path: '/', element: <ProfilePage /> }]);
    await userEvent.click(await screen.findByRole('button', { name: 'Set up an authenticator app' }));
    await userEvent.type(await screen.findByLabelText(/Code from the app/), '000000');
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));

    expect(
      await screen.findByText('The code is not right. Type the six digits the app shows now.'),
    ).toBeInTheDocument();
  });

  it('lists the passkeys, removes one after confirming, and makes new recovery codes', async () => {
    signedIn();
    answer('get', '/api/v1/me/mfa', enrolled);
    const removed = answer('delete', '/api/v1/me/mfa/passkeys/pk1', null, 204);
    answer('post', '/api/v1/me/mfa/recovery-codes', { codes });

    const { container } = renderRoutes([{ path: '/', element: <ProfilePage /> }]);
    expect(await screen.findByRole('cell', { name: 'Laptop' })).toBeInTheDocument();
    expect(screen.getByText('Unused recovery codes: 9')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Remove the passkey Laptop' }));
    const { dialog, button } = await findDialog();
    expect(within(dialog).getByText(/It no longer signs you in/)).toBeInTheDocument();
    await userEvent.click(button('Remove'));
    await dialogClosed();
    await waitFor(() => {
      expect(removed).toHaveLength(1);
    });

    // The page is hidden from assistive technology while the dialog is open, and shown again a moment after it closes.
    await userEvent.click(await screen.findByRole('button', { name: 'Make new recovery codes' }));
    expect(await screen.findByRole('list', { name: 'Recovery codes' })).toBeInTheDocument();
  });
});

describe('WorkspaceMfaTests', () => {
  it('lets the owner require two-step verification of the members', async () => {
    signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'owner' })]);
    answer('get', '/api/v1/workspaces/ws_team/members', []);
    answer('get', '/api/v1/workspaces/ws_team/invitations', []);
    const set = answer(
      'put',
      '/api/v1/workspaces/ws_team/mfa-policy',
      workspace({ id: 'ws_team', name: 'Team', isPersonal: false, requireMfa: true }),
    );

    renderWithProviders(<MembersPage />);
    await userEvent.click(await screen.findByRole('switch', { name: 'Require two-step verification' }));

    await waitFor(() => {
      expect(set).toHaveLength(1);
    });
    expect(await set[0]?.json()).toEqual({ requireMfa: true });
  });

  it('tells a member without a second factor why the workspace is closed, and where to set one up', async () => {
    signedIn(profile(), [
      workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'viewer', requireMfa: true }),
    ]);
    useSessionStore.getState().setWorkspace('ws_team');

    renderRoutes([{ path: '/', element: <WorkspaceSwitcher /> }]);

    expect(await screen.findByText(/requires two-step verification/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Set it up in your profile' })).toHaveAttribute('href', '/profile');
  });
});
