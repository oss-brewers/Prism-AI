// Context bindings under Settings (design 12, section 6.12; design 08, section 2.3): an administrator connects the workspace over HTTP with a
// secret of the workspace, or in process; an address off the operator's list and an identifier in use are refused on their fields.
import { screen, within } from '@testing-library/react';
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

});
