// The command palette (design 12, section 5.6; L10, section 8): commands by name, the objects of the lists already read at once, and the
// workspace's search for the rest, after the commands; the cached lists alone when the server has no search.
import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { key } from '@/api/keys';
import { usePreferences } from '@/lib/preferences';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { foundObject } from './paletteObjects';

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
    // Said once the workspace's search has answered that it found nothing either.
    expect(await screen.findByText('Nothing matches “settings”.')).toBeInTheDocument();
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

describe('The palette\'s search of the workspace', () => {
  const searches = () => {
    const asked: string[] = [];
    server.events.on('request:start', ({ request }) => { const url = new URL(request.url); if (url.pathname.endsWith('/workspaces/default/search')) asked.push(url.search); });
    return asked;
  };

  it('finds what the person has not seen, lists it after the commands, and opens it at its address', async () => {
    // A skill is in no list the palette reads from the cache: only the search finds it.
    db.insert('skills', { id: 'skl_runs', slug: 'runs-digest', workspace: 'default', name: 'Runs digest', description: 'Sums up the day\'s runs.', latestVersion: 1, version: 'sk-runs-1', hasScripts: false, files: ['SKILL.md'] });
    const asked = searches();
    const { user, router } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox', { name: 'Command palette' });
    await user.keyboard('runs');
    expect(options()[0]).toContain('Go to Runs');
    const found = await screen.findByRole('option', { name: /Runs digest/ });
    expect(found).toHaveTextContent('Runs digestSkill · Sums up the day\'s runs.');
    // The command the person was about to choose stays first and chosen; what the search found comes after the commands.
    expect(options()[0]).toContain('Go to Runs');
    expect(screen.getByRole('option', { selected: true })).toHaveTextContent('Go to Runs');
    expect(options().indexOf(found.textContent ?? '')).toBeGreaterThan(options().findIndex((o) => o.startsWith('Go to Runs')));
    expect(within(screen.getByRole('group', { name: 'Found' })).getAllByRole('option')).toContain(found);
    // One search, for the query once it rested: not one for each letter.
    expect(asked).toEqual(['?q=runs&limit=30']);
    server.events.removeAllListeners();

    await user.click(found);
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/catalogue/skills/runs-digest'));
    expect(usePreferences.getState().recent[0]).toMatchObject({ id: 'skills:skl_runs', title: 'Runs digest', href: '/w/default/catalogue/skills/runs-digest' });
  });

  it('lists an object once when the cache and the search both have it, and finds a run by its whole identifier', async () => {
    const { user, router, client } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    client.setQueryData(key('default', 'solutions', 'list'), { items: [{ id: 'sol_invoices', slug: 'invoices', name: 'Invoice intake', description: 'Reads supplier invoices and files them.' }] });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox', { name: 'Command palette' });
    await user.keyboard('intake');
    // The cached list answers at once; the search adds the design, and the solution it also found is not listed again.
    expect(options()).toContain('Invoice intakeReads supplier invoices and files them.');
    expect(await screen.findByRole('option', { name: /^Intake/ })).toHaveTextContent('IntakeDesign in Support assistant');
    expect(options()).toContain('Invoice intakeReads supplier invoices and files them.');
    expect(options().some((o) => o.startsWith('Invoice intakeSolution'))).toBe(false);
    expect(new Set(options()).size).toBe(options().length);

    // A run is found by its whole identifier, not by a part of it.
    db.insert('runs', { id: 'run_4411', workspace: 'default', status: 'completed', app: { id: 'app_api', slug: 'triage-api' }, startedAt: new Date().toISOString() });
    await user.clear(screen.getByRole('combobox'));
    await user.keyboard('run_44');
    await waitFor(() => expect(screen.getByRole('listbox', { name: 'Results' })).toHaveAttribute('aria-busy', 'false'));
    expect(screen.queryByRole('option', { name: /^run_4411/ })).not.toBeInTheDocument();
    await user.keyboard('11');
    const run = await screen.findByRole('option', { name: /^run_4411/ });
    expect(run).toHaveTextContent('run_4411Run of Triage API');
    await user.click(run);
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/runs/run_4411'));
  });

  it('keeps to the lists already read when the server has no search, and does not ask it again', async () => {
    let calls = 0;
    server.use(http.get(/\/workspaces\/default\/search$/, () => { calls += 1; return new HttpResponse(null, { status: 404 }); }));
    const { user, router, client } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    client.setQueryData(key('default', 'solutions', 'list'), { items: [{ id: 'sol_support', slug: 'support', name: 'Support assistant', description: 'Answers customers' }] });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox', { name: 'Command palette' });
    await user.keyboard('zzz');
    expect(screen.getByText('Searching the workspace…')).toBeInTheDocument();
    expect(await screen.findByText('Nothing matches “zzz”.')).toBeInTheDocument();
    expect(calls).toBe(1);

    await user.clear(screen.getByRole('combobox'));
    await user.keyboard('support a');
    expect(options()[0]).toBe('Support assistantAnswers customers');
    await act(async () => { await new Promise((r) => setTimeout(r, 400)); });
    expect(calls).toBe(1);
    expect(screen.getByRole('listbox', { name: 'Results' })).toHaveAttribute('aria-busy', 'false');
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/support'));
  });

  it('keeps what the cache gave when a search fails, and searches again for the next query', async () => {
    let fail = true;
    server.use(http.get(/\/workspaces\/default\/search$/, () => (fail ? HttpResponse.json(
      { type: 'about:blank', title: 'Unavailable', status: 503, code: 'studio.plane.unavailable', retryable: true }, { status: 503, headers: { 'Content-Type': 'application/problem+json' } }) : undefined)));
    const { user, client } = renderApp();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    client.setQueryData(key('default', 'solutions', 'list'), { items: [{ id: 'sol_invoices', slug: 'invoices', name: 'Invoice intake', description: 'Reads supplier invoices and files them.' }] });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox', { name: 'Command palette' });
    await user.keyboard('intak');
    const held = options();
    expect(held).toContain('Invoice intakeReads supplier invoices and files them.');
    await act(async () => { await new Promise((r) => setTimeout(r, 400)); });
    expect(screen.getByRole('listbox', { name: 'Results' })).toHaveAttribute('aria-busy', 'false');
    expect(options()).toEqual(held);

    fail = false;
    await user.keyboard('e');
    expect(await screen.findByRole('option', { name: /^Intake/ })).toHaveTextContent('IntakeDesign in Support assistant');
  });
});

describe('A found object\'s address', () => {
  const hit = (kind: string, rest: Record<string, unknown> = {}) => ({ kind, id: 'id-1', name: 'Name', slug: 'slug-1', ...rest });

  it('is by slug, under the place of its kind', () => {
    expect(foundObject('default', hit('solution'))).toEqual({ id: 'solutions:id-1', title: 'Name', href: '/w/default/solutions/slug-1', kind: 'solutions' });
    expect(foundObject('default', hit('design', { solution: { id: 's', slug: 'support', name: 'Support' } }))?.href).toBe('/w/default/solutions/support/designs/slug-1');
    expect(foundObject('default', hit('app'))?.href).toBe('/w/default/apps/slug-1');
    expect(foundObject('default', hit('tool'))?.href).toBe('/w/default/catalogue/tools/slug-1');
    expect(foundObject('default', hit('mcp_server'))?.href).toBe('/w/default/catalogue/mcp/slug-1');
    expect(foundObject('default', hit('skill'))?.href).toBe('/w/default/catalogue/skills/slug-1');
    // A prompt has no page of its own: it opens the prompts.
    expect(foundObject('default', hit('prompt'))?.href).toBe('/w/default/catalogue/prompts');
    expect(foundObject('default', { kind: 'run', id: 'run_02', name: 'run_02' })).toEqual({ id: 'runs:run_02', title: 'run_02', href: '/w/default/runs/run_02', kind: 'runs' });
  });

  it('is none for a design whose solution is not given, and for a kind this client does not know', () => {
    expect(foundObject('default', hit('design'))).toBeNull();
    expect(foundObject('default', hit('dashboard'))).toBeNull();
  });
});
