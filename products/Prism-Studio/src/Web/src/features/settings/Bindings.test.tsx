// Context bindings under Settings (design 12, section 6.12; design 08, section 2.3): an administrator connects the workspace over HTTP with a
// secret of the workspace, or in process; an address off the operator's list and an identifier in use are refused on their fields. A binding's
// name, address and credential are changed, only what changed being sent, and a new address is checked again; a binding is removed after a
// confirmation that says what stays in Prism-RAG, and one still in use is refused with what uses it as links.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

async function openAdd(user: ReturnType<typeof renderApp>['user']) {
  await user.click(await screen.findByRole('button', { name: 'Add binding' }));
  return screen.findByRole('dialog', { name: 'Connect to the context component' });
}

describe('Context bindings', () => {
  it('connects the workspace over HTTP with a secret holding the key', async () => {
    const sent: unknown[] = [];
    server.events.on('request:start', ({ request }) => { if (request.method === 'POST' && request.url.endsWith('/context-bindings')) void request.clone().json().then((b) => sent.push(b)); });
    const { user } = renderApp('/w/default/settings/bindings');
    const dialog = await openAdd(user);
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Legal archive');
    expect(within(dialog).getByRole('textbox', { name: /^Identifier/ })).toHaveValue('legal-archive');
    await user.type(within(dialog).getByRole('textbox', { name: /^Address/ }), 'https://legal.internal');
    await within(dialog).findByRole('option', { name: 'crm-token' });
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /Credential/ }), 'crm-token');
    await user.click(within(dialog).getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('Connected Legal archive. Check it to see that it answers.')).toBeInTheDocument();
    server.events.removeAllListeners();
    expect(sent).toEqual([{ id: 'legal-archive', name: 'Legal archive', mode: 'http', url: 'https://legal.internal', credentialSecret: 'crm-token' }]);
    const binding = await screen.findByRole('group', { name: 'Legal archive' });
    expect(binding).toHaveTextContent('Not checked');
    expect(binding).toHaveTextContent('https://legal.internal');
  });

  it('connects in process without an address', async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    const dialog = await openAdd(user);
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Local');
    await user.click(within(dialog).getByRole('radio', { name: "In process, in Studio's own host" }));
    expect(within(dialog).queryByRole('textbox', { name: /^Address/ })).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Connect' }));
    expect(await screen.findByRole('group', { name: 'Local' })).toHaveTextContent('In process');
    expect(db.find('context-bindings', 'local')).toMatchObject({ mode: 'inprocess' });
  });

  it('checks the form before sending, and places the server\'s refusals on their fields', async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    const dialog = await openAdd(user);
    await user.click(within(dialog).getByRole('button', { name: 'Connect' }));
    expect(within(dialog).getByText('A binding needs a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('A binding over HTTP needs an address.')).toBeInTheDocument();

    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Elsewhere');
    await user.type(within(dialog).getByRole('textbox', { name: /^Address/ }), 'https://rag.example.com');
    await user.click(within(dialog).getByRole('button', { name: 'Connect' }));
    expect(await within(dialog).findByText("The address is not on the operator's list of Prism-RAG addresses.")).toBeInTheDocument();
    expect(db.find('context-bindings', 'elsewhere')).toBeUndefined();

    const id = within(dialog).getByRole('textbox', { name: /^Identifier/ });
    await user.clear(id);
    await user.type(id, 'main');
    expect(within(dialog).getByText('The workspace has a binding with this identifier already.')).toBeInTheDocument();
  });

  it('changes a binding\'s name, sending only the name, and keeps what the last check found', async () => {
    const sent: unknown[] = [];
    server.use(http.patch(/\/context-bindings\/main$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user } = renderApp('/w/default/settings/bindings');
    const binding = await screen.findByRole('group', { name: 'Main knowledge' });
    expect(binding).toHaveTextContent('Reachable');
    await user.click(within(binding).getByRole('button', { name: 'Edit Main knowledge' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change Main knowledge' });
    expect(dialog).toHaveTextContent("Its identifier, main, and how it connects can't be changed.");
    expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
    expect(within(dialog).getByRole('textbox', { name: /^Address/ })).toHaveValue('https://context.internal');

    // The name alone: the address and the credential are left out, so they stay, and the last check still holds.
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await user.clear(name);
    await user.type(name, 'Main library');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Main library saved.')).toBeInTheDocument();
    expect(sent).toEqual([{ name: 'Main library' }]);
    expect(await screen.findByRole('group', { name: 'Main library' })).toHaveTextContent('Reachable');
    expect(db.find('context-bindings', 'main')).toMatchObject({ name: 'Main library', url: 'https://context.internal', state: 'reachable' });
  });

  it('changes a binding\'s address and credential, and shows it as not checked until it is checked again', async () => {
    const sent: unknown[] = [];
    server.use(http.patch(/\/context-bindings\/main$/, async ({ request }) => { sent.push(await request.clone().json()); }));
    const { user } = renderApp('/w/default/settings/bindings');
    const binding = await screen.findByRole('group', { name: 'Main knowledge' });
    await user.click(within(binding).getByRole('button', { name: 'Check' }));
    expect(await within(binding).findByRole('status')).toHaveTextContent('Reached, version 5.0.3');
    await user.click(within(binding).getByRole('button', { name: 'Edit Main knowledge' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change Main knowledge' });
    const address = within(dialog).getByRole('textbox', { name: /^Address/ });
    await user.clear(address);
    await user.type(address, 'https://library.internal');
    await within(dialog).findByRole('option', { name: 'crm-token' });
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /Credential/ }), 'crm-token');
    expect(within(dialog).getByRole('status')).toHaveTextContent('the binding shows as not checked until you check it again');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Main knowledge saved. Check it to see that it answers.')).toBeInTheDocument();
    expect(sent).toEqual([{ url: 'https://library.internal', credentialSecret: 'crm-token' }]);
    await waitFor(() => expect(screen.getByRole('group', { name: 'Main knowledge' })).toHaveTextContent('Not checked'));
    // What the last check here found is gone with the old address.
    expect(screen.getByRole('group', { name: 'Main knowledge' })).not.toHaveTextContent('Reached, version 5.0.3');
    expect(screen.getByRole('group', { name: 'Main knowledge' })).toHaveTextContent('https://library.internal');
    expect(db.find('context-bindings', 'main')).toMatchObject({ url: 'https://library.internal', credentialSecret: 'crm-token', state: 'unknown' });

    // Taking the credential away sends it empty.
    await user.click(screen.getByRole('button', { name: 'Edit Main knowledge' }));
    const again = await screen.findByRole('dialog', { name: 'Change Main knowledge' });
    await user.selectOptions(within(again).getByRole('combobox', { name: /Credential/ }), 'None');
    await user.click(within(again).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent[1]).toEqual({ credentialSecret: '' }));
    await waitFor(() => expect(db.find('context-bindings', 'main')!.credentialSecret).toBeUndefined());
  });

  it("places a changed address that is off the operator's list on its field, and says what the policy refuses", async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    await user.click(await screen.findByRole('button', { name: 'Edit Main knowledge' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change Main knowledge' });
    const address = within(dialog).getByRole('textbox', { name: /^Address/ });
    await user.clear(address);
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(within(dialog).getByText('A binding over HTTP needs an address.')).toBeInTheDocument();
    await user.type(address, 'https://rag.example.com');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText("The address is not on the operator's list of Prism-RAG addresses.")).toBeInTheDocument();
    expect(db.find('context-bindings', 'main')).toMatchObject({ url: 'https://context.internal', state: 'reachable' });

    db.update('policies', 'default', { policy: { ...(db.find('policies', 'default')!.policy as object), context: { allowed: true, allowedBindings: ['archive'] } } });
    await user.clear(address);
    await user.type(address, 'https://library.internal');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText("The workspace's policy does not allow the binding 'main' (context.allowedBindings).")).toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Change Main knowledge' })).toBeInTheDocument();
    expect(db.find('context-bindings', 'main')).toMatchObject({ url: 'https://context.internal' });
  });

  it('changes only the name of a binding in process', async () => {
    db.insert('context-bindings', { id: 'local', workspace: 'default', name: 'Local', mode: 'inprocess', state: 'unknown' });
    const { user } = renderApp('/w/default/settings/bindings');
    await user.click(await screen.findByRole('button', { name: 'Edit Local' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change Local' });
    expect(dialog).toHaveTextContent('A binding in process has no address and no credential.');
    expect(within(dialog).queryByRole('textbox', { name: /^Address/ })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('combobox', { name: /Credential/ })).not.toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), ' store');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('group', { name: 'Local store' })).toHaveTextContent('In process');
  });

  it('refuses to remove a binding still in use, naming what uses it, and removes it after asking once nothing does', async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    const binding = await screen.findByRole('group', { name: 'Main knowledge' });
    await user.click(within(binding).getByRole('button', { name: 'Remove Main knowledge' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Remove Main knowledge?' });
    expect(confirm).toHaveTextContent('Nothing in Prism-RAG is erased: the datasets and documents reached through it stay there.');
    await user.click(within(confirm).getByRole('button', { name: 'Remove binding' }));
    expect(await within(confirm).findByText('It is still in use. Take it out of these first.')).toBeInTheDocument();
    expect(within(confirm).getByRole('link', { name: 'handbook/policies' })).toHaveAttribute('href', '/w/default/solutions/handbook/designs/policies');
    expect(within(confirm).getByRole('link', { name: 'handbook/policies@1' })).toHaveAttribute('href', '/w/default/solutions/handbook/designs/policies');
    // A list the refusal leaves out is not shown.
    expect(confirm).not.toHaveTextContent('Apps that run them:');
    expect(db.find('context-bindings', 'main')).toBeDefined();

    // An app that runs a version published through it is named too, as a link to the app.
    db.update('contextBindingUsers', 'main', { drafts: [], versions: [], apps: ['support-chat'] });
    await user.click(within(confirm).getByRole('button', { name: 'Remove binding' }));
    expect(await within(confirm).findByRole('link', { name: 'support-chat' })).toHaveAttribute('href', '/w/default/apps/support-chat');
    expect(confirm).not.toHaveTextContent('Drafts that name it:');

    db.remove('contextBindingUsers', 'main');
    await user.click(within(confirm).getByRole('button', { name: 'Remove binding' }));
    expect(await screen.findByText('Main knowledge removed.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('group', { name: 'Main knowledge' })).not.toBeInTheDocument());
    expect(db.find('context-bindings', 'main')).toBeUndefined();
  });
});
