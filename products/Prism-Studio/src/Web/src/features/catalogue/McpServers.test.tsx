// MCP servers (design 12, section 6.9): registered with a header whose value is typed once and kept as a secret; a server's page that changes
// its registration (the kept header sent back by its secret's name, risks by tool, the tools offered), switches it off with Undo, and deletes it
// after a confirmation, refused while a live version uses it.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('McpServers', () => {
  it('registers a server with a header value that is kept as a secret and never shown', async () => {
    const sent: Record<string, unknown>[] = [];
    server.use(http.post(/\/mcp-servers$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user, router, client } = renderApp('/w/default/catalogue/mcp');
    await screen.findByRole('region', { name: 'CRM' });
    await user.click(screen.getByRole('button', { name: 'Register an MCP server' }));
    const dialog = await screen.findByRole('dialog', { name: 'Register an MCP server' });
    await user.click(within(dialog).getByRole('button', { name: 'Add a header' }));
    await user.click(within(dialog).getByRole('button', { name: 'Register' }));
    expect(await within(dialog).findByText('Give it a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Use an http:// or https:// address with no user name or password in it.')).toBeInTheDocument();
    expect(within(dialog).getByText('Use letters, digits and hyphens, at most 100 characters.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Billing');
    await user.type(within(dialog).getByRole('textbox', { name: /^Address/ }), 'https://user:pw@mcp.billing.example');
    await user.type(within(dialog).getByRole('textbox', { name: 'Header' }), 'X-Api-Key');
    await user.click(within(dialog).getByRole('button', { name: 'Register' }));
    expect(await within(dialog).findByText('Use an http:// or https:// address with no user name or password in it.')).toBeInTheDocument();
    expect(within(dialog).getByText('Type its value, or take it from a secret.')).toBeInTheDocument();
    const address = within(dialog).getByRole('textbox', { name: /^Address/ });
    await user.clear(address);
    await user.type(address, 'https://mcp.billing.example/mcp');
    await user.type(within(dialog).getByLabelText('Value'), 'billing-secret-value');
    await user.click(within(dialog).getByRole('button', { name: 'Register' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/catalogue/mcp/billing'));
    expect(sent[0]).toEqual({ name: 'Billing', url: 'https://mcp.billing.example/mcp', defaultRisk: 'StateChanging', headers: {}, headerValues: { 'X-Api-Key': 'billing-secret-value' }, toolRisks: {}, allowedTools: null });
    expect(db.find('mcp-servers', 'billing')).toMatchObject({ headers: { 'X-Api-Key': 'mcp-billing-x-api-key' } });
    expect(await screen.findByText('No list accepted yet: agents are offered none of its tools.')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Keep the value in mcp-billing-x-api-key' })).toBeInTheDocument();
    expect(document.body.innerHTML).not.toContain('billing-secret-value');
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain('billing-secret-value');
  });

  it('changes a server\'s registration, keeping its header by the secret\'s name', async () => {
    const sent: Record<string, unknown>[] = [];
    server.use(http.put(/\/mcp-servers\/crm$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user } = renderApp('/w/default/catalogue/mcp');
    await user.click(await screen.findByRole('link', { name: 'CRM' }));
    const form = await screen.findByRole('form', { name: 'Its registration' });
    expect(within(form).getByRole('group', { name: 'Authorization' })).toBeInTheDocument();
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Risk of update-address' }), 'Destructive');
    await user.click(within(form).getByRole('checkbox', { name: 'Offer find-customer to agents' }));
    await user.click(within(form).getByRole('button', { name: 'Add a header' }));
    const added = within(form).getByRole('group', { name: 'New header' });
    await user.type(within(added).getByRole('textbox', { name: 'Header' }), 'X-Tenant');
    await user.selectOptions(within(form).getAllByRole('combobox', { name: 'Its value' })[1]!, 'secret');
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Secret or credential' }), 'crm-token');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({
      name: 'CRM', url: 'https://mcp.crm.internal', defaultRisk: 'StateChanging', headers: { Authorization: 'mcp-crm-authorization', 'X-Tenant': 'crm-token' },
      toolRisks: { 'update-address': 'Destructive' }, allowedTools: ['update-address'],
    });
    await waitFor(() => expect(db.find('mcp-servers', 'crm')).toMatchObject({ allowedTools: ['update-address'], toolRisks: { 'update-address': 'Destructive' } }));
  });

  it('switches a server off with Undo, and refuses to delete one a live version uses', async () => {
    db.update('mcp-servers', 'mcp_crm', { liveVersions: ['support/triage-agent@7'] });
    const { user } = renderApp('/w/default/catalogue/mcp/crm');
    await user.click(await screen.findByRole('switch', { name: 'Switched on' }));
    await waitFor(() => expect(db.find('mcp-servers', 'crm')!.enabled).toBe(false));
    await user.click(await screen.findByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(db.find('mcp-servers', 'crm')!.enabled).toBe(true));
    await user.click(screen.getByRole('button', { name: 'Delete server' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete CRM?' });
    expect(confirm).toHaveTextContent('Agents stop being offered its tools');
    await user.click(within(confirm).getByRole('button', { name: 'Delete server' }));
    expect(await within(confirm).findByText('Live versions use it: support/triage-agent@7. Take it out of those first.')).toBeInTheDocument();
    expect(db.find('mcp-servers', 'crm')).toBeDefined();
  });

  it('deletes a server and offers to register one when none is left', async () => {
    const { user, router } = renderApp('/w/default/catalogue/mcp/crm');
    await user.click(await screen.findByRole('button', { name: 'Delete server' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Delete CRM?' })).getByRole('button', { name: 'Delete server' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/catalogue/mcp'));
    expect(await screen.findByText('No MCP servers yet')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Register an MCP server' })).toBeInTheDocument();
    expect(db.find('mcp-servers', 'crm')).toBeUndefined();
  });

  it('says so when the server does not exist', async () => {
    renderApp('/w/default/catalogue/mcp/nothing');
    expect(await screen.findByText('This doesn\'t exist, or you can\'t see it.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All MCP servers' })).toBeInTheDocument();
  });
});
