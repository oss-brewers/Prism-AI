import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { renderRoutes } from '@/test/render';

import { ChannelDetailPage, ChannelListPage } from './ChannelPages';

const channel = {
  id: 'ch-1',
  name: 'Support',
  pluginId: 'slack',
  targetKind: 'assistant',
  targetId: 'ast-1',
  settings: {},
  enabled: true,
  groupMode: 'mention',
  hasSecret: true,
  webhookPath: '/api/v1/hooks/channels/ch-1',
  runtime: {
    state: 'reconnecting',
    updatedAt: '2026-12-04T10:00:00Z',
    lastError: 'The platform dropped the connection.',
  },
  createdAt: '2026-12-04T09:00:00Z',
  updatedAt: '2026-12-04T09:00:00Z',
};

/** ChannelListPage and ChannelDetailPage (WP-8.6): the workspace's channels. */
describe('ChannelPages', () => {
  it("lists the channels with their state, and makes one from its platform's form", async () => {
    signedIn();
    answer('get', '/api/v1/channels', [channel]);
    answer('get', '/api/v1/channel-plugins', [
      {
        id: 'fake',
        displayName: 'Fake platform',
        transport: 'webhook',
        maximumMessageLength: 200,
        supportsMarkdown: true,
        configSchema: { type: 'object', properties: { team: { type: 'string', title: 'Team' } } },
      },
    ]);
    answer('get', '/api/v1/assistants', { items: [{ id: 'ast-1', name: 'Helper' }] });
    answer('get', '/api/v1/agents', { items: [] });
    const created = answer('post', '/api/v1/channels', { ...channel, id: 'ch-2' }, 201);
    renderRoutes([
      { path: '/', element: <ChannelListPage /> },
      { path: '/channels/:channelId', element: <p>Channel page</p> },
    ]);

    expect(await screen.findByRole('link', { name: 'Support' })).toHaveAttribute('href', '/channels/ch-1');
    expect(screen.getByText('Reconnecting')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('combobox', { name: 'Platform' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Fake platform' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Name/ }), 'Help desk');
    await userEvent.click(screen.getByRole('combobox', { name: 'Assistant or agent' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Helper' }));
    await userEvent.type(screen.getByLabelText(/Platform secret/), 'xoxb-1');
    await userEvent.click(screen.getByRole('button', { name: 'Create' }));

    expect(await screen.findByText('Channel page')).toBeInTheDocument();
    expect(await defined(created[0]).json()).toEqual({
      name: 'Help desk',
      pluginId: 'fake',
      targetKind: 'assistant',
      targetId: 'ast-1',
      settings: {},
      secret: 'xoxb-1',
    });
  });

  it("asks for a platform's secrets in its own fields, without the single secret field", async () => {
    signedIn();
    answer('get', '/api/v1/channels', []);
    answer('get', '/api/v1/channel-plugins', [
      {
        id: 'slack',
        displayName: 'Slack',
        transport: 'webhook',
        maximumMessageLength: 4000,
        supportsMarkdown: true,
        configSchema: {
          type: 'object',
          properties: { botToken: { type: 'string', format: 'secret', title: 'Bot token' } },
        },
      },
    ]);
    answer('get', '/api/v1/assistants', { items: [] });
    answer('get', '/api/v1/agents', { items: [] });
    renderRoutes([{ path: '/', element: <ChannelListPage /> }]);

    await userEvent.click(await screen.findByRole('combobox', { name: 'Platform' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Slack' }));

    expect(await screen.findByLabelText(/Bot token/)).toHaveAttribute('type', 'password');
    expect(screen.queryByLabelText(/Platform secret/)).not.toBeInTheDocument();
  });

  it("shows a channel's webhook address and last error, and turns it off", async () => {
    signedIn();
    answer('get', '/api/v1/channels/ch-1', channel);
    const disabled = answer('post', '/api/v1/channels/ch-1\\:disable', { ...channel, enabled: false });
    renderRoutes([{ path: '/channels/:channelId', element: <ChannelDetailPage /> }], '/channels/ch-1');

    expect(await screen.findByText(/\/api\/v1\/hooks\/channels\/ch-1/)).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The platform dropped the connection.');
    await userEvent.click(screen.getByRole('button', { name: 'Turn off' }));
    await waitFor(() => {
      expect(disabled).toHaveLength(1);
    });
  });
});
