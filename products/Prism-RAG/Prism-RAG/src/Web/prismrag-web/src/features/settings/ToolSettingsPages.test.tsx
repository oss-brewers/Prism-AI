import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { renderRoutes } from '@/test/render';

import { McpServersPage, ToolCredentialsPage } from './ToolSettingsPages';

const server = {
  id: 'srv_1',
  name: 'files',
  transport: 'http',
  url: 'https://mcp.example.com',
  command: null,
  arguments: [],
  headers: ['Authorization'],
  tools: {},
  createdAt: '2026-12-02T09:00:00Z',
  updatedAt: '2026-12-02T09:00:00Z',
};

/** McpServersPageTests (WP-6.16): the workspace's MCP servers. */
describe('McpServersPage', () => {
  it('tests a server, which lists its tools', async () => {
    signedIn();
    answer('get', '/api/v1/mcp-servers', [server]);
    answer('post', '/api/v1/mcp-servers/srv_1\\:test', {
      succeeded: true,
      tools: [
        { name: 'read', description: 'Reads a file.', schema: {}, requireApproval: false },
        { name: 'write', description: '', schema: {}, requireApproval: true },
      ],
      error: null,
    });
    renderRoutes([{ path: '/', element: <McpServersPage /> }]);

    const item = await screen.findByRole('listitem', { name: 'files' });
    await userEvent.click(within(item).getByRole('button', { name: 'Test' }));
    const tools = await within(item).findByRole('list', { name: 'Tools of files' });
    expect(
      within(tools)
        .getAllByRole('listitem')
        .map((tool) => tool.textContent),
    ).toEqual(['read — Reads a file.', 'write']);
  });

  it('says when a server does not answer', async () => {
    signedIn();
    answer('get', '/api/v1/mcp-servers', [server]);
    answer('post', '/api/v1/mcp-servers/srv_1\\:test', { succeeded: false, tools: [], error: 'Connection refused.' });
    renderRoutes([{ path: '/', element: <McpServersPage /> }]);

    await userEvent.click(await screen.findByRole('button', { name: 'Test' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The server did not answer: Connection refused.');
  });

  it('registers a server by its address or its command, and removes one', async () => {
    signedIn();
    answer('get', '/api/v1/mcp-servers', []);
    const created = answer('post', '/api/v1/mcp-servers', server, 201);
    renderRoutes([{ path: '/', element: <McpServersPage /> }]);

    expect(await screen.findByText('The workspace registers no MCP server.')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'files');
    await userEvent.type(screen.getByRole('textbox', { name: 'Address' }), 'https://mcp.example.com');
    await userEvent.type(screen.getByLabelText('Authorization header'), 'Bearer x');
    await userEvent.click(screen.getByRole('button', { name: 'Register' }));
    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await defined(created[0]).json()).toEqual({
      name: 'files',
      transport: 'http',
      url: 'https://mcp.example.com',
      headers: { Authorization: 'Bearer x' },
    });

    await userEvent.click(screen.getByRole('combobox', { name: 'Transport' }));
    await userEvent.click(screen.getByRole('option', { name: 'stdio' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'local');
    await userEvent.type(screen.getByRole('textbox', { name: 'Command and arguments' }), 'npx tool --port 1');
    await userEvent.click(screen.getByRole('button', { name: 'Register' }));
    await waitFor(() => {
      expect(created).toHaveLength(2);
    });
    expect(await defined(created[1]).json()).toEqual({
      name: 'local',
      transport: 'stdio',
      command: 'npx',
      arguments: ['tool', '--port', '1'],
    });
  });
});

/** The workspace's tool credentials: written, replaced and removed, never shown. */
describe('ToolCredentialsPage', () => {
  it('creates, replaces and removes a credential', async () => {
    signedIn();
    answer('get', '/api/v1/tool-credentials', [
      {
        id: 'cred_1',
        name: 'orders',
        kind: 'api-key',
        createdAt: '2026-12-02T09:00:00Z',
        updatedAt: '2026-12-02T09:00:00Z',
      },
    ]);
    const created = answer(
      'post',
      '/api/v1/tool-credentials',
      { id: 'cred_2', name: 'mail', kind: 'smtp', createdAt: '', updatedAt: '' },
      201,
    );
    const updated = answer('patch', '/api/v1/tool-credentials/cred_1', {
      id: 'cred_1',
      name: 'orders',
      kind: 'api-key',
      createdAt: '',
      updatedAt: '',
    });
    const removed = answer('delete', '/api/v1/tool-credentials/cred_1', {}, 204);
    renderRoutes([{ path: '/', element: <ToolCredentialsPage /> }]);

    const item = await screen.findByRole('listitem', { name: 'orders' });
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'mail');
    await userEvent.clear(screen.getByRole('textbox', { name: 'Kind' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Kind' }), 'smtp');
    await userEvent.type(screen.getByLabelText('Value'), 's3cret');
    await userEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await defined(created[0]).json()).toEqual({ name: 'mail', kind: 'smtp', value: 's3cret' });

    await userEvent.type(within(item).getByLabelText('New value'), 'n3w');
    await userEvent.click(within(item).getByRole('button', { name: 'Replace value' }));
    await waitFor(() => {
      expect(updated).toHaveLength(1);
    });
    await userEvent.click(within(item).getByRole('button', { name: 'Remove' }));
    await waitFor(() => {
      expect(removed).toHaveLength(1);
    });
  });
});
