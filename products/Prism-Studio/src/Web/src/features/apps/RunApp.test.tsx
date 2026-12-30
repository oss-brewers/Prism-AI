// Running an app from its page and deleting it (design 12, section 6.5): a run started with its input, its answer followed as it streams
// and linked to the run; the form its live version declares, each field by its type; a refusal said in words; Delete asking first, naming what goes, and a viewer offered neither change.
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

  it('builds the form from the fields the live version declares, checks them, and sends each as its type', async () => {
    let sent: unknown;
    server.events.on('request:start', ({ request }) => {
      if (request.method === 'POST' && request.url.endsWith('/apps/invoice-hook/runs')) void request.clone().json().then((b: unknown) => { sent = b; });
    });
    const { user } = renderApp('/w/default/apps/invoice-hook');
    await user.click(await screen.findByRole('button', { name: 'Run' }));
    const dialog = await screen.findByRole('dialog', { name: 'Run Invoice webhook' });
    const form = within(dialog).getByRole('group', { name: 'Fields' });
    expect(form).toHaveTextContent('The form of version 2, which is live.');
    expect(within(dialog).queryByRole('textbox', { name: /^Fields \(JSON\)/ })).not.toBeInTheDocument();
    // A file cannot travel with a run started here: the field is left out, and the form says so.
    expect(within(form).getByRole('note')).toHaveTextContent("Scan of the invoiceA file. A run started here can't carry a file, so this field is left out.");
    expect(within(form).getByRole('textbox', { name: /^Amount/ })).toHaveAccessibleDescription('The invoice total, without tax.');
    expect(within(form).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose…', 'EUR', 'GBP', 'USD']);

    await user.type(within(dialog).getByRole('textbox', { name: /^Message/ }), 'Invoice 2026-118');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    expect(await within(form).findByText('Give Supplier.')).toBeInTheDocument();
    expect(within(form).getByText('Give Amount.')).toBeInTheDocument();
    expect(within(form).getByText('Give Currency.')).toBeInTheDocument();
    expect(sent).toBeUndefined();

    await user.type(within(form).getByRole('textbox', { name: /^Supplier/ }), 'Northwind');
    await user.type(within(form).getByRole('textbox', { name: /^Amount/ }), 'twelve');
    await user.selectOptions(within(form).getByRole('combobox', { name: /^Currency/ }), 'GBP');
    await user.click(within(form).getByRole('checkbox', { name: 'Pay within a week' }));
    await user.type(within(form).getByRole('textbox', { name: /^Lines/ }), '[[{{"sku":"A1"');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    expect(await within(form).findByText('Amount is a number, such as 12 or 0.5.')).toBeInTheDocument();
    expect(within(form).getByText(/^Lines is JSON/)).toBeInTheDocument();
    expect(sent).toBeUndefined();

    await user.clear(within(form).getByRole('textbox', { name: /^Amount/ }));
    await user.type(within(form).getByRole('textbox', { name: /^Amount/ }), '1250.5');
    await user.type(within(form).getByRole('textbox', { name: /^Lines/ }), ',"qty":2}]');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    expect(await within(within(dialog).getByRole('region', { name: 'Result' })).findByText('Done: Invoice 2026-118')).toBeInTheDocument();
    server.events.removeAllListeners();
    // Each value under its field's name, as its type; the empty Notes and the file are left out.
    expect(sent).toEqual({
      input: { text: 'Invoice 2026-118', fields: { supplier: 'Northwind', amount: 1250.5, currency: 'GBP', urgent: true, lines: [{ sku: 'A1', qty: 2 }] } },
      stream: true,
    });
  });

  it('says that a run will fail when the form requires a file, and shows the Start step\'s refusal', async () => {
    const version = db.find('versions', 'ver_invoice_2')!;
    const document = version.document as { nodes: { config: { inputs: Record<string, unknown>[] } }[] };
    db.update('versions', version.id, { document: { ...document, nodes: [{ ...document.nodes[0], config: { mode: 'task', inputs: [{ name: 'scan', label: 'Scan of the invoice', type: 'file', required: true }] } }] } });
    const frames = [
      'id: 1\nevent: run.started\ndata: {"runId":"run_refused","design":"invoice-flow","version":2,"mode":"live"}\n\n',
      'id: 2\nevent: run.failed\ndata: {"runId":"run_refused","code":"begin.inputs_invalid","message":"The run\'s input does not fit the form: \'scan\' is required."}\n\n',
    ];
    server.use(http.post(/\/apps\/invoice-hook\/runs$/, () => new HttpResponse(frames.join(''), { headers: { 'Content-Type': 'text/event-stream' } })));
    const { user } = renderApp('/w/default/apps/invoice-hook');
    await user.click(await screen.findByRole('button', { name: 'Run' }));
    const dialog = await screen.findByRole('dialog', { name: 'Run Invoice webhook' });
    expect(within(dialog).getByRole('note')).toHaveTextContent("A file, which the app requires. A run started here can't carry a file, so this run will fail at the app's Start step.");
    await user.type(within(dialog).getByRole('textbox', { name: /^Message/ }), 'Invoice 2026-118');
    await user.click(within(dialog).getByRole('button', { name: 'Run' }));
    const result = within(dialog).getByRole('region', { name: 'Result' });
    expect(await within(result).findByRole('alert')).toHaveTextContent("The run's input does not fit the form: 'scan' is required.");
    expect(within(result).getByText('Failed')).toBeInTheDocument();
  });

  it('keeps the fields as JSON for an app whose live version declares no form', async () => {
    const { user } = renderApp('/w/default/apps/triage-api');
    await user.click(await screen.findByRole('button', { name: 'Run' }));
    const dialog = await screen.findByRole('dialog', { name: 'Run Triage API' });
    expect(within(dialog).getByRole('textbox', { name: /^Fields \(JSON\)/ })).toBeInTheDocument();
    expect(within(dialog).queryByRole('group', { name: 'Fields' })).not.toBeInTheDocument();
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
