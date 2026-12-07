import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';

import { ProvisioningPage } from './ProvisioningPage';

const token = {
  id: 't1',
  name: 'Entra ID',
  prefix: 'ABCDEFGH',
  createdAt: '2026-12-01T09:00:00Z',
  expiresAt: null,
  lastUsedAt: null,
  revokedAt: null,
};

const workspaces = {
  items: [
    {
      id: 'ws_team',
      name: 'Research',
      isPersonal: false,
      ownerId: 'usr_01',
      ownerEmail: 'priya@example.com',
      memberCount: 3,
      createdAt: '2026-12-01T09:00:00Z',
    },
    {
      id: 'ws_ops',
      name: 'Operations',
      isPersonal: false,
      ownerId: 'usr_01',
      ownerEmail: 'priya@example.com',
      memberCount: 2,
      createdAt: '2026-12-01T09:00:00Z',
    },
  ],
  nextCursor: null,
};

describe('ProvisioningPageTests', () => {
  it('makes a provisioning token and shows it once with the SCIM address, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/scim/tokens', []);
    answer('get', '/api/v1/admin/groups', []);
    answer('get', '/api/v1/admin/workspaces', workspaces);
    // A fixture value of the token's form, not a credential.
    const secret = ['prismrag', 'scim', 'ABCDEFGH', 'fixture'].join('_');
    const created = answer(
      'post',
      '/api/v1/admin/scim/tokens',
      { token, secret, scimBaseUrl: 'https://rag.example.com/api/v1/scim/v2' },
      201,
    );

    const { container } = renderRoutes([{ path: '/', element: <ProvisioningPage /> }]);
    expect(await screen.findByText('No provisioning token yet.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/^Name/), 'Entra ID');
    await userEvent.click(screen.getByRole('button', { name: 'Make a token' }));

    expect(await screen.findByDisplayValue(secret)).toBeInTheDocument();
    expect(screen.getByDisplayValue('https://rag.example.com/api/v1/scim/v2')).toBeInTheDocument();
    expect(await created[0]?.json()).toEqual({ name: 'Entra ID' });
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('maps a group to a role in a workspace and saves the roles', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/scim/tokens', [token]);
    answer('get', '/api/v1/admin/workspaces', workspaces);
    answer('get', '/api/v1/admin/groups', [
      {
        id: 'g1',
        displayName: 'Researchers',
        externalId: 'entra-1',
        memberCount: 4,
        roles: [{ workspaceId: 'ws_ops', role: 'viewer', workspaceName: 'Operations' }],
      },
    ]);
    const saved = answer('put', '/api/v1/admin/groups/g1/roles', {
      id: 'g1',
      displayName: 'Researchers',
      externalId: 'entra-1',
      memberCount: 4,
      roles: [],
    });

    renderRoutes([{ path: '/', element: <ProvisioningPage /> }]);
    const group = await screen.findByRole('form', { name: 'Researchers' });
    expect(within(group).getByText('Researchers (members: 4)')).toBeInTheDocument();
    await userEvent.click(within(group).getByRole('combobox', { name: 'Workspace' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Research' }));
    await userEvent.click(within(group).getByRole('button', { name: 'Add a role' }));
    await userEvent.click(within(group).getByRole('button', { name: 'Save roles' }));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toEqual({
      roles: [
        { workspaceId: 'ws_ops', role: 'viewer' },
        { workspaceId: 'ws_team', role: 'viewer' },
      ],
    });
  });
});
