// A tool's page (design 12, section 6.9): its descriptor, source settings, credential and Test; a change sent back whole; switched off with Undo;
// deleted after a confirmation, and refused while a live version uses it; a built-in tool only switched; a builder reads and tries it; an
// imported tool's server shown, sent back as it was, and changed to an address an administrator gives.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { parsePlacement, placementText, toolBody, asToolDetail } from '@/api/tools';

const asRole = (role: string) => server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({
  ...db.list('me')[0], workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role }],
})));

describe('ToolPage', () => {
  it('shows a tool\'s source and credential, and saves a change with the rest of its registration', async () => {
    const sent: Record<string, unknown>[] = [];
    server.use(http.put(/\/tools\/delete-account$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user } = renderApp('/w/default/catalogue/tools/delete-account');
    const overview = await screen.findByRole('region', { name: 'Delete account' });
    expect(overview).toHaveTextContent('From one HTTP request');
    expect(overview).toHaveTextContent('Reads the credential crm-api unless a design names another');
    const form = screen.getByRole('form', { name: 'Its registration' });
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
    const description = within(form).getByRole('textbox', { name: /^Description/ });
    await user.clear(description);
    await user.type(description, 'Closes a customer account for good.');
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Where the credential goes' }), 'header');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    expect(await within(form).findByText('Name the header or parameter.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await user.type(within(form).getByRole('textbox', { name: 'Header' }), 'X-Api-Key');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({
      name: 'Delete account', description: 'Closes a customer account for good.', risk: 'Destructive', credential: 'crm-api', modelName: 'delete_account',
      request: { method: 'DELETE', url: 'https://crm.internal/accounts/{account}', credentialPlacement: 'header:X-Api-Key' },
    });
    await waitFor(() => expect(db.find('tools', 'delete-account')).toMatchObject({ description: 'Closes a customer account for good.', settings: { credentialPlacement: 'header:X-Api-Key' } }));
  });

  it('sends an imported tool back as its description and operation, and places the server\'s field errors', async () => {
    expect(placementText(parsePlacement('query:key'))).toBe('query:key');
    expect(parsePlacement(undefined)).toEqual({ kind: 'bearer' });
    const lookup = asToolDetail(db.find('tools', 'lookup-order') as never);
    expect(toolBody(lookup, { name: 'Lookup order', description: 'x', risk: 'ReadOnly', credential: '', placement: { kind: 'bearer' }, timeoutSeconds: 30, inputSchema: { type: 'object' }, sharing: 'workspace' }))
      .toMatchObject({ source: 'openapi', document: 'a'.repeat(64), operation: 'getOrder', server: 'https://api.example.com', credential: null, timeoutSeconds: 30 });
    server.use(http.put(/\/tools\/lookup-order$/, () => HttpResponse.json({
      type: 'x', title: 'Invalid', status: 400, code: 'studio.validation', detail: 'Invalid', errors: [{ field: 'timeoutSeconds', code: 'invalid', message: 'A call\'s time limit is 1 to 600 seconds.' }],
    }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/catalogue/tools/lookup-order');
    const form = await screen.findByRole('form', { name: 'Its registration' });
    expect(within(form).queryByRole('textbox', { name: /Address/ })).not.toBeInTheDocument();
    await user.clear(within(form).getByRole('textbox', { name: 'Name' }));
    await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'Find order');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    expect(await within(form).findByText('A call\'s time limit is 1 to 600 seconds.')).toBeInTheDocument();
    expect(within(form).getByText('Some fields need your attention.')).toBeInTheDocument();
  });

  it('shows an imported tool\'s server, sends it back as it was, and takes another address in its place', async () => {
    const sent: Record<string, unknown>[] = [];
    server.use(http.put(/\/tools\/lookup-order$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user } = renderApp('/w/default/catalogue/tools/lookup-order');
    const overview = await screen.findByRole('region', { name: 'Lookup order' });
    expect(overview).toHaveTextContent('From an OpenAPI description: the operation getOrder, at the server https://api.example.com');
    const form = screen.getByRole('form', { name: 'Its registration' });
    expect(within(form).getByRole('textbox', { name: 'Server' })).toHaveValue('https://api.example.com');

    // A change that leaves the server alone sends the one the tool was registered with, not the description's first.
    const description = within(form).getByRole('textbox', { name: /^Description/ });
    await user.clear(description);
    await user.type(description, 'Finds an order.');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ source: 'openapi', operation: 'getOrder', server: 'https://api.example.com', description: 'Finds an order.' });

    // Another address in its place: checked here, then sent and shown.
    const again = await screen.findByRole('form', { name: 'Its registration' });
    const address = within(again).getByRole('textbox', { name: 'Server' });
    await user.clear(address);
    await user.click(within(again).getByRole('button', { name: 'Save' }));
    expect(await within(again).findByText("Give the server's address, starting with http:// or https://.")).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    await user.type(address, 'https://eu.api.example.com');
    await user.click(within(again).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]).toMatchObject({ server: 'https://eu.api.example.com' });
    await waitFor(() => expect(screen.getByRole('region', { name: 'Lookup order' })).toHaveTextContent('at the server https://eu.api.example.com'));
    expect(db.find('tools', 'lookup-order')).toMatchObject({ origin: { kind: 'openapi', operation: 'getOrder', server: 'https://eu.api.example.com' } });
  });

  it('places the server\'s refusal of an imported tool\'s server on its field, and leaves a tool without a recorded server alone', async () => {
    server.use(http.put(/\/tools\/lookup-order$/, () => HttpResponse.json({
      type: 'x', title: 'Invalid', status: 400, code: 'studio.validation', detail: 'Invalid',
      errors: [{ field: 'server', code: 'invalid', message: "The description names no absolute http or https server: give the server's address." }],
    }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/catalogue/tools/lookup-order');
    const form = await screen.findByRole('form', { name: 'Its registration' });
    const address = within(form).getByRole('textbox', { name: 'Server' });
    await user.clear(address);
    await user.type(address, 'https://nowhere.example.com');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    expect(await within(form).findByText("The description names no absolute http or https server: give the server's address.")).toBeInTheDocument();

    // A tool registered before the server was recorded: none is shown, and none is sent, so the server keeps the one it works out.
    const refund = asToolDetail(db.find('tools', 'issue-refund') as never);
    expect(refund.origin?.server).toBeUndefined();
    const body = toolBody(refund, { name: 'Issue refund', description: 'x', risk: 'StateChanging', credential: '', placement: { kind: 'bearer' }, timeoutSeconds: 30, inputSchema: { type: 'object' }, sharing: 'workspace' });
    expect(body).not.toHaveProperty('server');
    expect(toolBody(refund, { name: 'Issue refund', description: 'x', risk: 'StateChanging', credential: '', placement: { kind: 'bearer' }, timeoutSeconds: 30, inputSchema: { type: 'object' }, sharing: 'workspace', server: ' https://pay.example.com ' }))
      .toMatchObject({ server: 'https://pay.example.com' });
  });

  it('switches a tool off with Undo, and refuses to delete one a live version uses', async () => {
    const { user } = renderApp('/w/default/catalogue/tools/issue-refund');
    await user.click(await screen.findByRole('switch', { name: 'Switched on' }));
    await waitFor(() => expect(db.find('tools', 'issue-refund')!.enabled).toBe(false));
    expect(await screen.findByText('Issue refund is switched off. Designs that name it won\'t publish.')).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(db.find('tools', 'issue-refund')!.enabled).toBe(true));
    await user.click(screen.getByRole('button', { name: 'Delete tool' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Issue refund?' });
    expect(confirm).toHaveTextContent('Designs that name it can\'t be published');
    await user.click(within(confirm).getByRole('button', { name: 'Delete tool' }));
    expect(await within(confirm).findByText('Live versions use it: support/refund-agent@3. Take it out of those first.')).toBeInTheDocument();
    expect(db.find('tools', 'issue-refund')).toBeDefined();
  });

  it('deletes a tool and goes back to the list', async () => {
    const { user, router } = renderApp('/w/default/catalogue/tools/lookup-order');
    await user.click(await screen.findByRole('button', { name: 'Delete tool' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Delete Lookup order?' })).getByRole('button', { name: 'Delete tool' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/catalogue/tools'));
    expect(db.find('tools', 'lookup-order')).toBeUndefined();
    const list = await screen.findByRole('list', { name: 'Tools' });
    expect(list).not.toHaveTextContent('Lookup order');
  });

  it('only switches a built-in tool', async () => {
    server.use(http.get(/\/tools\/web-search$/, () => HttpResponse.json({
      id: 't-b', slug: 'web-search', name: 'Web search', description: 'Searches the web.', source: 'web-search', risk: 'ReadOnly', registrationHash: 'b', enabled: false, builtin: true, sharing: 'workspace',
      descriptor: { name: 'web_search', description: 'Searches the web.', parameterSchema: { type: 'object' }, risk: 'ReadOnly' },
    })));
    renderApp('/w/default/catalogue/tools/web-search');
    const overview = await screen.findByRole('region', { name: 'Web search' });
    expect(overview).toHaveTextContent('Built into Studio');
    expect(within(overview).getByText('Switched off')).toBeInTheDocument();
    expect(within(overview).getByRole('switch')).not.toBeChecked();
    expect(screen.queryByRole('form', { name: 'Its registration' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete tool' })).not.toBeInTheDocument();
  });

  it('lets a builder read and try a tool, with another credential, but not change it', async () => {
    asRole('builder');
    const sent: Record<string, unknown>[] = [];
    server.use(http.post(/\/tools\/delete-account:test$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user } = renderApp('/w/default/catalogue/tools/delete-account');
    await screen.findByRole('region', { name: 'Delete account' });
    expect(screen.queryByRole('form', { name: 'Its registration' })).not.toBeInTheDocument();
    expect(screen.queryByRole('switch')).not.toBeInTheDocument();
    const test = screen.getByRole('region', { name: 'Test' });
    await user.selectOptions(await within(test).findByRole('combobox', { name: 'Try it with' }), 'billing-basic');
    await user.click(within(test).getByRole('button', { name: 'Run the test' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ credential: 'billing-basic' });
  });

  it('says so when the tool does not exist', async () => {
    renderApp('/w/default/catalogue/tools/no-such-tool');
    expect(await screen.findByText('This doesn\'t exist, or you can\'t see it.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All tools' })).toBeInTheDocument();
  });
});
