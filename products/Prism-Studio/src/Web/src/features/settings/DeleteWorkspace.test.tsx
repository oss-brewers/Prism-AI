// Deleting the workspace (design 12, section 6.12): the owner types its name, and the deletion is followed as an operation to its end.
import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { deletionTiming } from './WorkspacePage';

describe('DeleteWorkspace', () => {
  const before = deletionTiming.pollMs;
  beforeEach(() => { deletionTiming.pollMs = 20; });
  afterEach(() => { deletionTiming.pollMs = before; });

  it('needs the name typed, then follows the operation to deleted', async () => {
    const { user, router } = renderApp('/w/default/settings/workspace');
    await user.click(await screen.findByRole('button', { name: 'Delete workspace' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete Customer care?' });
    expect(dialog).toHaveTextContent('Its runs, sessions and transcripts');
    const confirm = within(dialog).getByRole('button', { name: 'Delete workspace' });
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox'), 'Customer car');
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox'), 'e');
    expect(confirm).toBeEnabled();
    await user.click(confirm);
    expect(await screen.findByText('Deleting the workspace…')).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspaces'), { timeout: 5000 });
    expect(db.list('operations', 'default').find((o) => o.kind === 'delete')).toMatchObject({ done: 5 });
  });

  it('shows provisioning by component, not yet in effect with its reason, and Retry', async () => {
    db.insert('operations', { workspace: 'default', kind: 'create', done: 2, failing: true, createdAt: new Date().toISOString() });
    const { user } = renderApp('/w/default/settings/workspace');
    const region = await screen.findByRole('region', { name: 'Provisioning by component' });
    expect(await within(region).findByText(/its quota service did not answer/)).toBeInTheDocument();
    expect(region).toHaveTextContent('Not yet in effect');
    await user.click(within(region).getByRole('button', { name: 'Retry' }));
  });
});
