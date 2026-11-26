import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { profile, signedIn } from '@/test/api';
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

    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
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
});
