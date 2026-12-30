// The bell and its panel against the mock server (design 12, section 4.1; T11.2): the count of unread notifications, the list with where each
// leads, one marked read and all marked read; no bell for a caller that has no notifications; a refusal said in the panel.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

async function openPanel(user: ReturnType<typeof renderApp>['user']) {
  await user.click(await screen.findByRole('button', { name: 'Notifications: 2 unread' }));
  const panel = await screen.findByRole('dialog', { name: 'Notifications' });
  await within(panel).findByRole('list', { name: 'Notifications' });
  return panel;
}

describe('Notifications', () => {
  it('counts the unread behind the bell and lists them, each leading to its item or, once it no longer waits, to its run', async () => {
    const { user } = renderApp();
    const panel = await openPanel(user);
    const items = within(within(panel).getByRole('list', { name: 'Notifications' })).getAllByRole('listitem');
    expect(items).toHaveLength(3);
    expect(items[0]).toHaveTextContent('Which order is this about?');
    expect(items[0]).toHaveTextContent('Unread · Question');
    expect(within(items[0]!).getByRole('link', { name: 'Which order is this about?' })).toHaveAttribute('href', '/w/default/inbox?item=wf%3Ain_7');
    expect(items[2]).toHaveTextContent('Step approval · No longer waiting');
    expect(within(items[2]!).getByRole('link', { name: 'Approve a refund of 90.00 EUR' })).toHaveAttribute('href', '/w/default/runs/run_01');
    expect(within(panel).getByRole('link', { name: 'Open the inbox' })).toHaveAttribute('href', '/w/default/inbox');
    await expectAccessible(panel);
  });

  it('marks one read, then all, and the bell follows', async () => {
    const { user } = renderApp();
    const panel = await openPanel(user);
    await user.click(within(panel).getByRole('button', { name: 'Mark as read: Which order is this about?' }));
    // The page behind an open panel is hidden from assistive technology, the bell with it.
    expect(await screen.findByRole('button', { name: 'Notifications: 1 unread', hidden: true })).toBeInTheDocument();
    expect(db.find('notifications', '0190f0aa-0000-7000-8000-00000000b001')?.readAt).toBeTruthy();
    expect(db.find('notifications', '0190f0aa-0000-7000-8000-00000000b002')?.readAt).toBeNull();
    await user.click(within(panel).getByRole('button', { name: 'Mark all as read' }));
    expect(await screen.findByRole('button', { name: 'Notifications: 0 unread', hidden: true })).toBeInTheDocument();
    expect(within(panel).getByRole('button', { name: 'Mark all as read' })).toBeDisabled();
    expect(db.list('notifications').every((n) => n.readAt)).toBe(true);
  });

  it('opens a notification in the inbox, marking it read and closing the panel', async () => {
    const { user, router } = renderApp();
    const panel = await openPanel(user);
    await user.click(within(panel).getByRole('link', { name: 'Which order is this about?' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/inbox'));
    expect(router.state.location.search).toBe('?item=wf%3Ain_7');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Notifications' })).not.toBeInTheDocument());
    expect(await screen.findByRole('heading', { level: 2, name: 'Which order is this about?' })).toBeInTheDocument();
    await waitFor(() => expect(db.find('notifications', '0190f0aa-0000-7000-8000-00000000b001')?.readAt).toBeTruthy());
  });

  it('says so when nothing has waited for the person', async () => {
    for (const n of db.list('notifications')) db.remove('notifications', n.id);
    const { user } = renderApp();
    await user.click(await screen.findByRole('button', { name: 'Notifications: 0 unread' }));
    const panel = await screen.findByRole('dialog', { name: 'Notifications' });
    expect(await within(panel).findByText('Nothing has waited for you yet')).toBeInTheDocument();
    expect(within(panel).getByRole('button', { name: 'Mark all as read' })).toBeDisabled();
  });

  it('shows no bell to a caller that has no notifications', async () => {
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/notifications`, () => problem('studio.auth.forbidden', 'Notifications are for people: a key cannot read them.')));
    renderApp();
    expect(await screen.findByRole('link', { name: 'Inbox: 4 items waiting' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Notifications/ })).not.toBeInTheDocument();
  });

  it('says in the panel why marking read was refused, and keeps the count', async () => {
    server.use(http.post(`${testOrigin}/api/v1/workspaces/:ws/notifications:read`, () => HttpResponse.json(
      { code: 'studio.internal', title: 'Failed', status: 500, detail: 'It failed.' }, { status: 500, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp();
    const panel = await openPanel(user);
    await user.click(within(panel).getByRole('button', { name: 'Mark all as read' }));
    expect(await within(panel).findByRole('alert')).toHaveTextContent('Something went wrong on our side');
    expect(screen.getByRole('button', { name: 'Notifications: 2 unread', hidden: true })).toBeInTheDocument();
  });
});
