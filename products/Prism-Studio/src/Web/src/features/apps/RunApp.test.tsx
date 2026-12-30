// Running an app from its page and deleting it (design 12, section 6.5): a run started with its input, its answer followed as it streams
// and linked to the run; a refusal said in words; Delete asking first, naming what goes, and a viewer offered neither change.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('Run an app', () => {
  it('runs an API app with its input, follows the answer and links to the run', async () => {
    let sent: unknown;
    server.events.on('request:start', ({ request }) => {
      if (request.method === 'POST' && request.url.endsWith('/apps/triage-api/runs')) void request.clone().json().then((b: unknown) => { sent = b; });
    });
    const { user } = renderApp('/w/default/apps/triage-api');
    await user.click(await screen.findByRole('button', { name: 'Run' }));
    const dialog = await screen.findByRole('dialog', { name: 'Run Triage API' });
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    expect(await within(dialog).findByText('Give the app a message.')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Message/ }), 'Order A-1009 arrived damaged');
    await user.type(within(dialog).getByRole('textbox', { name: /^Fields/ }), '{{ "order": "A-1009" }');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    const result = within(dialog).getByRole('region', { name: 'Result' });
    expect(await within(result).findByText('Done: Order A-1009 arrived damaged')).toBeInTheDocument();
    expect(within(result).getByRole('link', { name: /^Open run run_/ })).toHaveAttribute('href', expect.stringMatching(/^\/w\/default\/runs\/run_/));
    expect(within(result).getByText('Succeeded')).toBeInTheDocument();
    server.events.removeAllListeners();
    expect(sent).toEqual({ input: { text: 'Order A-1009 arrived damaged', fields: { order: 'A-1009' } }, stream: true });
  });

  it('says why a run was refused', async () => {
    server.use(http.post(/\/apps\/triage-api\/runs$/, () => HttpResponse.json(
      { title: 'The app is disabled.', status: 409, code: 'studio.app.disabled', retryable: false }, { status: 409, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/apps/triage-api');
    await user.click(await screen.findByRole('button', { name: 'Run' }));
    const dialog = await screen.findByRole('dialog', { name: 'Run Triage API' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Message/ }), 'Hello');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    expect(await within(dialog).findByRole('alert')).toHaveAttribute('data-code', 'studio.app.disabled');
  });

  it('offers no Run for a chat app, which has its own page', async () => {
    renderApp('/w/default/apps/support-chat');
    expect(await screen.findByRole('button', { name: 'Chat' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Run' })).not.toBeInTheDocument();
  });
});

describe('Delete an app', () => {
  it('asks first, naming what goes, then deletes the app and returns to the apps', async () => {
    const { user, router } = renderApp('/w/default/apps/triage-api');
    expect(await screen.findByRole('heading', { name: 'Triage API', level: 1 })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Triage API?' });
    expect(confirm).toHaveTextContent(/conversations, schedules, webhook, channels, embed tokens and history of live versions are deleted/);
    expect(confirm).toHaveTextContent('Its runs stay in Runs.');
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/apps'));
    expect(db.find('apps', 'triage-api')).toBeUndefined();
    const grid = await screen.findByRole('list', { name: 'Apps' });
    expect(within(grid).queryByText('Triage API')).not.toBeInTheDocument();
  });

  it('keeps the app when the server refuses', async () => {
    server.use(http.delete(/\/apps\/triage-api$/, () => HttpResponse.json(
      { title: 'Forbidden.', status: 403, code: 'studio.auth.forbidden', retryable: false }, { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user, router } = renderApp('/w/default/apps/triage-api');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Triage API?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await within(confirm).findByRole('alert')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/w/default/apps/triage-api');
    expect(db.find('apps', 'triage-api')).toBeDefined();
  });
});
