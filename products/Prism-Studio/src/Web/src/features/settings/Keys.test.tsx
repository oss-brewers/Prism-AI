// Keys and embed tokens (design 12, section 6.12): a new key shown once and gone after its dialog; a stale key marked; what a key may do
// chosen when it is made, shown in the list, and refused in words when the server refuses it; an embed token made for an app with checked
// origins; Revoke after asking.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { isStale, permissionsOf } from './KeysPage';

describe('Keys', () => {
  it('shows a new key once and drops it after the dialog', async () => {
    const { user } = renderApp('/w/default/settings/keys');
    const keys = await screen.findByRole('list', { name: 'Keys' });
    expect(keys).toHaveTextContent('Billing backend');
    expect(keys).toHaveTextContent('Stale');
    await user.click(screen.getByRole('button', { name: 'Make a key' }));
    const form = await screen.findByRole('dialog', { name: 'Make a key' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Nightly export');
    await user.click(within(form).getByRole('checkbox', { name: 'Triage API' }));
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new key' });
    const value = (within(secret).getByRole('textbox') as HTMLInputElement).value;
    expect(value).toMatch(/^psk_/);
    // Left as offered, a key uses apps and reads their runs and what they said: the default scope, sent by name.
    expect(db.list('keys').find((k) => k.name === 'Nightly export')).toMatchObject({ apps: ['app_api'], permissions: ['useApps', 'readRuns', 'readRunContent'] });
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(document.body.textContent).not.toContain(value);
    expect([...document.querySelectorAll('input')].some((i) => i.value === value)).toBe(false);
    expect(await within(screen.getByRole('list', { name: 'Keys' })).findByText('Nightly export')).toBeInTheDocument();
  });

  it('offers what a key may do, says it does no more than its maker, and shows each key\'s permissions', async () => {
    const sent: unknown[] = [];
    server.use(http.post(/\/workspaces\/default\/keys$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user } = renderApp('/w/default/settings/keys');
    const keys = await screen.findByRole('list', { name: 'Keys' });
    // A key made before permissions were named has the default scope.
    expect(within(keys).getByText('Billing backend').closest('li')).toHaveTextContent('may use apps, read runs, read what runs said');
    expect(permissionsOf({ permissions: [] })).toEqual(['useApps', 'readRuns', 'readRunContent']);
    expect(permissionsOf({ permissions: ['read'] })).toEqual(['read']);

    await user.click(screen.getByRole('button', { name: 'Make a key' }));
    const form = await screen.findByRole('dialog', { name: 'Make a key' });
    const may = within(form).getByRole('group', { name: 'What it may do' });
    expect(may).toHaveTextContent('A key reaches only apps and their runs. It can do no more than the role of the person who makes it allows, now or later.');
    expect(within(may).getByRole('checkbox', { name: 'Use apps' })).toBeChecked();
    expect(within(may).getByRole('checkbox', { name: 'Use apps' })).toHaveAccessibleDescription("Start runs and chats, answer a run's questions and cancel runs.");
    expect(within(may).getByRole('checkbox', { name: 'Read runs' })).toBeChecked();
    expect(within(may).getByRole('checkbox', { name: 'Read what runs said' })).toBeChecked();
    expect(within(may).getByRole('checkbox', { name: 'See the apps' })).not.toBeChecked();

    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Reporting');
    await user.click(within(may).getByRole('checkbox', { name: 'Use apps' }));
    await user.click(within(may).getByRole('checkbox', { name: 'Read what runs said' }));
    await user.click(within(may).getByRole('checkbox', { name: 'See the apps' }));
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    await screen.findByRole('alertdialog', { name: 'Your new key' });
    expect(sent).toEqual([{ name: 'Reporting', apps: [], permissions: ['readRuns', 'read'] }]);
    expect(db.list('keys').find((k) => k.name === 'Reporting')).toMatchObject({ permissions: ['readRuns', 'read'] });
    const made = (await within(screen.getByRole('list', { name: 'Keys', hidden: true })).findByText('Reporting')).closest('li');
    expect(made).toHaveTextContent('may read runs, see the apps');
    expect(made).toHaveTextContent('for apps any key may call');
  });

  it('asks for at least one permission, and says in words what the server refuses', async () => {
    const { user } = renderApp('/w/default/settings/keys');
    await user.click(await screen.findByRole('button', { name: 'Make a key' }));
    const form = await screen.findByRole('dialog', { name: 'Make a key' });
    const may = within(form).getByRole('group', { name: 'What it may do' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Nothing');
    for (const name of ['Use apps', 'Read runs', 'Read what runs said']) await user.click(within(may).getByRole('checkbox', { name }));
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(may).findByRole('alert')).toHaveTextContent('Choose at least one.');
    expect(db.list('keys').some((k) => k.name === 'Nothing')).toBe(false);

    // A permission the maker's own role does not hold: refused by the server, and said beside the choice.
    server.use(http.post(/\/workspaces\/default\/keys$/, () => HttpResponse.json(
      { type: 'x', title: 'Forbidden', status: 403, code: 'studio.auth.forbidden', detail: "A key's scope holds no more than its maker may do, and the maker's role does not hold readRuns.", details: { permission: 'readRuns' } },
      { status: 403, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    await user.click(within(may).getByRole('checkbox', { name: 'Read runs' }));
    expect(within(may).queryByRole('alert')).not.toBeInTheDocument();
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(may).findByRole('alert')).toHaveTextContent("Your role doesn't allow a key to read runs, so a key you make can't either.");
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();

    // A name the server does not know is its field's problem, in the server's words.
    server.use(http.post(/\/workspaces\/default\/keys$/, () => HttpResponse.json(
      { type: 'x', title: 'Invalid', status: 400, code: 'studio.validation', detail: 'Invalid', errors: [{ field: 'permissions', code: 'invalid', message: "'readRuns' is not a permission of a key's scope." }] },
      { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(may).findByRole('alert')).toHaveTextContent("'readRuns' is not a permission of a key's scope.");
  });

  it('marks a key stale after 90 days without use', () => {
    const now = Date.parse('2026-12-26T00:00:00Z');
    expect(isStale({ createdAt: '2026-08-01T00:00:00Z' }, now)).toBe(true);
    expect(isStale({ createdAt: '2026-08-01T00:00:00Z', lastUsedAt: '2026-12-01T00:00:00Z' }, now)).toBe(false);
    expect(isStale({ createdAt: '2026-11-01T00:00:00Z' }, now)).toBe(false);
  });

  it('makes an embed token with checked origins and revokes one after asking', async () => {
    const { user } = renderApp('/w/default/settings/keys');
    await user.click(await screen.findByRole('button', { name: 'Make an embed token' }));
    const form = await screen.findByRole('dialog', { name: 'Make an embed token' });
    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Intranet');
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'intranet');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    expect(await within(form).findByText('Enter at least one origin, each like https://help.example.com.')).toBeInTheDocument();
    await user.clear(within(form).getByRole('textbox', { name: /Sites that may embed it/ }));
    await user.type(within(form).getByRole('textbox', { name: /Sites that may embed it/ }), 'https://intranet.example.com');
    await user.click(within(form).getByRole('button', { name: 'Make' }));
    const secret = await screen.findByRole('alertdialog', { name: 'Your new embed token' });
    await user.click(within(secret).getByRole('checkbox'));
    await user.click(within(secret).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await user.click(await screen.findByRole('button', { name: 'Revoke Help centre' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Revoke Help centre?' })).getByRole('button', { name: 'Revoke' }));
    await waitFor(() => expect(db.list('embedTokens').some((e) => e.name === 'Help centre')).toBe(false));
  });

  it('keeps retention in days, empty for until deleted', async () => {
    const { user } = renderApp('/w/default/settings/retention');
    const runs = await screen.findByRole('spinbutton', { name: /Keep runs for/ });
    expect(runs).toHaveValue(90);
    expect(screen.getByRole('spinbutton', { name: /Keep transcripts for/ })).toHaveValue(null);
    await user.clear(runs);
    await user.type(runs, '0');
    expect(await screen.findByText('Enter a whole number of days, at least 1.')).toBeInTheDocument();
    await user.clear(runs);
    await user.type(runs, '30');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(db.find('retention', 'default')!.runsDays).toBe(30));
  });
});
