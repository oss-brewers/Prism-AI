// An app's channels against the mock server (design 06, section 7.4; L07, section 10): each channel with where its connection stands and
// the address for its platform; a channel added with its secret settings written once and never kept in the shown settings; enabling refused
// by the platform named field by field; and a builder who sees the channels but may not change them.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

function asRole(role: string) {
  const me = db.list('me')[0]!;
  db.update('me', me.id, { workspaces: (me.workspaces as { slug: string }[]).map((w) => (w.slug === 'default' ? { ...w, role } : w)) });
}

describe('Channels', () => {
  it('shows each channel with its connection and the address for its platform', async () => {
    renderApp('/w/default/apps/invoice-slack/channels');
    const list = await screen.findByRole('list', { name: 'Channels' });
    const channel = within(list).getByRole('group', { name: 'Finance Slack' });
    expect(channel).toHaveTextContent('Slack · Answers when mentioned');
    expect(within(channel).getByRole('status')).toHaveTextContent(/Connected/);
    expect(within(channel).getByDisplayValue(/\/api\/v1\/hooks\/channels\/0190f0aa-0000-7000-8000-0000000c4a01$/)).toBeInTheDocument();
    expect(channel).toHaveTextContent('Secret settings kept: botToken, signingSecret');
  });

  it('adds a channel with write-only secret settings, then names what the platform refuses when it is enabled', async () => {
    const { user } = renderApp('/w/default/apps/invoice-slack/channels');
    await user.click(await screen.findByRole('button', { name: 'Add a channel' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a channel' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Support Slack');
    await user.type(within(dialog).getByRole('textbox', { name: /^Team ID/ }), 'T99');
    await user.type(within(dialog).getByLabelText('Set Bot token'), 'xoxb-secret');
    await user.click(within(dialog).getByRole('button', { name: 'Add channel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    const row = db.list('channels').find((c) => c.name === 'Support Slack')!;
    expect(row).toMatchObject({ platform: 'slack', app: '0190f0aa-0000-7000-8000-00000000a0e2', settings: { teamId: 'T99' }, secretSettings: ['botToken'], enabled: false });
    expect(JSON.stringify(row)).not.toContain('xoxb-secret');
    const channel = await within(screen.getByRole('list', { name: 'Channels' })).findByRole('group', { name: 'Support Slack' });
    expect(within(channel).getByRole('status')).toHaveTextContent('Not connected');
    expect(document.body.textContent).not.toContain('xoxb-secret');

    await user.click(within(channel).getByRole('button', { name: 'Actions for Support Slack' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Enable' }));
    expect(await within(channel).findByText('signingSecret is missing.')).toBeInTheDocument();
    expect(within(channel).getByRole('alert')).toBeInTheDocument();
    expect(db.list('channels').find((c) => c.name === 'Support Slack')!.enabled).toBe(false);
  });

  it('disables and deletes a channel after asking', async () => {
    const { user } = renderApp('/w/default/apps/invoice-slack/channels');
    const channel = await screen.findByRole('group', { name: 'Finance Slack' });
    await user.click(within(channel).getByRole('button', { name: 'Actions for Finance Slack' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Disable' }));
    await waitFor(() => expect(db.list('channels')[0]!.enabled).toBe(false));
    await user.click(within(await screen.findByRole('group', { name: 'Finance Slack' })).getByRole('button', { name: 'Actions for Finance Slack' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Delete Finance Slack?' });
    await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('No channels yet')).toBeInTheDocument();
    expect(db.list('channels')).toHaveLength(0);
  });

  it('lets a builder see the channels but not change them', async () => {
    asRole('builder');
    renderApp('/w/default/apps/invoice-slack/channels');
    const channel = await screen.findByRole('group', { name: 'Finance Slack' });
    expect(within(channel).queryByRole('button', { name: 'Actions for Finance Slack' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a channel' })).not.toBeInTheDocument();
  });
});
