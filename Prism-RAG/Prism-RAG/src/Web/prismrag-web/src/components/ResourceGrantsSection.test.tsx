import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http } from 'msw';
import { afterEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, problem, profile, signedIn, workspace } from '@/test/api';
import { defined } from '@/test/canvas';
import { renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { ResourceGrantsSection } from './ResourceGrantsSection';

const bob = {
  userId: 'usr_bob',
  email: 'bob@example.com',
  displayName: 'Bob',
  role: 'viewer',
  joinedAt: '2026-12-07T09:00:00Z',
};

const grant = {
  id: 'grant-1',
  resourceKind: 'dataset',
  resourceId: 'ds-1',
  principalKind: 'user',
  principalId: 'usr_bob',
  principalName: 'Bob <bob@example.com>',
  role: 'editor',
  createdAt: '2026-12-07T09:00:00Z',
};

afterEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
});

// Signed in as an owner of a team workspace, which the request acts in.
function asTeam() {
  signedIn(profile(), [workspace({ id: 'ws_team', name: 'Team', isPersonal: false, role: 'owner' })]);
  useSessionStore.getState().setWorkspace('ws_team');
}

/** The grants of a dataset (WP-10.2, FR-ID-024): listed with their roles, granted to a member or a group, and revoked. */
describe('ResourceGrantsSection', () => {
  it('lists the grants and grants a member a role', async () => {
    asTeam();
    answer('get', '/api/v1/datasets/ds-1/grants', [grant]);
    answer('get', '/api/v1/workspaces/ws_team/members', [bob]);
    const granted = answer('post', '/api/v1/datasets/ds-1/grants', grant);
    renderRoutes([{ path: '/', element: <ResourceGrantsSection kind="datasets" id="ds-1" /> }]);

    expect(await screen.findByText('Bob <bob@example.com>')).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Grants on the dataset' })).toHaveTextContent('Editor: also changes it');
    await userEvent.click(screen.getByRole('combobox', { name: 'Who' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Bob <bob@example.com>' }));
    await userEvent.click(screen.getByRole('combobox', { name: 'Role' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Admin: also deletes it and manages its access' }));
    await userEvent.click(screen.getByRole('button', { name: 'Grant' }));
    await waitFor(() => {
      expect(granted).toHaveLength(1);
    });
    expect(await defined(granted[0]).json()).toEqual({ principalKind: 'user', principalId: 'usr_bob', role: 'admin' });
  });

  it('grants a group found by its name, and revokes a grant', async () => {
    asTeam();
    answer('get', '/api/v1/datasets/ds-1/grants', [grant]);
    answer('get', '/api/v1/workspaces/ws_team/members', [bob]);
    answer('get', '/api/v1/groups', [{ id: 'grp-1', displayName: 'Finance' }]);
    const granted = answer('post', '/api/v1/datasets/ds-1/grants', { ...grant, principalKind: 'group' });
    const revoked = answer('delete', '/api/v1/datasets/ds-1/grants/grant-1', null, 204);
    renderRoutes([{ path: '/', element: <ResourceGrantsSection kind="datasets" id="ds-1" /> }]);

    await userEvent.click(await screen.findByRole('button', { name: 'Revoke the grant of Bob <bob@example.com>' }));
    await waitFor(() => {
      expect(revoked).toHaveLength(1);
    });
    await userEvent.click(screen.getByRole('combobox', { name: 'Grant to' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Group' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Groups whose name starts with' }), 'Fin');
    await userEvent.click(screen.getByRole('combobox', { name: 'Who' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Finance' }));
    await userEvent.click(screen.getByRole('button', { name: 'Grant' }));
    await waitFor(() => {
      expect(granted).toHaveLength(1);
    });
    expect(await defined(granted[0]).json()).toEqual({ principalKind: 'group', principalId: 'grp-1', role: 'viewer' });
  });

  it('is not there for someone who may not manage the dataset’s access', async () => {
    asTeam();
    server.use(http.get('*/api/v1/datasets/ds-1/grants', () => problem(403, 'permission.forbidden', 'No.')));
    answer('get', '/api/v1/workspaces/ws_team/members', [bob]);
    renderRoutes([{ path: '/', element: <ResourceGrantsSection kind="datasets" id="ds-1" /> }]);

    await waitFor(() => {
      expect(screen.queryByRole('region', { name: 'Grants' })).not.toBeInTheDocument();
    });
    expect(screen.queryByRole('button', { name: 'Grant' })).not.toBeInTheDocument();
  });
});
