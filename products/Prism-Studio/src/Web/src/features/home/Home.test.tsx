import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { usePreferences } from '@/lib/preferences';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

function emptyWorkspace({ models = false, agent = false, apps = false } = {}) {
  if (!models) server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/models/catalogue`, () => HttpResponse.json({ items: [] })));
  if (!apps) server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/apps`, () => HttpResponse.json({ items: [] })));
  if (!agent) for (const d of db.list('designs').filter((x) => x.kind === 'agent')) db.remove('designs', d.id);
}

describe('Getting started', () => {
  it('ticks each item from the workspace\'s state', async () => {
    emptyWorkspace({ models: true });
    renderApp('/w/default');
    const card = await screen.findByRole('heading', { name: 'Getting started' });
    const steps = within(card.closest('.fui-Card') as HTMLElement).getAllByRole('listitem');
    expect(steps.map((s) => s.getAttribute('data-done'))).toEqual(['true', 'false', 'false']);
    expect(screen.getByText('1 of 3 done')).toBeInTheDocument();
    await expectAccessible();
  });

  it('is gone once everything is done', async () => {
    renderApp('/w/default');
    await screen.findByRole('heading', { name: 'Waiting for you' });
    await new Promise((r) => setTimeout(r, 200));
    expect(screen.queryByRole('heading', { name: 'Getting started' })).not.toBeInTheDocument();
  });

  it('can be dismissed, and stays dismissed', async () => {
    emptyWorkspace();
    const { user, unmount } = renderApp('/w/default');
    await screen.findByRole('heading', { name: 'Getting started' });
    await user.click(screen.getByRole('button', { name: 'Dismiss getting started' }));
    expect(screen.queryByRole('heading', { name: 'Getting started' })).not.toBeInTheDocument();
    expect(usePreferences.getState().dismissed['getting-started:default']).toBe(true);
    unmount();
    renderApp('/w/default');
    await screen.findByRole('heading', { name: 'Waiting for you' });
    expect(screen.queryByRole('heading', { name: 'Getting started' })).not.toBeInTheDocument();
  });
});

describe('Home', () => {
  it('decides what waits for me from here', async () => {
    // Only the flow's approval waits, so that deciding it empties the list.
    for (const id of ['ag:pe_1', 'ag:pe_2', 'wf:in_7']) db.remove('inbox', id);
    const { user } = renderApp('/w/default');
    await user.click(await screen.findByRole('button', { name: 'Approve: Order A-1009, damaged in transit.' }));
    expect(await screen.findByText('Approved')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Nothing waits for you')).toBeInTheDocument());
  });

  it('shows my apps and what I opened recently', async () => {
    usePreferences.getState().addRecent({ id: 'designs:support/intake', title: 'Intake', href: '/w/default/solutions/support/designs/intake', kind: 'designs' });
    renderApp('/w/default');
    const apps = await screen.findByRole('list', { name: 'Your apps' });
    expect(within(apps).getByRole('link', { name: 'Support chat' })).toBeInTheDocument();
    expect(within(apps).queryByText('Invoice intake')).not.toBeInTheDocument();
    expect(within(screen.getByRole('list', { name: 'Recent' })).getByRole('link', { name: 'Intake' })).toHaveAttribute('href', '/w/default/solutions/support/designs/intake');
  });

  it('starts a solution from a template of the gallery', async () => {
    const { user, router } = renderApp('/w/default');
    await user.click(await screen.findByRole('button', { name: 'Use the Research team template' }));
    const dialog = await screen.findByRole('dialog', { name: 'Use Research team' });
    const name = within(dialog).getByRole('textbox', { name: /^Name of the new solution/ });
    await user.clear(name);
    await user.type(name, 'Market research');
    await user.click(within(dialog).getByRole('button', { name: 'Create solution' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/market-research'));
    expect(await screen.findByRole('link', { name: 'Research team' })).toBeInTheDocument();
  });

  it('offers no template to a viewer', async () => {
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...db.list('me')[0], workspaces: [{ id: 'w', slug: 'default', name: 'Customer care', role: 'viewer' }] })));
    renderApp('/w/default');
    expect(await screen.findByRole('list', { name: 'Start from a template' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Use the/ })).not.toBeInTheDocument();
  });
});
