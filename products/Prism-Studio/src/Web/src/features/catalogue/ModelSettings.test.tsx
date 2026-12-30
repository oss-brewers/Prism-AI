// Model settings (design 12, section 6.9): a stale version refused as "changed elsewhere"; a credential sent once and never kept in state or
// the cache; a connection checked; a route's fallbacks reordered; a connection added, checked as the server checks it, and removed before saving.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { isProviderAddress } from './Models';
import { server } from '@/test/server';

async function open() {
  const rendered = renderApp('/w/default/catalogue/models');
  await screen.findByRole('list', { name: 'Connections' });
  return rendered;
}

describe('ModelSettings', () => {
  it('refuses a stale version as changed elsewhere', async () => {
    const { user } = await open();
    db.update('modelSettings', 'default', { version: 4 });
    const endpoint = within(screen.getByRole('group', { name: 'local' })).getByRole('textbox', { name: 'Endpoint' });
    await user.clear(endpoint);
    await user.type(endpoint, 'http://models.internal:9000');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('This changed elsewhere. Reload to see the latest.')).toBeInTheDocument();
  });

  it('sends a credential once and keeps it nowhere', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/models\/settings$/, async ({ request }) => {
      const b = await request.json() as Record<string, unknown>;
      sent.push(b);
      return HttpResponse.json({ ...db.find('modelSettings', 'default'), version: 4, connections: [{ name: 'openai', provider: 'OpenAI', endpoint: 'https://api.openai.com/v1', credentialSet: true }, { name: 'local', provider: 'Ollama', endpoint: 'http://models.internal:11434', credentialSet: true }] });
    }));
    const { user, client } = await open();
    const field = screen.getByLabelText('Set the credential of local') as HTMLInputElement;
    expect(field.type).toBe('password');
    await user.type(field, 'sk-very-secret');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    const local = (sent[0] as { connections: { name: string; credential?: string }[] }).connections.find((c) => c.name === 'local')!;
    expect(local.credential).toBe('sk-very-secret');
    expect((sent[0] as { connections: { name: string; credential?: string }[] }).connections.find((c) => c.name === 'openai')!.credential).toBeUndefined();
    await waitFor(() => expect((screen.getByLabelText('Replace the credential of local') as HTMLInputElement).value).toBe(''));
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain('sk-very-secret');
    expect(document.body.innerHTML).not.toContain('sk-very-secret');
  });

  it('checks a connection and says what happened', async () => {
    const { user } = await open();
    await user.click(within(screen.getByRole('group', { name: 'openai' })).getByRole('button', { name: 'Check' }));
    expect(await within(screen.getByRole('group', { name: 'openai' })).findByText('Reached in 182 ms')).toBeInTheDocument();
    await user.click(within(screen.getByRole('group', { name: 'local' })).getByRole('button', { name: 'Check' }));
    expect(await within(screen.getByRole('group', { name: 'local' })).findByText('The endpoint did not answer.')).toBeInTheDocument();
  });

  it('adds a connection with its API key, which is saved with the rest and kept nowhere', async () => {
    const sent: { connections: { name: string; provider: string; endpoint: string; credential?: string; allowInsecureTransport?: boolean }[] }[] = [];
    server.use(http.put(/\/models\/settings$/, async ({ request }) => { sent.push(await request.json() as typeof sent[number]); return HttpResponse.json({ ...db.find('modelSettings', 'default'), version: 4 }); }));
    const { user } = await open();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Add a connection' }));
    const form = screen.getByRole('group', { name: 'New connection' });
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Provider' }), 'anthropic');
    expect(within(form).getByRole('textbox', { name: 'Name' })).toHaveValue('anthropic');
    const key = within(form).getByLabelText('API key') as HTMLInputElement;
    expect(key.type).toBe('password');
    await user.type(key, 'sk-ant-secret');
    await user.click(within(form).getByRole('button', { name: 'Add the connection' }));
    expect(screen.queryByRole('group', { name: 'New connection' })).not.toBeInTheDocument();
    const row = screen.getByRole('group', { name: 'anthropic' });
    expect(within(row).getByText('Not saved yet. Save to keep it.')).toBeInTheDocument();
    expect(screen.getByLabelText('Set the credential of anthropic')).toHaveValue('sk-ant-secret');
    expect(document.body.innerHTML).not.toContain('sk-ant-secret');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]!.connections.map((c) => c.name)).toEqual(['openai', 'local', 'anthropic']);
    expect(sent[0]!.connections[2]).toEqual({ name: 'anthropic', provider: 'anthropic', endpoint: '', credential: 'sk-ant-secret', allowInsecureTransport: false });
  });

  it('drops the provider\'s own address, so the connection names none', async () => {
    const sent: { connections: { name: string; endpoint: string }[] }[] = [];
    server.use(http.put(/\/models\/settings$/, async ({ request }) => { sent.push(await request.json() as typeof sent[number]); return HttpResponse.json({ ...db.find('modelSettings', 'default'), version: 4 }); }));
    expect(isProviderAddress('anthropic', 'https://API.anthropic.com/')).toBe(true);
    expect(isProviderAddress('openai', 'https://api.openai.com/v1/')).toBe(true);
    expect(isProviderAddress('openai', 'https://models.example.com/v1')).toBe(false);
    const { user } = await open();
    await user.click(screen.getByRole('button', { name: 'Add a connection' }));
    const form = screen.getByRole('group', { name: 'New connection' });
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Provider' }), 'anthropic');
    await user.type(within(form).getByRole('textbox', { name: 'Endpoint' }), 'https://api.anthropic.com/');
    await user.type(within(form).getByLabelText('API key'), 'sk-ant-secret');
    await user.click(within(form).getByRole('button', { name: 'Add the connection' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]!.connections.find((c) => c.name === 'anthropic')!.endpoint).toBe('');
  });

  it('asks for the API key of a provider that needs one, and none of Ollama', async () => {
    const { user } = await open();
    await user.click(screen.getByRole('button', { name: 'Add a connection' }));
    const form = screen.getByRole('group', { name: 'New connection' });
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Provider' }), 'anthropic');
    await user.click(within(form).getByRole('button', { name: 'Add the connection' }));
    expect(within(form).getByText('Enter the provider\'s API key.')).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'anthropic' })).not.toBeInTheDocument();
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Provider' }), 'ollama');
    expect(within(form).queryByLabelText('API key')).not.toBeInTheDocument();
  });

  it('checks a new connection as the server does before adding it', async () => {
    const sent: { connections: { name: string; endpoint: string; allowInsecureTransport?: boolean }[] }[] = [];
    server.use(http.put(/\/models\/settings$/, async ({ request }) => { sent.push(await request.json() as typeof sent[number]); return HttpResponse.json({ ...db.find('modelSettings', 'default'), version: 4 }); }));
    const { user } = await open();
    await user.click(screen.getByRole('button', { name: 'Add a connection' }));
    const form = screen.getByRole('group', { name: 'New connection' });
    const add = within(form).getByRole('button', { name: 'Add the connection' });
    await user.click(add);
    expect(within(form).getByText('There is already a connection named openai.')).toBeInTheDocument();
    const name = within(form).getByRole('textbox', { name: 'Name' });
    await user.clear(name);
    await user.type(name, 'My Models');
    expect(within(form).getByText('Use lower-case letters, digits and hyphens, starting with a letter, at most 48 characters.')).toBeInTheDocument();
    await user.clear(name);
    await user.type(name, 'lab');
    await user.selectOptions(within(form).getByRole('combobox', { name: 'Provider' }), 'openai-compatible');
    expect(within(form).getByText('An OpenAI-compatible connection needs its endpoint\'s address.')).toBeInTheDocument();
    await user.type(within(form).getByRole('textbox', { name: 'Endpoint' }), 'http://lab.internal:8000/v1');
    expect(within(form).getByText('This address is plain HTTP. Allow plain HTTP, or use https://.')).toBeInTheDocument();
    await user.click(within(form).getByRole('checkbox', { name: /Allow plain HTTP/ }));
    // Enter in a field adds the connection; it does not save the settings.
    await user.type(within(form).getByRole('textbox', { name: 'Endpoint' }), '{Enter}');
    expect(screen.getByRole('group', { name: 'lab' })).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    expect(screen.getByLabelText('Set the credential of lab')).not.toHaveFocus();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]!.connections[2]).toMatchObject({ name: 'lab', provider: 'openai-compatible', endpoint: 'http://lab.internal:8000/v1', allowInsecureTransport: true });
  });

  it('removes a connection that is not saved yet, and only such a one', async () => {
    const { user } = await open();
    expect(within(screen.getByRole('group', { name: 'openai' })).queryByRole('button', { name: 'Remove' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add a connection' }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Provider' }), 'ollama');
    await user.click(screen.getByRole('button', { name: 'Add the connection' }));
    await user.click(within(screen.getByRole('group', { name: 'ollama' })).getByRole('button', { name: 'Remove' }));
    expect(screen.queryByRole('group', { name: 'ollama' })).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'openai' })).toBeInTheDocument();
  });

  it('reorders a route\'s fallbacks and saves them with the version read', async () => {
    const sent: unknown[] = [];
    server.use(http.put(/\/models\/settings$/, async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({ ...db.find('modelSettings', 'default'), version: 4 }); }));
    const { user } = await open();
    const list = screen.getByRole('list', { name: 'Models of chat-default, in order' });
    await user.click(within(list).getByRole('button', { name: 'Actions for GPT-5' }));
    await user.click(await screen.findByRole('menuitem', { name: /^Move up/ }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ version: 3, routes: [{ name: 'chat-default', models: ['openai/gpt-5', 'openai/gpt-5-mini', 'local/llama-4'] }] });
  });
});
