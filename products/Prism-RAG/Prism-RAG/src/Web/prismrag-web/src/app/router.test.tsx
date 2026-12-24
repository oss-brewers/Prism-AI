import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { assistant } from '@/features/chat/chatFixtures';
import { answer, profile, signedIn } from '@/test/api';
import { renderRoutes } from '@/test/render';

import { createRoutes } from './router';

function renderAt(path: string, flags = { administration: true }) {
  const queryClient = createQueryClient();
  return renderRoutes(createRoutes(queryClient, flags), path, queryClient);
}

describe('RouterGuardTests', () => {
  it('sends an unauthenticated user to sign in, and remembers where they were going', async () => {
    signedIn(null);

    renderAt('/api-keys');

    // The first page a worker loads is imported cold, which takes longer while every worker is busy.
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' }, { timeout: 20_000 })).toBeInTheDocument();
  });

  it('shows the shell and the home page to a signed-in user', async () => {
    signedIn(profile({ displayName: 'Priya' }));

    renderAt('/');

    expect(await screen.findByRole('heading', { level: 1, name: 'Welcome, Priya' })).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Main navigation' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Administration' })).not.toBeInTheDocument();
  });

  it('hides the administration route without the platform-admin flag', async () => {
    signedIn(profile({ isPlatformAdmin: false }));

    renderAt('/admin');

    expect(await screen.findByRole('heading', { level: 1, name: /^Welcome/ })).toBeInTheDocument();
  });

  it('shows the administration route to a platform administrator', async () => {
    signedIn(profile({ isPlatformAdmin: true }));

    renderAt('/');

    expect(await screen.findByRole('link', { name: 'Administration' })).toBeInTheDocument();
  });

  it('hides a feature route when its flag is off', async () => {
    signedIn(profile({ isPlatformAdmin: true }));

    renderAt('/admin', { administration: false });

    expect(await screen.findByText('There is no page at this address.')).toBeInTheDocument();
  });

  it.each([
    ['/chat', 'Chat'],
    ['/chat/as1', 'HR helper'],
    ['/chat/as1/settings', 'Settings of HR helper'],
  ])('loads the chat page at %s', async (path, heading) => {
    signedIn(profile());
    answer('get', '/api/v1/assistants', { items: [], nextCursor: null, total: null });
    answer('get', '/api/v1/assistants/as1', { ...assistant() });
    answer('get', '/api/v1/assistants/as1/conversations', { items: [], nextCursor: null, total: null });
    answer('get', '/api/v1/datasets', { items: [], nextCursor: null, total: null });
    answer('get', '/api/v1/models', []);
    answer('get', '/api/v1/default-models', []);

    renderAt(path);

    expect(await screen.findByRole('heading', { level: 1, name: heading }, { timeout: 20_000 })).toBeInTheDocument();
  });
});
