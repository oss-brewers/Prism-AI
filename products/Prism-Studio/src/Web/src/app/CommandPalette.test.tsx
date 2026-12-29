import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { key } from '@/api/keys';
import { usePreferences } from '@/lib/preferences';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const options = () => within(screen.getByRole('listbox', { name: 'Results' })).queryAllByRole('option').map((o) => o.textContent ?? '');

describe('The command palette', () => {
  it('opens with Ctrl K, even from a text field, and finds actions by name', async () => {
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const input = await screen.findByRole('combobox', { name: 'Command palette' });
    expect(input).toHaveFocus();
    await expectAccessible(screen.getByRole('dialog'));
    await user.keyboard('runs');
    expect(options()[0]).toContain('Go to Runs');
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/runs'));
    expect(screen.queryByRole('combobox', { name: 'Command palette' })).not.toBeInTheDocument();
  });

  it('finds objects the person has seen, and keeps them as recent', async () => {
    const { user, router, client } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    client.setQueryData(key('default', 'solutions', 'list'), { items: [{ id: 'sol_support', slug: 'support', name: 'Support assistant', description: 'Answers customers' }] });
    await user.click(screen.getByRole('button', { name: 'Search or run a command…' }));
    await user.keyboard('support a');
    expect(options()[0]).toBe('Support assistantAnswers customers');
    await user.keyboard('{ArrowDown}{ArrowUp}{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/support'));
    expect(usePreferences.getState().recent[0]?.title).toBe('Support assistant');

    await user.keyboard('{Control>}k{/Control}');
    const recent = await screen.findByRole('group', { name: 'Recent' });
    expect(within(recent).getByRole('option', { name: 'Support assistant' })).toBeInTheDocument();
  });

  it('hides what the person may not do', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
      id: 'usr_v', name: 'Vic Viewer', email: 'v@example.test', mfa: { enrolled: false, methods: [] },
      workspaces: [{ id: 'w', slug: 'default', name: 'Customer care', role: 'viewer' }],
    })));
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox', { name: 'Command palette' });
    const all = options();
    expect(all.some((o) => o.startsWith('Go to Apps'))).toBe(true);
    for (const hidden of ['Go to Build', 'Go to Catalogue', 'Go to Settings', 'Go to Operate', 'Go to Admin']) {
      expect(all.some((o) => o.startsWith(hidden))).toBe(false);
    }
    await user.keyboard('settings');
    expect(screen.getByText('Nothing matches “settings”.')).toBeInTheDocument();
  });

  it('offers the theme it is not using, and the workspaces to switch to', async () => {
    const { user } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await user.keyboard('theme');
    const found = options();
    expect(found).toContain('Use the dark theme');
    expect(found).not.toContain('Use the follow the system theme');
    await user.clear(screen.getByRole('combobox'));
    await user.keyboard('finance');
    expect(options()).toContain('Switch to Finance operations');
  });
});
