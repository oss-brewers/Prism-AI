import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';

import { createQueryClient } from '@/app/AppProviders';
import { pseudoLocalise, resources } from '@/i18n/i18n';
import { answer, problem, profile, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { renderRoutes } from '@/test/render';

import { createRoutes } from './router';
import { useTheme } from './theme';

function renderAt(path: string) {
  const queryClient = createQueryClient();
  return renderRoutes(createRoutes(queryClient), path, queryClient);
}

afterEach(() => {
  useTheme.getState().setDark(false);
  window.localStorage.clear();
});

describe('AdministrationPageTests', () => {
  it('lists the runtime settings to a platform administrator', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/settings', [
      {
        name: 'api.rate_limit.management_per_minute',
        scope: 'platform',
        value: 600,
        default: 300,
        description: 'Requests a minute.',
      },
      {
        name: 'identity.registration',
        scope: 'platform',
        value: null,
        default: 'invitation',
        description: 'Who may register.',
      },
    ]);

    const { container } = renderAt('/admin');

    expect(await screen.findByRole('cell', { name: 'api.rate_limit.management_per_minute' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '600' })).toBeInTheDocument();
    expect(
      screen.getByRole('cell', { name: 'invitation' }),
      'a setting without a value shows its default',
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Administration' })).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('shows the error of a failed load', async () => {
    signedIn(profile({ isPlatformAdmin: true }));
    answer('get', '/api/v1/admin/settings', () =>
      problem(403, 'auth.forbidden', 'Only platform administrators may do this.'),
    );

    renderAt('/admin');

    expect(await screen.findByText('Only platform administrators may do this.')).toBeInTheDocument();
  });
});

describe('AppShellTests', () => {
  it('switches to the dark theme and keeps the choice for this browser', async () => {
    signedIn();

    renderAt('/');
    await userEvent.click(await screen.findByRole('switch', { name: 'Dark theme' }));

    expect(useTheme.getState().dark).toBe(true);
    expect(window.localStorage.getItem('prismrag.theme')).toBe('dark');
    expect(screen.getByRole('switch', { name: 'Dark theme' })).toBeChecked();
  });

  it('signs out, and goes to sign in', async () => {
    signedIn();
    const signedOut = answer('post', '/api/v1/auth/sign-out', null, 204);

    renderAt('/');
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));

    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    expect(signedOut).toHaveLength(1);
    expect(signedOut[0]?.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
  });

  it('shows the failure of a route that could not load', async () => {
    signedIn();
    answer('get', '/api/v1/me', () => problem(500, 'internal.unexpected', 'Something went wrong on the server.'));

    renderAt('/');

    expect(await screen.findByText('Something went wrong on the server.')).toBeInTheDocument();
  });
});

describe('PseudoLocalizationTests', () => {
  it('brackets and lengthens every string and keeps the placeholders', () => {
    expect(pseudoLocalise('Members of {{name}}')).toBe('[Meembeers oof {{name}}]');
    expect(pseudoLocalise({ title: 'Sign in', nested: { count: 3, none: null } })).toEqual({
      title: '[Siign iin]',
      nested: { count: 3, none: null },
    });
  });

  it('covers every English string of every namespace', () => {
    const strings = (value: unknown): string[] =>
      typeof value === 'string' ? [value] : Object.values(value as Record<string, unknown>).flatMap(strings);
    const english = strings(resources.en);
    const pseudo = strings(pseudoLocalise(resources.en));

    expect(pseudo).toHaveLength(english.length);
    expect(pseudo.every((text) => text.startsWith('[') && text.endsWith(']'))).toBe(true);
  });
});
