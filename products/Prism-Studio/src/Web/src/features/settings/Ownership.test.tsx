// Owners (L08, section 3.2), against the mock server: only the owner makes or unmakes an owner; making one is confirmed, saying what an owner
// may do; an owner is unmade while another stays, and the refusal of the last one is said; an administrator is offered neither.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { problem } from '@/mocks/handlers';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('Owners', () => {
  it('makes a member an owner after a confirmation, and unmakes one while another stays', async () => {
    const { user } = renderApp('/w/default/settings/members');
    const table = await screen.findByRole('table', { name: 'Members' });
    await user.click(screen.getByRole('button', { name: 'Actions for Sam Okafor' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Make an owner' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Make Sam Okafor an owner?' });
    expect(dialog).toHaveTextContent('An owner can delete the workspace and make or unmake its owners.');
    expect(db.find('members', 'mem_sam')).toMatchObject({ role: 'builder' });
    await user.click(within(dialog).getByRole('button', { name: 'Make owner' }));
    expect(await screen.findByText('Sam Okafor is now an owner')).toBeInTheDocument();
    expect(db.find('members', 'mem_sam')).toMatchObject({ role: 'owner' });
    // An owner's role is no longer a choice in the table; with two owners, either can be made an administrator.
    await waitFor(() => expect(within(table).queryByRole('combobox', { name: 'Role of Sam Okafor' })).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'Actions for Sam Okafor' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Make an administrator' }));
    await waitFor(() => expect(db.find('members', 'mem_sam')).toMatchObject({ role: 'admin' }));
    expect(await within(table).findByRole('combobox', { name: 'Role of Sam Okafor' })).toHaveValue('admin');
  });

  it('offers no unmaking of the only owner', async () => {
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.click(screen.getByRole('button', { name: 'Actions for Dana Ilić' }));
    expect(await screen.findByRole('menuitem', { name: 'Remove from workspace' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Make an administrator' })).not.toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Make an owner' })).not.toBeInTheDocument();
  });

  it('says why when Studio refuses to make an owner, and changes nothing', async () => {
    server.use(http.patch(`${testOrigin}/api/v1/workspaces/:ws/members/:member`, () => problem('studio.auth.forbidden', 'Only the owner makes or unmakes an owner.', 403)));
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.click(screen.getByRole('button', { name: 'Actions for Ana Ferreira' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Make an owner' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Make Ana Ferreira an owner?' });
    await user.click(within(dialog).getByRole('button', { name: 'Make owner' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent("You don't have permission to do this.");
    expect(db.find('members', 'mem_ana')).toMatchObject({ role: 'admin' });
  });

  it('offers an administrator neither', async () => {
    const me = db.list('me')[0]!;
    db.update('me', me.id, { workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role: 'admin' }] });
    const { user } = renderApp('/w/default/settings/members');
    await screen.findByRole('table', { name: 'Members' });
    await user.click(screen.getByRole('button', { name: 'Actions for Sam Okafor' }));
    expect(await screen.findByRole('menuitem', { name: 'Remove from workspace' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Make an owner' })).not.toBeInTheDocument();
  });
});
