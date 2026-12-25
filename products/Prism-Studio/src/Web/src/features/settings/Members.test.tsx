import { screen, waitFor, within } from '@testing-library/react';
import { delay, http } from 'msw';
import { describe, expect, it } from 'vitest';
import { problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const roleOf = (name: string) => screen.getByRole('combobox', { name: `Role of ${name}` });

describe('Members', () => {
  it('lists members with their roles, the owner fixed', async () => {
    renderApp('/w/default/settings/members');
    const table = await screen.findByRole('table', { name: 'Members' });
    expect(within(table).getByText('Sam Okafor')).toBeInTheDocument();
    expect(roleOf('Sam Okafor')).toHaveValue('builder');
    expect(screen.queryByRole('combobox', { name: 'Role of Dana Ilić' })).not.toBeInTheDocument();
    await expectAccessible();
  });

  it('changes a role at once, and rolls it back with a message when Studio refuses', async () => {
    server.use(http.patch(`${testOrigin}/api/v1/workspaces/:ws/members/:member`, async () => {
      await delay(150);
      return problem('studio.auth.forbidden', 'No.', 403);
    }));
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.selectOptions(roleOf('Sam Okafor'), 'admin');
    expect(roleOf('Sam Okafor')).toHaveValue('admin');
    expect(await screen.findByText("You don't have permission to do this.")).toBeInTheDocument();
    await waitFor(() => expect(roleOf('Sam Okafor')).toHaveValue('builder'));
  });

  it('keeps an accepted role change', async () => {
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.selectOptions(roleOf('Ana Ferreira'), 'viewer');
    await new Promise((r) => setTimeout(r, 100));
    expect(roleOf('Ana Ferreira')).toHaveValue('viewer');
  });

  it('removes a member after a confirmation that names what they lose', async () => {
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.click(screen.getByRole('button', { name: 'Actions for Sam Okafor' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Remove from workspace' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Remove Sam Okafor?' });
    expect(dialog).toHaveTextContent('loses access to this workspace');
    await user.click(await within(dialog).findByRole('button', { name: 'Remove member' }));
    await waitFor(() => expect(within(screen.getByRole('table', { name: 'Members' })).queryByText('Sam Okafor')).not.toBeInTheDocument());
  });

  it('invites people by email, checking each address', async () => {
    const { user } = renderApp('/w/default/settings/members');
    await user.click(await screen.findByRole('button', { name: 'Invite people' }));
    const emails = screen.getByRole('textbox', { name: /^Email addresses/ });
    await user.type(emails, 'kim@example.test, not-an-email');
    await user.tab();
    expect(await screen.findByText("One of these isn't an email address.")).toBeInTheDocument();
    await user.clear(emails);
    await user.type(emails, 'kim@example.test, jo@example.test');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Send invitations' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Send invitations' }));
    const invitations = await screen.findByRole('table', { name: 'Invitations' });
    await waitFor(() => expect(within(invitations).getByText('jo@example.test')).toBeInTheDocument());
    expect(await screen.findByText('Invited 2 people')).toBeInTheDocument();
  });

  it('revokes an invitation at once, with Undo', async () => {
    const { user } = renderApp('/w/default/settings/members');
    const invitations = await screen.findByRole('table', { name: 'Invitations' });
    await user.click(within(invitations).getByRole('button', { name: 'Actions for lee@example.test' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Revoke invitation' }));
    await waitFor(() => expect(screen.queryByText('lee@example.test')).not.toBeInTheDocument());
    await user.click(await screen.findByRole('button', { name: 'Undo' }));
    expect(await screen.findByText('lee@example.test')).toBeInTheDocument();
  });

  it('maps an identity provider group to a role', async () => {
    const { user } = renderApp('/w/default/settings/members');
    const groups = await screen.findByRole('table', { name: 'Groups and roles' });
    expect(screen.getByRole('combobox', { name: 'Role of group Engineering' })).toHaveValue('builder');
    await user.click(screen.getByRole('button', { name: 'Map a group' }));
    const form = screen.getByRole('form', { name: 'Map a group' });
    await user.type(within(form).getByRole('textbox', { name: /^Group name/ }), 'Finance Leads');
    await user.selectOptions(within(form).getByRole('combobox', { name: /^Role/ }), 'admin');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Map group' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Map group' }));
    await waitFor(() => expect(within(groups).getByText('Finance Leads')).toBeInTheDocument());
    expect(screen.getByRole('combobox', { name: 'Role of group Finance Leads' })).toHaveValue('admin');
  });

  it('shows the other settings sections, which introduce themselves for now', async () => {
    const { user, router } = renderApp('/w/default/settings');
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/settings/members'));
    await user.click(await screen.findByRole('tab', { name: 'Policy' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/settings/policy'));
    expect(await screen.findByText('What designs in this workspace may use and do, within the deployment\'s bounds.')).toBeInTheDocument();
  });
});
