import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, problem, profile, signedIn, workspace } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes, renderWithProviders } from '@/test/render';

import { ApiKeysPage, ProfilePage } from './SettingsPages';
import { WorkspaceSwitcher } from './WorkspaceSwitcher';

const key = {
  id: 'k1',
  name: 'ci',
  prefix: 'ABCDEFGH',
  scopes: ['datasets:read'],
  resourceScope: null,
  expiresAt: null,
  createdAt: '2026-11-26T09:00:00Z',
  lastUsedAt: null,
  revokedAt: null,
};

/**
 * Waits until no dialog is left in the document, hidden or not. A test that ends while one is still open or closing
 * leaves the design system's focus manager holding a modal that cleanup removed, and it then hides the next test's
 * dialog from assistive technology.
 */
async function dialogClosed() {
  await waitFor(() => {
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });
}

beforeEach(() => {
  // As a page that was just loaded: the session cookie is there, but no anti-forgery token yet.
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('ApiKeysPageTests', () => {
  it('lists the keys without accessibility violations', async () => {
    signedIn();
    answer('get', '/api/v1/api-keys', [key]);

    const { container } = renderWithProviders(<ApiKeysPage />);

    expect(await screen.findByRole('cell', { name: 'ABCDEFGH' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows the secret of a new key once, with copy', async () => {
    signedIn();
    answer('get', '/api/v1/api-keys', []);
    const created = answer('post', '/api/v1/api-keys', { key, secret: 'prismrag_ABCDEFGH_secret' }, 201); // secret-scan:ignore — a fixture key

    renderWithProviders(<ApiKeysPage />);
    expect(await screen.findByText('You have no API keys in this workspace.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/^Name/), 'ci');
    await userEvent.click(screen.getByRole('checkbox', { name: 'chat:use' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create key' }));

    expect(await screen.findByDisplayValue('prismrag_ABCDEFGH_secret')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Copy' })).toBeInTheDocument();
    expect(await created[0]?.json()).toEqual({ name: 'ci', scopes: ['datasets:read', 'chat:use'] });
    expect(created[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    await userEvent.click(screen.getByRole('button', { name: 'I have copied it' }));
    expect(screen.queryByDisplayValue('prismrag_ABCDEFGH_secret')).not.toBeInTheDocument();
  });

  it('asks before revoking a key', async () => {
    signedIn();
    answer('get', '/api/v1/api-keys', [key]);
    const revoked = answer('delete', '/api/v1/api-keys/k1', null, 204);

    renderWithProviders(<ApiKeysPage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Revoke' }));
    const { dialog, button } = await findDialog();
    expect(within(dialog).getByText(/Programs that use ci stop working/)).toBeInTheDocument();
    expect(revoked).toHaveLength(0);
    await userEvent.click(button('Revoke'));

    await waitFor(() => {
      expect(revoked).toHaveLength(1);
    });
    await dialogClosed();
  });

  it('shows field errors and a failed load', async () => {
    signedIn();
    answer('get', '/api/v1/api-keys', () =>
      problem(403, 'auth.session_required', 'Manage API keys from a signed-in session.'),
    );
    answer('post', '/api/v1/api-keys', () =>
      problem(400, 'validation.failed', 'Check the fields.', { name: ['Enter a name.'] }),
    );

    renderWithProviders(<ApiKeysPage />);
    expect(await screen.findByText('Manage API keys from a signed-in session.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create key' }));

    expect(await screen.findByText('Enter a name.')).toBeInTheDocument();
  });
});

describe('WorkspaceSwitcherTests', () => {
  it('lists the workspaces, starts on the personal one, and switches the workspace every request acts in', async () => {
    signedIn(profile(), [workspace(), workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'editor' })]);
    const keys = answer('get', '/api/v1/api-keys', []);

    renderWithProviders(
      <>
        <WorkspaceSwitcher />
        <ApiKeysPage />
      </>,
    );
    const switcher = await screen.findByRole('combobox', { name: 'Workspace' });
    expect(switcher).toHaveTextContent('Personal');
    await userEvent.click(switcher);
    await userEvent.click(await screen.findByRole('option', { name: 'Team' }));

    expect(useSessionStore.getState().workspace).toBe('ws_team');
    await waitFor(() => {
      expect(keys.at(-1)?.headers.get('X-Workspace-Id')).toBe('ws_team');
    });
  });
});

const profileRoutes = [
  { path: '/profile', element: <ProfilePage /> },
  { path: '/sign-in', element: <p>Sign-in page</p> },
];

describe('ProfilePageTests', () => {
  it('shows the profile and saves a change', async () => {
    signedIn(profile({ displayName: 'Priya' }));
    const saved = answer('patch', '/api/v1/me', profile({ displayName: 'Priya Shah' }));

    renderRoutes(profileRoutes, '/profile');
    const name = await screen.findByRole('textbox', { name: /^Name/ });
    await userEvent.clear(name);
    await userEvent.type(name, 'Priya Shah');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Your profile is saved.')).toBeInTheDocument();
    expect(await saved[0]?.json()).toMatchObject({ displayName: 'Priya Shah', locale: 'en-GB' });
  });

  it('deletes the account after the address is typed and the deletion confirmed, then goes to sign-in', async () => {
    signedIn();
    const deleted = answer('delete', '/api/v1/me', null, 202);

    const { container } = renderRoutes(profileRoutes, '/profile');
    await userEvent.type(await screen.findByLabelText(/Type your email address/), 'priya@example.com');
    await userEvent.type(screen.getByLabelText(/^Password/), 'a long enough passphrase');
    expect(await findAccessibilityViolations(container)).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Delete account' }));
    const dialog = await findDialog();
    await userEvent.click(dialog.button('Delete account'));

    expect(await screen.findByText('Sign-in page')).toBeInTheDocument();
    expect(await deleted[0]?.json()).toEqual({ email: 'priya@example.com', password: 'a long enough passphrase' });
    expect(deleted[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    await dialogClosed();
  });

  it('shows why the account cannot be deleted yet, and keeps the user signed in', async () => {
    signedIn();
    answer('delete', '/api/v1/me', () =>
      problem(409, 'account.owns_workspaces', 'You own "Acme". Transfer or delete them first.'),
    );

    renderRoutes(profileRoutes, '/profile');
    await userEvent.type(await screen.findByLabelText(/Type your email address/), 'priya@example.com');
    await userEvent.click(screen.getByRole('button', { name: 'Delete account' }));
    await userEvent.click((await findDialog()).button('Delete account'));

    expect(await screen.findByRole('alert')).toHaveTextContent('You own "Acme". Transfer or delete them first.');
    expect(screen.queryByText('Sign-in page')).not.toBeInTheDocument();
    await dialogClosed();
  });
});
