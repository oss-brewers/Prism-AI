// The apps area against the mock server (design 12, section 6.5): the grid, a new app from a design, an app's overview with how to reach
// it, its runs and sessions, renaming and disabling it, and what a viewer may not do.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';

describe('Apps', () => {
  it('lists the apps as a grid with their kind, live version and state', async () => {
    const { container } = renderApp('/w/default/apps');
    const grid = await screen.findByRole('list', { name: 'Apps' });
    const cards = within(grid).getAllByRole('listitem');
    expect(cards).toHaveLength(5);
    const chat = cards.find((c) => c.textContent?.includes('Support chat'))!;
    expect(chat).toHaveTextContent('Live: version 8');
    expect(within(chat).getByRole('link', { name: 'Chat with Support chat' })).toHaveAttribute('href', '/w/default/apps/support-chat/chat');
    const invoices = cards.find((c) => c.textContent?.includes('Invoice intake'))!;
    expect(invoices).toHaveTextContent('Disabled');
    expect(invoices).toHaveTextContent('Schedule');
    await expectAccessible(container);
  });

  it('offers the kinds the server makes, each with the designs it serves: a flow is served by an app of one of them', async () => {
    const { user } = renderApp('/w/default/apps');
    await user.click(await screen.findByRole('button', { name: 'New app' }));
    const dialog = await screen.findByRole('dialog', { name: 'New app' });
    const kind = within(dialog).getByRole('combobox', { name: /^Kind/ });
    expect(within(kind).getAllByRole('option').map((o) => o.textContent)).toEqual(['Chat', 'API', 'Schedule', 'Webhook', 'Channel', 'Search']);
    const design = within(dialog).getByRole('combobox', { name: /^Design/ });
    await waitFor(() => expect(within(design).getAllByRole('option').length).toBeGreaterThan(2));
    // A schedule runs an agent or a flow, never a team or a context layer.
    await user.selectOptions(kind, 'schedule');
    const offered = within(design).getAllByRole('option').map((o) => o.textContent);
    expect(offered).toContain('Invoice flow');
    expect(offered).not.toContain('Service desk team');
    expect(offered).not.toContain('Policies');
    expect(dialog).toHaveTextContent('Runs an agent or a flow at set times.');
  });

  it('makes a new app from a design and opens it', async () => {
    const { user, router } = renderApp('/w/default/apps');
    await user.click(await screen.findByRole('button', { name: 'New app' }));
    const dialog = await screen.findByRole('dialog', { name: 'New app' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Triage chat');
    await waitFor(() => expect(within(dialog).getAllByRole('option').length).toBeGreaterThan(2));
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /^Design/ }), 'triage-agent');
    await user.click(within(dialog).getByRole('button', { name: 'Create app' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/apps/triage-chat'));
    expect(await screen.findByRole('heading', { name: 'Triage chat', level: 1 })).toBeInTheDocument();
    expect(db.find('apps', 'triage-chat')).toMatchObject({ kind: 'chat', liveVersion: 7, design: { slug: 'triage-agent', solution: 'support' } });
  });

  it('shows what an app runs and how to reach it, its runs and its sessions', async () => {
    const { user } = renderApp('/w/default/apps/support-chat');
    expect(await screen.findByRole('heading', { name: 'Support chat', level: 1 })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'intake' })).toHaveAttribute('href', '/w/default/solutions/support/designs/intake');
    expect(screen.getByDisplayValue(/\/w\/default\/apps\/support-chat\/chat$/)).toBeInTheDocument();
    expect(document.body.textContent).toContain('embed.html?token=<embed-token>');
    expect(document.body.textContent).toContain('/api/v1/workspaces/default/apps/support-chat/runs');
    expect(document.body.textContent).toContain('Authorization: Bearer <api-key>');
    await user.click(screen.getByRole('tab', { name: 'Runs' }));
    expect(await screen.findByRole('link', { name: 'Run run_01' })).toHaveAttribute('href', '/w/default/runs/run_01');
    await user.click(screen.getByRole('tab', { name: 'Sessions' }));
    expect(await screen.findByRole('link', { name: 'Where is my refund?' })).toHaveAttribute('href', '/w/default/apps/support-chat/chat/ses_1');
  });

  it('renames an app and disables it after asking', async () => {
    const { user } = renderApp('/w/default/apps/support-chat/settings');
    const name = await screen.findByRole('textbox', { name: 'Name' });
    await user.clear(name);
    await user.type(name, 'Customer chat');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('heading', { name: 'Customer chat', level: 1 })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Disable' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Disable Customer chat?' });
    await user.click(within(confirm).getByRole('button', { name: 'Disable' }));
    await waitFor(() => expect(db.find('apps', 'support-chat')!.enabled).toBe(false));
    expect(await screen.findByText('Disabled')).toBeInTheDocument();
  });
});
