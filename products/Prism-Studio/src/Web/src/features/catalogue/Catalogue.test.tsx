// The catalogue's other screens (design 12, section 6.9): tools with their risk and approval, a tool's Test, a tool from one request, the
// OpenAPI import, a skill's files and versions, a guardrail's settings from its type, and secrets written and never shown, a used one refused in the server's
// words, and one a webhook or a channel keeps for itself marked, linked to its owner and neither replaced nor deleted here.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { placeholdersOf } from './Tools';
import { treeOf } from './Library';

describe('Catalogue', () => {
  it('lists tools with their risk and whether a call waits, and tests one', async () => {
    const { user } = renderApp('/w/default/catalogue/tools');
    const list = await screen.findByRole('list', { name: 'Tools' });
    const refund = within(list).getAllByRole('listitem').find((li) => li.textContent?.includes('Issue refund'))!;
    expect(refund).toHaveTextContent('Changes something');
    expect(refund).toHaveTextContent('Waits for approval');
    await user.click(within(list).getByRole('link', { name: 'Lookup order' }));
    const test = await screen.findByRole('region', { name: 'Test' });
    await user.type(within(test).getByRole('textbox', { name: /Order/ }), 'A-1009');
    await user.click(within(test).getByRole('button', { name: 'Run the test' }));
    expect(await within(test).findByText(/ok in/)).toBeInTheDocument();
    expect(test.textContent).toContain('"order": "A-1009"');
  });

  it('makes a tool from one request with its placeholders, and imports operations from OpenAPI', async () => {
    expect(placeholdersOf('https://x/{a}/{b}?q={a}')).toEqual(['a', 'b']);
    const { user } = renderApp('/w/default/catalogue/tools');
    await user.click(await screen.findByRole('button', { name: 'A tool from one request' }));
    const dialog = await screen.findByRole('dialog', { name: 'A tool from one request' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Get invoice');
    await user.type(within(dialog).getByRole('textbox', { name: /Address/ }), 'https://billing.example.com/invoices/{{invoice}');
    expect(dialog).toHaveTextContent('Its inputs: invoice');
    await user.click(within(dialog).getByRole('button', { name: 'Make the tool' }));
    await waitFor(() => expect(db.list('tools').find((x) => x.name === 'Get invoice')).toMatchObject({ risk: 'ReadOnly', request: { method: 'GET' } }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(await screen.findByRole('button', { name: 'Import from OpenAPI' }));
    const importing = await screen.findByRole('dialog', { name: 'Import from OpenAPI' });
    await user.type(within(importing).getByRole('textbox', { name: 'Or its address' }), 'https://api.example.com/openapi.json');
    await user.click(within(importing).getByRole('button', { name: 'Read' }));
    expect(await within(importing).findByRole('checkbox', { name: /GET \/orders\/\{id\}/ })).toBeChecked();
    expect(within(importing).getByRole('checkbox', { name: /POST \/orders\/\{id\}\/cancel/ })).not.toBeChecked();
    await user.click(within(importing).getByRole('button', { name: 'Add 1 tool' }));
    await waitFor(() => expect(db.list('tools').some((x) => x.name === 'Get an order')).toBe(true));
  });

  it('shows a skill\'s files as a tree and its versions with what they changed', async () => {
    expect(treeOf(['b.md', 'a/x.md', 'a/y.md']).map((n) => n.name)).toEqual(['a', 'b.md']);
    renderApp('/w/default/catalogue/skills');
    const skill = await screen.findByRole('region', { name: 'House tone' });
    const files = within(skill).getByRole('list', { name: 'Files of House tone' });
    expect(within(files).getByRole('list', { name: 'In examples' })).toHaveTextContent('refund.md');
    expect(await within(skill).findByText(/added examples\/apology\.md · changed SKILL\.md/)).toBeInTheDocument();
  });

  it('adds a guardrail with settings from its type, required of every agent', async () => {
    const { user } = renderApp('/w/default/catalogue/guardrails');
    expect(await screen.findByRole('list', { name: 'Guardrails' })).toHaveTextContent('Required of every agent');
    await user.click(screen.getByRole('button', { name: 'Add a guardrail' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a guardrail' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'contact');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Entities' }), 'contact');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'What a finding does' }), 'escalate');
    await user.click(within(dialog).getByRole('switch', { name: 'Required of every agent' }));
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(db.list('guardrails').find((g) => g.slug === 'contact')).toMatchObject({ guardrail: 'pii-mask', settings: { entities: 'contact' }, onFinding: 'escalate', required: true }));
  });

  it('sets a secret without ever showing it, and names what uses one before it is deleted', async () => {
    const { user } = renderApp('/w/default/catalogue/secrets');
    await screen.findByRole('list', { name: 'Secrets' });
    await user.click(screen.getByRole('button', { name: 'Add a secret' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a secret' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'billing-key');
    await user.type(within(dialog).getByLabelText('Value'), 'hunter2-hunter2');
    await user.click(within(dialog).getByRole('button', { name: 'Set' }));
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Secrets' })).getByText('billing-key')).toBeInTheDocument());
    expect(document.body.innerHTML).not.toContain('hunter2');
    await user.click(screen.getByRole('button', { name: 'Delete openai-key' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete openai-key?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    // The server refuses in a sentence, with no list of users: the sentence is what is shown.
    expect(await within(confirm).findByText('A tool credential names the secret: remove it first.')).toBeInTheDocument();
    expect(db.find('secrets', 'openai-key')).toBeDefined();
  });

  it('marks a secret a webhook or a channel keeps for itself, links to where it is managed, and offers neither Replace nor Delete', async () => {
    renderApp('/w/default/catalogue/secrets');
    const list = await screen.findByRole('list', { name: 'Secrets' });
    const row = (name: string) => within(list).getByText(name).closest('li')!;
    expect(row('webhook-invoice-hook')).toHaveTextContent('Managed by the webhook of Invoice webhook. Change or delete it there.');
    expect(await within(row('webhook-invoice-hook')).findByRole('link', { name: 'the webhook of Invoice webhook' })).toHaveAttribute('href', '/w/default/apps/invoice-hook/triggers');
    expect(within(row('channel-finance-slack')).getByRole('link', { name: 'the channel Finance Slack' })).toHaveAttribute('href', '/w/default/apps/invoice-slack/channels');
    expect(within(row('webhook-out-operations')).getByRole('link', { name: 'the outbound webhook Operations alerts' })).toHaveAttribute('href', '/w/default/settings/webhooks');
    for (const managed of ['webhook-invoice-hook', 'channel-finance-slack', 'webhook-out-operations']) {
      expect(within(row(managed)).queryByRole('button', { name: 'Replace' })).not.toBeInTheDocument();
      expect(within(row(managed)).queryByRole('button', { name: `Delete ${managed}` })).not.toBeInTheDocument();
    }
    // A secret a person wrote keeps both.
    expect(row('crm-token')).not.toHaveTextContent('Managed by');
    expect(within(row('crm-token')).getByRole('button', { name: 'Replace' })).toBeInTheDocument();
    expect(within(row('crm-token')).getByRole('button', { name: 'Delete crm-token' })).toBeInTheDocument();
  });

  it('says whose a managed secret is when its name is given to a new secret, and when it became managed since the list was read', async () => {
    const { user } = renderApp('/w/default/catalogue/secrets');
    await screen.findByRole('list', { name: 'Secrets' });
    await user.click(screen.getByRole('button', { name: 'Add a secret' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a secret' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'channel-finance-slack');
    await user.type(within(dialog).getByLabelText('Value'), 'hunter2-hunter2');
    await user.click(within(dialog).getByRole('button', { name: 'Set' }));
    expect(await within(dialog).findByText("The secret 'channel-finance-slack' belongs to the channel 'Finance Slack': its value changes there.")).toBeInTheDocument();
    expect(db.find('secrets', 'channel-finance-slack')).toMatchObject({ version: 1 });
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    // An outbound webhook took crm-token for itself after the list was read: the deletion is refused in the server's words, and the list marks it.
    db.update('secrets', 'crm-token', { managedBy: { kind: 'webhook_subscription', id: '0190f0aa-0000-7000-8000-0000000e5b01' } });
    await user.click(screen.getByRole('button', { name: 'Delete crm-token' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete crm-token?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await within(confirm).findByText("The secret 'crm-token' belongs to the outbound webhook 0190f0aa-0000-7000-8000-0000000e5b01: it is deleted with it.")).toBeInTheDocument();
    expect(db.find('secrets', 'crm-token')).toBeDefined();
    await user.click(within(confirm).getByRole('button', { name: 'Cancel' }));
    const row = (await screen.findByText('crm-token')).closest('li')!;
    await waitFor(() => expect(row).toHaveTextContent('Managed by an outbound webhook. Change or delete it there.'));
    expect(within(row).queryByRole('button', { name: 'Delete crm-token' })).not.toBeInTheDocument();
  });
});
