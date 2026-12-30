// Tool credentials (design 12, section 6.9): listed with the tools that read them; set with a value sent once and kept nowhere; changed with the
// value kept when none is typed; tried through a tool; deleted, and not offered while a tool reads one.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';
import { parsePublicFields } from './ToolCredentials';

async function open() {
  const rendered = renderApp('/w/default/catalogue/tools');
  const list = await screen.findByRole('list', { name: 'Tool credentials' });
  return { ...rendered, list };
}

const rowOf = (list: HTMLElement, name: string) => within(list).getAllByRole('listitem').find((li) => li.textContent?.startsWith(name))!;

describe('ToolCredentials', () => {
  it('lists credentials with the tools that read them, and does not offer to delete one in use', async () => {
    const { list } = await open();
    const crm = rowOf(list, 'crm-api');
    expect(crm).toHaveTextContent('Bearer token');
    expect(within(crm).getByRole('link', { name: 'delete-account' })).toHaveAttribute('href', '/w/default/catalogue/tools/delete-account');
    expect(within(crm).getByRole('button', { name: /Read by delete-account/ })).toHaveAttribute('aria-disabled', 'true');
    const basic = rowOf(list, 'billing-basic');
    expect(basic).toHaveTextContent('No tool reads it');
    expect(basic).toHaveTextContent('username: studio');
  });

  it('sets a credential whose value is sent once and kept nowhere', async () => {
    expect(parsePublicFields('user = studio\n\ntokenUrl=https://x/token')).toEqual({ user: 'studio', tokenUrl: 'https://x/token' });
    const sent: Record<string, unknown>[] = [];
    server.use(http.put(/\/tool-credentials\/[^/]+$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user, client } = await open();
    await user.click(screen.getByRole('button', { name: 'Add a credential' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a credential' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'crm-api');
    await user.click(within(dialog).getByRole('button', { name: 'Set' }));
    expect(await within(dialog).findByText('There is already a credential named crm-api.')).toBeInTheDocument();
    await user.clear(within(dialog).getByRole('textbox', { name: /^Name/ }));
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'orders-key');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Kind' }), 'header');
    const value = within(dialog).getByLabelText('Value') as HTMLInputElement;
    expect(value.type).toBe('password');
    await user.type(value, 'sk-orders-secret');
    await user.click(within(dialog).getByRole('button', { name: 'Set' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ kind: 'header', publicFields: {}, value: 'sk-orders-secret' });
    const list = await screen.findByRole('list', { name: 'Tool credentials' });
    await waitFor(() => expect(rowOf(list, 'orders-key')).toHaveTextContent('Header value'));
    expect(db.find('tool-credentials', 'orders-key')).not.toHaveProperty('value');
    expect(document.body.innerHTML).not.toContain('sk-orders-secret');
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain('sk-orders-secret');
  });

  it('changes a credential and keeps its value when none is typed', async () => {
    const sent: Record<string, unknown>[] = [];
    server.use(http.put(/\/tool-credentials\/crm-api$/, async ({ request }) => { sent.push(await request.clone().json() as Record<string, unknown>); }));
    const { user } = await open();
    await user.click(screen.getByRole('button', { name: 'Change crm-api' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change crm-api' });
    expect(within(dialog).queryByRole('textbox', { name: /^Name/ })).not.toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Public fields/ }), 'audience=crm');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ kind: 'bearer', publicFields: { audience: 'crm' } });
  });

  it('tries a credential through a tool and says what happened', async () => {
    const { user } = await open();
    await user.click(screen.getByRole('button', { name: 'Test billing-basic' }));
    const dialog = await screen.findByRole('dialog', { name: 'Test billing-basic' });
    await user.selectOptions(await within(dialog).findByRole('combobox', { name: 'The tool to try it with' }), 'issue-refund');
    await user.click(within(dialog).getByRole('button', { name: 'Run the test' }));
    expect(await within(dialog).findByText('It failed: The service answered 401 Unauthorized.')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await user.click(screen.getByRole('button', { name: 'Test crm-api' }));
    const second = await screen.findByRole('dialog', { name: 'Test crm-api' });
    await user.click(within(second).getByRole('button', { name: 'Run the test' }));
    expect(await within(second).findByText(/^It worked: 200 in/)).toBeInTheDocument();
  });

  it('deletes a credential no tool reads, and shows a refusal when a tool has come to read it', async () => {
    const { user, list } = await open();
    await user.click(within(rowOf(list, 'billing-basic')).getByRole('button', { name: 'Delete billing-basic' }));
    // Meanwhile a tool comes to read it: the server refuses and names the tool.
    db.update('tools', 'tool_lookup', { credential: 'billing-basic' });
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete billing-basic?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await within(confirm).findByText('Still read by lookup-order. Point those tools at another credential first.')).toBeInTheDocument();
    db.update('tools', 'tool_lookup', { credential: undefined });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(db.find('tool-credentials', 'billing-basic')).toBeUndefined();
    await waitFor(() => expect(screen.getByRole('list', { name: 'Tool credentials' })).not.toHaveTextContent('billing-basic'));
  });
});
