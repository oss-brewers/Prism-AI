import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import type { Webhook } from '@/api/agents';
import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { findDialog, renderRoutes } from '@/test/render';

import { EmbedDialog, embedSnippet, originsOf } from './EmbedDialog';
import { TriggersPage, webhookUrl } from './TriggersPage';

function webhook(change: Partial<Webhook> = {}): Webhook {
  return {
    id: 'wh_1',
    agentId: 'agt_1',
    path: '/api/v1/hooks/agents/agt_1/tok_1',
    methods: ['POST'],
    security: 'token',
    header: 'X-Token',
    username: null,
    toleranceSeconds: 300,
    issuer: null,
    audience: null,
    ipAllowList: [],
    schema: null,
    responseMode: 'accepted',
    bodyLimitBytes: 1048576,
    finalTimeoutSeconds: 30,
    createdAt: '2026-12-02T09:00:00Z',
    rotatedAt: null,
    ...change,
  } as Webhook;
}

function showTriggers(hooks: Webhook[] = [webhook()]) {
  signedIn();
  answer('get', '/api/v1/agents/agt_1', {
    id: 'agt_1',
    name: 'Support',
    description: null,
    kind: 'conversational',
    sharingScope: 'private',
    ownerUserId: 'usr_01',
    tags: [],
    publishedVersion: null,
    draftHash: 'h',
    createdAt: '2026-12-02T09:00:00Z',
    updatedAt: '2026-12-02T09:00:00Z',
  });
  answer('get', '/api/v1/agents/agt_1/webhooks', hooks);
  renderRoutes([{ path: '/agents/:agentId/triggers', element: <TriggersPage /> }], '/agents/agt_1/triggers');
}

/** TriggersPageTests (WP-6.16): an agent's webhooks. */
describe('TriggersPage', () => {
  it('creates a webhook and shows its secret once', async () => {
    showTriggers([]);
    const created = answer('post', '/api/v1/agents/agt_1/webhooks', { webhook: webhook(), secret: 'whs_secret' }, 201);
    expect(await screen.findByRole('heading', { name: 'Triggers of Support' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('checkbox', { name: 'GET' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Header' }), 'X-Token');
    await userEvent.click(screen.getByRole('button', { name: 'Create webhook' }));

    expect(await screen.findByText('whs_secret')).toBeInTheDocument();
    expect(screen.getByText('Copy the address and the secret now: the secret is not shown again.')).toBeInTheDocument();
    expect(await defined(created[0]).json()).toEqual({
      methods: ['POST', 'GET'],
      security: 'token',
      responseMode: 'accepted',
      header: 'X-Token',
    });
    await userEvent.click(screen.getByRole('button', { name: 'I have saved it' }));
    expect(screen.queryByText('whs_secret')).toBeNull();
  });

  it('asks before it rotates a secret, and shows the new one once', async () => {
    showTriggers();
    const rotated = answer('post', '/api/v1/agents/agt_1/webhooks/wh_1\\:rotate', {
      webhook: webhook(),
      secret: 'whs_new',
    });
    const item = await screen.findByText(webhookUrl(webhook()));
    expect(item).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Rotate secret' }));
    const cancelled = await findDialog();
    await userEvent.click(cancelled.button('Cancel'));
    expect(rotated).toHaveLength(0);

    await userEvent.click(screen.getByRole('button', { name: 'Rotate secret' }));
    const { dialog, button } = await findDialog();
    expect(dialog).toHaveTextContent('Rotate the secret?');
    await userEvent.click(button('Rotate secret'));
    expect(await screen.findByText('whs_new')).toBeInTheDocument();
    expect(rotated).toHaveLength(1);
  });

  it('asks before it revokes, and lists the calls', async () => {
    showTriggers();
    const revoked = answer('delete', '/api/v1/agents/agt_1/webhooks/wh_1', {}, 204);
    answer('get', '/api/v1/agents/agt_1/webhooks/wh_1/calls', [
      {
        at: '2026-12-02T10:00:00Z',
        method: 'POST',
        source: '203.0.113.7',
        status: 202,
        outcome: 'accepted',
        runId: 'run_1',
        latencyMs: 12,
      },
    ]);
    await userEvent.click(await screen.findByRole('button', { name: 'Show calls' }));
    const calls = await screen.findByRole('table', { name: 'Calls' });
    expect(within(calls).getByText('accepted')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Revoke' }));
    const { button } = await findDialog();
    await userEvent.click(button('Revoke'));
    await waitFor(() => {
      expect(revoked).toHaveLength(1);
    });
  });

  it('asks for a user name of the basic scheme, and says when there are no webhooks', async () => {
    showTriggers([]);
    expect(await screen.findByText('The agent has no webhooks.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('combobox', { name: 'Security' }));
    await userEvent.click(screen.getByRole('option', { name: 'Basic' }));

    expect(screen.getByRole('textbox', { name: 'User name' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Header' })).toBeNull();
  });
});

/** EmbedDialogTests (WP-6.16): embedding a published agent. */
describe('EmbedDialog', () => {
  function showEmbed(isPublic: boolean) {
    signedIn();
    answer('get', '/api/v1/agents/agt_1/publishing', { public: isPublic, exposeInputs: false });
    renderRoutes([{ path: '/', element: <EmbedDialog agentId="agt_1" open onClose={() => undefined} /> }], '/');
  }

  it('issues a token for the origins given, and its snippet follows the settings chosen', async () => {
    showEmbed(true);
    const issued = answer(
      'post',
      '/api/v1/agents/agt_1/embed-tokens',
      { id: 'tok_1', token: 'pet_abc', expiresAt: '2027-01-01T00:00:00Z' },
      201,
    );
    const { dialog } = await findDialog();
    await waitFor(() => {
      expect(within(dialog).getByRole('switch', { name: 'Open to the public', hidden: true })).toBeChecked();
    });
    await userEvent.type(
      within(dialog).getByRole('textbox', { name: 'Pages that embed it', hidden: true }),
      'https://help.example.com/\nhttps://shop.example.com',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Issue token', hidden: true }));

    const snippet = await within(dialog).findByTestId('embed-snippet');
    expect(snippet).toHaveTextContent('data-agent="agt_1"');
    expect(snippet).toHaveTextContent('data-token="pet_abc"');
    expect(snippet).toHaveTextContent('data-width="400px"');
    const body = (await defined(issued[0]).json()) as { allowedOrigins: string[] };
    expect(body.allowedOrigins).toEqual(['https://help.example.com', 'https://shop.example.com']);

    const title = within(dialog).getByRole('textbox', { name: 'Title', hidden: true });
    await userEvent.type(title, 'Help');
    expect(snippet).toHaveTextContent('data-title="Help"');

    const revoked = answer('delete', '/api/v1/agents/agt_1/embed-tokens/tok_1', {}, 204);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Revoke this token', hidden: true }));
    await waitFor(() => {
      expect(revoked).toHaveLength(1);
    });
  });

  it('issues nothing for an agent that is not public, and opens it when asked', async () => {
    showEmbed(false);
    const opened = answer('put', '/api/v1/agents/agt_1/publishing', { public: true, exposeInputs: false });
    const { dialog } = await findDialog();
    expect(await within(dialog).findByText('Open the agent to the public to issue embed tokens.')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Issue token', hidden: true })).toBeDisabled();

    await userEvent.click(within(dialog).getByRole('switch', { name: 'Open to the public', hidden: true }));
    await waitFor(() => {
      expect(opened).toHaveLength(1);
    });
  });

  it('writes the snippet and reads the origins as a person types them', () => {
    expect(embedSnippet({ agent: 'agt_1', token: 't', title: 'Say "hi"' }, 'https://rag.example.com')).toBe(
      '<script src="https://rag.example.com/embed/v1.js" data-agent="agt_1" data-token="t" data-title="Say &quot;hi&quot;" async></script>',
    );
    expect(originsOf('  https://a.example.com/  \n\nhttps://b.example.com ')).toEqual([
      'https://a.example.com',
      'https://b.example.com',
    ]);
  });
});
