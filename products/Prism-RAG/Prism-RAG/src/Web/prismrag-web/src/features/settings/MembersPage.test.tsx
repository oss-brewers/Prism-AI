import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, invitation, problem, profile, signedIn, workspace } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderWithProviders } from '@/test/render';

import { MembersPage } from './SettingsPages';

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

describe('MembersPageTests', () => {
  const members = [
    {
      userId: 'usr_01',
      email: 'priya@example.com',
      displayName: 'Priya',
      role: 'owner',
      joinedAt: '2026-11-26T09:00:00Z',
    },
    {
      userId: 'usr_02',
      email: 'sam@example.com',
      displayName: 'Sam',
      role: 'editor',
      joinedAt: '2026-11-26T09:00:00Z',
    },
  ];

  it('lists the members and invitations, invites, revokes and removes after confirming', async () => {
    signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'owner' })]);
    answer('get', '/api/v1/workspaces/ws_team/members', members);
    answer('get', '/api/v1/workspaces/ws_team/invitations', [invitation()]);
    const invited = answer(
      'post',
      '/api/v1/workspaces/ws_team/invitations',
      invitation({
        id: 'i2',
        email: 'new@example.com',
        role: 'editor',
        link: 'https://rag.example.com/accept-invitation?token=t',
      }),
      201,
    );
    const revoked = answer('delete', '/api/v1/workspaces/ws_team/invitations/i1', null, 204);
    const removed = answer('delete', '/api/v1/workspaces/ws_team/members/usr_02', null, 204);

    const { container } = renderWithProviders(<MembersPage />);
    expect(await screen.findByRole('heading', { name: 'Members of Team' })).toBeInTheDocument();
    expect(await screen.findByRole('cell', { name: 'sam@example.com' })).toBeInTheDocument();
    expect(await screen.findByRole('cell', { name: 'eve@example.com' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);

    await userEvent.type(screen.getByRole('textbox', { name: /Email address/ }), 'new@example.com');
    await userEvent.click(screen.getByRole('button', { name: 'Send invitation' }));
    expect(await screen.findByDisplayValue('https://rag.example.com/accept-invitation?token=t')).toBeInTheDocument();
    expect(await invited[0]?.json()).toEqual({ email: 'new@example.com', role: 'editor' });

    await userEvent.click(screen.getByRole('button', { name: 'Revoke' }));
    await waitFor(() => {
      expect(revoked).toHaveLength(1);
    });

    await userEvent.click(screen.getByRole('button', { name: 'Remove' }));
    const { dialog, button } = await findDialog();
    expect(within(dialog).getByText('Sam loses access to the workspace at once.')).toBeInTheDocument();
    await userEvent.click(button('Remove'));
    await waitFor(() => {
      expect(removed).toHaveLength(1);
    });
    await dialogClosed();
  });

  it('shows a viewer the members only, without management', async () => {
    signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'viewer' })]);
    answer('get', '/api/v1/workspaces/ws_team/members', members);

    renderWithProviders(<MembersPage />);

    expect(await screen.findByRole('cell', { name: 'sam@example.com' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Invitations' })).not.toBeInTheDocument();
  });

  it('shows the error of a failed load', async () => {
    signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'owner' })]);
    answer('get', '/api/v1/workspaces/ws_team/members', () =>
      problem(404, 'resource.not_found', 'The resource does not exist.'),
    );
    answer('get', '/api/v1/workspaces/ws_team/invitations', []);

    renderWithProviders(<MembersPage />);

    expect(await screen.findByText('The resource does not exist.')).toBeInTheDocument();
  });
});
