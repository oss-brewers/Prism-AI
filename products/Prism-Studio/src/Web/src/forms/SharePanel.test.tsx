// Sharing against the mock server (L08, section 3.2; T4.3): who holds a role on a solution and on an app, a person or a group added with a
// role, a role changed, a grant removed and put back; refused on its field for someone who is no member; and no action for a person Studio
// does not let grant.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const grantsOn = (kind: string, id: string) => db.list('grants').filter((g) => { const r = g.resource as { kind: string; id: string }; return r.kind === kind && r.id === id; })
  .map((g) => `${(g.subject as { name: string }).name}:${String(g.role)}`);

/** The mock's person as a builder of the workspace: neither an administrator nor the owner. */
function asBuilder() {
  const me = db.list('me')[0]!;
  db.update('me', me.id, { workspaces: [{ id: 'wsp_default', slug: 'default', name: 'Customer care', role: 'builder' }], isOperator: false });
}

async function openShare(user: ReturnType<typeof renderApp>['user']) {
  await screen.findByRole('heading', { level: 1, name: /Support assistant/ });
  await user.click(screen.getByRole('button', { name: 'More actions' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Share' }));
  return screen.findByRole('dialog', { name: 'Share Support assistant' });
}

describe('Sharing', () => {
  it('lists who holds a role on a solution, adds a person and a group, changes a role and removes a grant with Undo', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    const dialog = await openShare(user);
    const list = await within(dialog).findByRole('list', { name: 'Who holds a role on Support assistant' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(1);
    expect(within(list).getByRole('combobox', { name: 'Role of Sam Okafor' })).toHaveValue('editor');
    await expectAccessible(dialog);

    // A person who holds a role already is not offered again; a member and a group are.
    const subject = within(dialog).getByRole('combobox', { name: /^Person or group/ });
    await within(subject).findByRole('option', { name: 'Ana Ferreira (ana@example.test)' });
    expect(within(subject).queryByRole('option', { name: /Sam Okafor/ })).not.toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Share' })).toBeDisabled();
    await user.selectOptions(subject, 'Ana Ferreira (ana@example.test)');
    await user.click(within(dialog).getByRole('button', { name: 'Share' }));
    expect(await within(list).findByRole('combobox', { name: 'Role of Ana Ferreira' })).toHaveValue('reader');

    await user.selectOptions(subject, 'Engineering');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Role' }), 'Owner');
    expect(dialog).toHaveTextContent('Everything an editor does, and deletes it, sets a version live and shares it.');
    await user.click(within(dialog).getByRole('button', { name: 'Share' }));
    expect(await within(list).findByRole('combobox', { name: 'Role of Engineering' })).toHaveValue('owner');
    expect(grantsOn('solution', 'sol_support')).toEqual(['Sam Okafor:editor', 'Ana Ferreira:reader', 'Engineering:owner']);

    await user.selectOptions(within(list).getByRole('combobox', { name: 'Role of Sam Okafor' }), 'Reader');
    await waitFor(() => expect(grantsOn('solution', 'sol_support')).toContain('Sam Okafor:reader'));

    await user.click(within(list).getByRole('button', { name: 'Remove Ana Ferreira' }));
    await waitFor(() => expect(within(list).queryByRole('combobox', { name: 'Role of Ana Ferreira' })).not.toBeInTheDocument());
    expect(grantsOn('solution', 'sol_support')).not.toContain('Ana Ferreira:reader');
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Ana Ferreira no longer holds a role on Support assistant');
    await user.click(within(dialog).getByRole('button', { name: 'Undo' }));
    expect(await within(list).findByRole('combobox', { name: 'Role of Ana Ferreira' })).toHaveValue('reader');
    await waitFor(() => expect(grantsOn('solution', 'sol_support')).toContain('Ana Ferreira:reader'));
  });

  it('shows an app\'s people and groups on its Access tab', async () => {
    renderApp('/w/default/apps/support-chat/access');
    const region = await screen.findByRole('region', { name: 'People and groups' });
    const list = await within(region).findByRole('list', { name: 'Who holds a role on Support chat' });
    expect(list).toHaveTextContent('finance');
    expect(list).toHaveTextContent('Group');
    expect(within(list).getByRole('combobox', { name: 'Role of finance' })).toHaveValue('reader');
  });

  it('places a refusal on the person: someone who is no member cannot be granted', async () => {
    server.use(http.post(`${testOrigin}/api/v1/workspaces/:ws/grants`, () => HttpResponse.json({
      code: 'studio.validation', title: 'Invalid', status: 400, detail: 'A grant to a person needs them to be a member of the workspace.',
      errors: [{ field: 'subjectId', code: 'not_a_member', message: 'A grant to a person needs them to be a member of the workspace.' }],
    }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/solutions/support');
    const dialog = await openShare(user);
    const subject = await within(dialog).findByRole('combobox', { name: /^Person or group/ });
    await within(subject).findByRole('option', { name: 'Ana Ferreira (ana@example.test)' });
    await user.selectOptions(subject, 'Ana Ferreira (ana@example.test)');
    await user.click(within(dialog).getByRole('button', { name: 'Share' }));
    expect(await within(dialog).findByText('A grant to a person needs them to be a member of the workspace.')).toBeInTheDocument();
    expect(grantsOn('solution', 'sol_support')).toEqual(['Sam Okafor:editor']);
  });

  it('offers no Share to a builder Studio does not let grant, and says who can on an app', async () => {
    asBuilder();
    const { user, router } = renderApp('/w/default/solutions/support');
    await screen.findByRole('heading', { level: 1, name: /Support assistant/ });
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    expect(await screen.findByRole('menuitem', { name: 'Export' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Share' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');
    await router.navigate('/w/default/apps/support-chat/access');
    const region = await screen.findByRole('region', { name: 'People and groups' });
    expect(await within(region).findByText(/Only an administrator, the owner, or someone who holds Owner here/)).toBeInTheDocument();
    expect(within(region).queryByRole('button', { name: 'Share' })).not.toBeInTheDocument();
  });

  it('lets a builder who holds Owner on the solution share it', async () => {
    asBuilder();
    db.insert('grants', { workspace: 'default', resource: { kind: 'solution', id: 'sol_support' }, subject: { kind: 'user', id: 'usr_dana', name: 'Dana Ilić' }, role: 'owner', grantedBy: 'user:usr_ana', grantedAt: new Date().toISOString() });
    const { user } = renderApp('/w/default/solutions/support');
    const dialog = await openShare(user);
    expect(await within(dialog).findByRole('combobox', { name: 'Role of Dana Ilić' })).toHaveValue('owner');
  });
});

describe('Sharing a context binding', () => {
  it('gives a group Editor on a binding, by the binding\'s identifier', async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    const binding = await screen.findByRole('group', { name: 'Main knowledge' });
    await user.click(within(binding).getByRole('button', { name: 'Share Main knowledge' }));
    const dialog = await screen.findByRole('dialog', { name: 'Share Main knowledge' });
    expect(await within(dialog).findByText('No one holds a role here by name yet.')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('An Editor or Owner here changes it through this binding');
    const subject = within(dialog).getByRole('combobox', { name: /^Person or group/ });
    await within(subject).findByRole('option', { name: 'support' });
    await user.selectOptions(subject, 'support');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Role' }), 'Editor');
    await user.click(within(dialog).getByRole('button', { name: 'Share' }));
    expect(await within(dialog).findByRole('combobox', { name: 'Role of support' })).toHaveValue('editor');
    expect(db.list('grants').find((g) => (g.resource as { kind: string }).kind === 'context_binding')).toMatchObject({
      resource: { kind: 'context_binding', id: 'main' }, subject: { kind: 'group', id: 'grp_support', name: 'support' }, role: 'editor',
    });
  });
});
