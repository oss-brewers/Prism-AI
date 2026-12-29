// Model settings (design 12, section 6.9): a stale version refused as "changed elsewhere"; a credential sent once and never kept in state or
// the cache; a connection checked; a route's fallbacks reordered.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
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
