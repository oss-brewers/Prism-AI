// The directory's groups (L08, section 3.2; design 12, sections 6.12 and 6.13): the operator reads every group with where it comes from, the
// identity provider's name for it, how many people it holds and the role it holds in each workspace, linked to that workspace's Members
// settings when the operator can open it; nothing is changed here; a server that sends no roles shows none; a refusal is said in words.
import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

describe('DirectoryGroups', () => {
  it('lists the groups by name with their source, provider name and members', async () => {
    renderApp('/admin/groups');
    const table = await screen.findByRole('table', { name: 'Directory groups' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows.map((r) => r.textContent?.match(/Engineering|Finance leads|support/)?.[0])).toEqual(['Engineering', 'Finance leads', 'support']);
    expect(rows[0]).toHaveTextContent('Identity provider');
    expect(rows[0]).toHaveTextContent('engineering');
    expect(rows[0]).toHaveTextContent('14');
    expect(rows[2]).toHaveTextContent('Studio');
    expect(rows[2]).toHaveTextContent('—');
    // Read-only: a group's role is each workspace's to give.
    expect(within(table).queryByRole('combobox')).not.toBeInTheDocument();
    expect(screen.getByText(/An administrator of a workspace gives a group a role there/)).toBeInTheDocument();
    await expectAccessible();
  });

  it('shows the role each group holds, by workspace, linked to the Members settings of a workspace the operator belongs to', async () => {
    renderApp('/admin/groups');
    const table = await screen.findByRole('table', { name: 'Directory groups' });
    const row = (name: string) => within(table).getAllByRole('row').find((r) => r.textContent?.includes(name))!;
    expect(within(table).getByRole('columnheader', { name: /^Roles/ })).toBeInTheDocument();
    expect(within(row('Engineering')).getByRole('link', { name: 'Builder in Customer care' })).toHaveAttribute('href', '/w/default/settings/members');
    // By the workspace's name; a workspace the operator does not belong to would not open, so its role is said without a link.
    const leads = within(row('Finance leads')).getAllByRole('listitem').map((li) => li.textContent);
    expect(leads).toEqual(['Administrator in Finance operations', 'Viewer in Labs']);
    expect(within(row('Finance leads')).getByRole('link', { name: 'Administrator in Finance operations' })).toHaveAttribute('href', '/w/finance/settings/members');
    expect(within(row('Finance leads')).queryByRole('link', { name: 'Viewer in Labs' })).not.toBeInTheDocument();
    expect(row('support')).toHaveTextContent('No role yet');
  });

  it('shows no role for the groups of a server that sends none', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/groups`, () => HttpResponse.json([{ id: 'g1', displayName: 'Engineering', externalId: 'engineering', memberCount: 14 }])));
    renderApp('/admin/groups');
    const table = await screen.findByRole('table', { name: 'Directory groups' });
    expect(within(table).getAllByRole('row')[1]).toHaveTextContent('No role yet');
  });

  it('says there are none yet', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/groups`, () => HttpResponse.json([])));
    renderApp('/admin/groups');
    expect(await screen.findByText('No groups yet')).toBeInTheDocument();
  });

  it('says a refusal in words', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/groups`, () => problem('studio.auth.forbidden', "Only the deployment's operator may do this.", 403)));
    renderApp('/admin/groups');
    expect(await screen.findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Directory groups' })).not.toBeInTheDocument();
  });
});
