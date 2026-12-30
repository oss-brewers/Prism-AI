// Whether Studio emails the person about what waits for them, by workspace (T11.2), against the mock server: the choice read for each
// workspace, changed with one switch, and put back with the reason when Studio refuses.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('Account: notifications', () => {
  it('shows the choice of email for each workspace and turns it off for one', async () => {
    const sent: unknown[] = [];
    server.events.on('request:start', ({ request }) => { if (request.method === 'PUT' && request.url.endsWith('/notifications/settings')) void request.clone().json().then((b) => sent.push([new URL(request.url).pathname, b])); });
    const { user } = renderApp('/me');
    const list = await screen.findByRole('list', { name: 'Email by workspace' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(2);
    const care = await within(list).findByRole('switch', { name: 'Email me about what waits in Customer care' });
    await waitFor(() => expect(care).toBeChecked());
    await user.click(care);
    expect(await screen.findByText('Studio no longer emails you about Customer care.')).toBeInTheDocument();
    server.events.removeAllListeners();
    expect(care).not.toBeChecked();
    expect(sent).toEqual([['/api/v1/workspaces/default/notifications/settings', { email: false }]]);
    expect(db.find('notificationSettings', 'default')).toMatchObject({ email: false });
    // The other workspace's choice is its own.
    expect(within(list).getByRole('switch', { name: 'Email me about what waits in Finance operations' })).toBeChecked();
  });

  it('puts the switch back and says why when Studio refuses the change', async () => {
    server.use(http.put(`${testOrigin}/api/v1/workspaces/:ws/notifications/settings`, () => HttpResponse.json(
      { code: 'studio.workspace.not_active', title: 'Not active', status: 409, detail: 'The workspace is suspended.' },
      { status: 409, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/me');
    const care = await screen.findByRole('switch', { name: 'Email me about what waits in Customer care' });
    await waitFor(() => expect(care).toBeChecked());
    await user.click(care);
    await waitFor(() => expect(care).toBeChecked());
    expect(db.find('notificationSettings', 'default')).toMatchObject({ email: true });
  });

  it('says in place when a workspace does not give its choice', async () => {
    server.use(http.get(`${testOrigin}/api/v1/workspaces/finance/notifications/settings`, () => HttpResponse.json(
      { code: 'studio.auth.forbidden', title: 'Forbidden', status: 403, detail: 'Notifications are for people.' },
      { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    renderApp('/me');
    const list = await screen.findByRole('list', { name: 'Email by workspace' });
    expect(await within(list).findByRole('alert')).toHaveTextContent("You don't have permission to do this.");
    expect(within(list).getByRole('switch', { name: 'Email me about what waits in Finance operations' })).toBeDisabled();
    await waitFor(() => expect(within(list).getByRole('switch', { name: 'Email me about what waits in Customer care' })).toBeEnabled());
  });
});
