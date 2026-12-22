import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { createRoutes } from '@/app/router';
import { answer, problem, profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes } from '@/test/render';

function renderAt(path: string) {
  const queryClient = createQueryClient();
  return renderRoutes(createRoutes(queryClient), path, queryClient);
}

function user(change: Record<string, unknown> = {}) {
  return {
    id: 'usr_02',
    email: 'sam@example.com',
    displayName: 'Sam',
    status: 'active',
    isPlatformAdmin: false,
    emailConfirmed: true,
    signsInWithPassword: true,
    createdAt: '2026-12-01T09:00:00Z',
    lastSignInAt: null,
    ...change,
  };
}

describe('AdminGuardTests', () => {
  it.each([
    '/admin/users',
    '/admin/workspaces',
    '/admin/status',
    '/admin/plugins',
    '/admin/sandbox',
    '/admin/jobs',
    '/admin/audit',
  ])('sends a user who is not a platform administrator from %s to the home page', async (path) => {
    signedIn(profile({ isPlatformAdmin: false }));

    renderAt(path);

    expect(await screen.findByRole('heading', { level: 1, name: /^Welcome/ })).toBeInTheDocument();
  });

  it('sends a visitor without a session to sign in', async () => {
    signedIn(null);

    renderAt('/admin/users');

    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
  });
});

describe('UsersPageTests', () => {
  it('lists the users with their status and role, without accessibility violations', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/users', {
      items: [user(), user({ id: 'usr_03', email: 'ana@example.com', status: 'deactivated', isPlatformAdmin: true })],
      nextCursor: null,
    });

    const { container } = renderAt('/admin/users');

    expect(await screen.findByRole('cell', { name: 'sam@example.com' })).toBeInTheDocument();
    expect(screen.getByText('Deactivated')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'Platform administrator' })).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Administration pages' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('asks before deactivating a user, then deactivates them', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/users', { items: [user()], nextCursor: null });
    const deactivations = answer('post', '/api/v1/admin/users/usr_02/deactivate', user({ status: 'deactivated' }));

    renderAt('/admin/users');
    await userEvent.click(await screen.findByRole('button', { name: 'Deactivate sam@example.com' }));
    const dialog = await findDialog();

    expect(within(dialog.dialog).getByText(/cannot sign in, and their sessions end now/)).toBeInTheDocument();
    expect(deactivations, 'nothing happens before the confirmation').toHaveLength(0);
    await userEvent.click(dialog.button('Deactivate'));

    await waitFor(() => {
      expect(deactivations).toHaveLength(1);
    });
  });

  it('shows why the last platform administrator cannot lose the role', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/users', { items: [user({ isPlatformAdmin: true })], nextCursor: null });
    answer('delete', '/api/v1/admin/users/usr_02/platform-admin', () =>
      problem(409, 'user.last_platform_admin', 'The platform must keep an active platform administrator.'),
    );

    renderAt('/admin/users');
    await userEvent.click(await screen.findByRole('button', { name: 'Remove administrator sam@example.com' }));
    await userEvent.click((await findDialog()).button('Remove administrator'));

    expect(await screen.findByText('The platform must keep an active platform administrator.')).toBeInTheDocument();
  });

  it('creates a user and shows a field error the server gives', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/users', { items: [], nextCursor: null });
    const created = answer('post', '/api/v1/admin/users', () =>
      problem(400, 'validation.failed', 'The request is not valid.', { password: ['Use at least 12 characters.'] }),
    );

    renderAt('/admin/users');
    expect(await screen.findByText('No user matches.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create user' }));
    const dialog = await findDialog();
    await userEvent.type(within(dialog.dialog).getByLabelText(/^Email/), 'new@example.com');
    await userEvent.type(within(dialog.dialog).getByLabelText(/^Name/), 'New');
    await userEvent.type(within(dialog.dialog).getByLabelText(/^First password/), 'short');
    await userEvent.click(dialog.button('Create user'));

    expect(await within(dialog.dialog).findByText('Use at least 12 characters.')).toBeInTheDocument();
    expect(await created[0]?.json()).toEqual({
      email: 'new@example.com',
      displayName: 'New',
      password: 'short',
      isPlatformAdmin: false,
    });
  });

  it('sets a password and says the sessions ended', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/users', { items: [user()], nextCursor: null });
    const resets = answer('post', '/api/v1/admin/users/usr_02/password', null, 204);

    renderAt('/admin/users');
    await userEvent.click(await screen.findByRole('button', { name: 'Set password sam@example.com' }));
    const dialog = await findDialog();
    await userEvent.type(within(dialog.dialog).getByLabelText(/^New password/), 'a long enough passphrase');
    await userEvent.click(dialog.button('Save'));

    expect(
      await within(dialog.dialog).findByText("The password was set and the user's sessions ended."),
    ).toBeInTheDocument();
    expect(await resets[0]?.json()).toEqual({ newPassword: 'a long enough passphrase' });
  });
});

describe('WorkspacesPageTests', () => {
  it('deletes a shared workspace after a confirmation, and offers no deletion of a personal one', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/workspaces', {
      items: [
        {
          id: 'ws_1',
          name: 'Team',
          isPersonal: false,
          ownerId: 'usr_02',
          ownerEmail: 'sam@example.com',
          memberCount: 3,
          createdAt: '2026-12-01T09:00:00Z',
        },
        {
          id: 'ws_2',
          name: 'Sam',
          isPersonal: true,
          ownerId: 'usr_02',
          ownerEmail: 'sam@example.com',
          memberCount: 1,
          createdAt: '2026-12-01T09:00:00Z',
        },
      ],
      nextCursor: null,
    });
    const deletions = answer('delete', '/api/v1/admin/workspaces/ws_1', null, 204);

    renderAt('/admin/workspaces');
    await userEvent.click(await screen.findByRole('button', { name: 'Delete Team' }));
    await userEvent.click((await findDialog()).button('Delete'));

    expect(screen.queryByRole('button', { name: 'Delete Sam' })).not.toBeInTheDocument();
    await waitFor(() => {
      expect(deletions).toHaveLength(1);
    });
  });
});

describe('AdminSettingsPageTests', () => {
  it('changes a setting with choices, and resets another to its default', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/settings', [
      {
        name: 'logging.level',
        description: 'The least severe level.',
        scope: 'platform',
        default: '""',
        value: null,
        group: 'logging',
        type: 'string',
        choices: ['', 'Debug', 'Warning'],
      },
      {
        name: 'jobs.concurrency',
        description: 'Jobs at once.',
        scope: 'platform',
        default: '{}',
        value: '{"ingestion":4}',
        group: 'jobs',
        type: 'json',
        choices: null,
      },
    ]);
    const changes = answer('put', '/api/v1/admin/settings/logging.level', null, 204);
    const resets = answer('delete', '/api/v1/admin/settings/jobs.concurrency', null, 204);

    renderAt('/admin');
    expect(await screen.findByRole('cell', { name: '(as configured)' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Change logging.level' }));
    let dialog = await findDialog();
    await userEvent.click(within(dialog.dialog).getByRole('combobox', { hidden: true }));
    await userEvent.click(await screen.findByRole('option', { name: 'Debug', hidden: true }));
    await userEvent.click(dialog.button('Save'));
    await waitFor(() => {
      expect(changes).toHaveLength(1);
    });
    expect(await changes[0]?.json()).toEqual({ value: 'Debug' });
    await waitFor(() => {
      expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument();
    });

    await userEvent.click(await screen.findByRole('button', { name: 'Change jobs.concurrency' }));
    dialog = await findDialog();
    await userEvent.click(dialog.button('Reset to default'));
    await waitFor(() => {
      expect(resets).toHaveLength(1);
    });
  });

  it('refuses a JSON value that does not parse, before sending it', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/settings', [
      {
        name: 'jobs.concurrency',
        description: 'Jobs at once.',
        scope: 'platform',
        default: '{}',
        value: null,
        group: 'jobs',
        type: 'json',
        choices: null,
      },
    ]);
    const changes = answer('put', '/api/v1/admin/settings/jobs.concurrency', null, 204);

    renderAt('/admin');
    await userEvent.click(await screen.findByRole('button', { name: 'Change jobs.concurrency' }));
    const dialog = await findDialog();
    const value = within(dialog.dialog).getByRole('textbox', { hidden: true });
    await userEvent.clear(value);
    await userEvent.type(value, 'not json');
    await userEvent.click(dialog.button('Save'));

    expect(await within(dialog.dialog).findByText('This is not valid JSON.')).toBeInTheDocument();
    expect(changes).toHaveLength(0);
  });
});

describe('PluginsPageTests', () => {
  it('shows a misconfigured plugin with its validation error', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/plugins', [
      {
        id: 'parsing.remote',
        displayName: 'Remote parser',
        version: '1.0.0',
        contractVersion: '1.0',
        kind: 'catalogue',
        origin: 'compiled-in',
        stability: 'stable',
        license: 'Apache-2.0',
        status: 'disabled',
        implements: ['DocumentParser'],
        providers: [],
        health: null,
        healthDescription: null,
        healthCheckedAt: null,
        configuration: 'invalid',
        configurationErrors: ['PrismRag:Plugins:Catalogue:parsing.remote:Endpoint: The Endpoint field is required.'],
      },
    ]);

    const { container } = renderAt('/admin/plugins');

    expect(await screen.findByText('Invalid')).toBeInTheDocument();
    expect(
      screen.getByText('PrismRag:Plugins:Catalogue:parsing.remote:Endpoint: The Endpoint field is required.'),
    ).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});

describe('JobsPageTests', () => {
  const letter = {
    id: '42',
    queue: 'ingestion',
    jobType: 'ingestion.run',
    jobId: 'job-1',
    workspace: 'ws_1',
    attempts: 5,
    error: 'Gave up after 5 attempt(s): the parser crashed',
    payloadSummary: 'document=doc-1',
    enqueuedAt: '2026-12-06T08:00:00Z',
    deadAt: '2026-12-06T09:00:00Z',
    payloadUnreadable: false,
  };

  it('shows the error and payload summary, and re-drives a job after a confirmation', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/jobs/dead-letters', { supported: true, items: [letter], nextCursor: null });
    const redrives = answer('post', '/api/v1/admin/jobs/dead-letters/42/redrive', null, 204);

    renderAt('/admin/jobs');

    expect(await screen.findByText('Gave up after 5 attempt(s): the parser crashed')).toBeInTheDocument();
    expect(screen.getByText('document=doc-1')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Re-drive job-1' }));
    await userEvent.click((await findDialog()).button('Re-drive'));
    await waitFor(() => {
      expect(redrives).toHaveLength(1);
    });
  });

  it('shows a letter whose payload is not a job envelope as unreadable, which can only be discarded', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    const odd = { ...letter, id: '43', jobId: 'job-2', payloadSummary: 'unreadable payload', payloadUnreadable: true };
    answer('get', '/api/v1/admin/jobs/dead-letters', { supported: true, items: [letter, odd], nextCursor: null });

    renderAt('/admin/jobs');

    expect(
      await screen.findByText(
        'Unreadable: the stored payload is not a job envelope, so a re-drive would only set it aside again.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Discard job-2' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Re-drive job-2' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Re-drive job-1' })).toBeInTheDocument();
  });

  it('says when nothing was given up on, and when the queue keeps no dead letters', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/jobs/dead-letters', { supported: false, items: [], nextCursor: null });

    renderAt('/admin/jobs');

    expect(
      await screen.findByText('The selected queue keeps no dead letters this console can reach.'),
    ).toBeInTheDocument();
  });
});

describe('AuditPageTests', () => {
  it('lists the records and exports the filtered range', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    const reads = answer('get', '/api/v1/admin/audit', [
      {
        sequence: 7,
        at: '2026-12-06T09:00:00Z',
        action: 'admin.user_deactivate',
        outcome: 'success',
        workspace: null,
        actor: 'usr_01',
        targetKind: 'user',
        targetId: 'usr_02',
        sourceAddress: '10.0.0.1',
        details: {},
        hash: 'h',
      },
    ]);

    renderAt('/admin/audit');
    expect(await screen.findByRole('cell', { name: 'admin.user_deactivate' })).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Action'), 'admin.user_deactivate');

    await waitFor(() => {
      expect(reads.some((request) => new URL(request.url).searchParams.get('action') === 'admin.user_deactivate')).toBe(
        true,
      );
    });
    expect(screen.getByRole('link', { name: 'Export as JSON lines' })).toHaveAttribute(
      'href',
      '/api/v1/admin/audit/export?action=admin.user_deactivate',
    );
  });
});

describe('SandboxPageTests', () => {
  it('tests the chosen sandbox and shows what the script printed', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/sandbox', { provider: 'local', source: 'runtime', settings: {} });
    answer('get', '/api/v1/admin/sandbox/providers', [
      {
        key: 'local',
        pluginId: 'sandbox.local',
        displayName: 'Local process',
        languages: ['python'],
        capabilities: [],
        schema: {},
        selected: true,
      },
    ]);
    const tests = answer('post', '/api/v1/admin/sandbox:test', {
      succeeded: true,
      provider: 'local',
      language: 'python',
      output: 'hello',
      error: null,
      durationMs: 12,
    });

    renderAt('/admin/sandbox');
    // The Test button is there before the stored choice is read, and pressed then tests the deployment's sandbox (no
    // provider): the test waits, as a person would, until the page shows the stored provider by its name.
    expect(await screen.findByText('Chosen by: runtime')).toBeInTheDocument();
    await waitFor(() => {
      expect(screen.getByRole('combobox', { name: 'Provider' })).toHaveTextContent('Local process');
    });
    await userEvent.click(screen.getByRole('button', { name: 'Test' }));

    expect(await screen.findByText('The test script ran in 12 ms: hello')).toBeInTheDocument();
    expect(await tests[0]?.json()).toEqual({ provider: 'local', settings: {} });
  });
});
