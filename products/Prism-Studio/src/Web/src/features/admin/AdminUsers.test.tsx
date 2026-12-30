// Accounts in Admin (design 12, section 6.13; L08, section 2): the operator lists every account that is not deleted, by name, with its state,
// whether it is an operator, its second factors, its last sign-in and its workspaces; searches by name or address on the server; filters by
// state, one at a time; loads further pages; opens an account's page, with its workspaces and roles; and changes an account, each change that
// stops something asked first with what stops, a deletion by typing the address. What would lock the operator out is not offered on their
// own account. The server's refusals are said in words where they were asked, an account that alone owns a workspace with the workspaces
// named. Someone who is not an operator does not reach the tab.
import { screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { problem } from '@/mocks/handlers';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';

const accounts = () => screen.findByRole('table', { name: 'Accounts' });
const rowOf = (table: HTMLElement, text: string) => within(table).getAllByRole('row').find((r) => r.textContent?.includes(text))!;
const names = (table: HTMLElement) => within(table).getAllByRole('row').slice(1).map((r) => within(r).getAllByRole('link')[0]!.textContent);
const account = (id: string) => db.list('adminUsers').find((u) => u.id === id)!;

/** Opens a row's menu and chooses an action of it. */
async function choose(user: UserEvent, name: string, action: string) {
  await user.click(within(await accounts()).getByRole('button', { name: `Actions for ${name}` }));
  await user.click(await screen.findByRole('menuitem', { name: action }));
}

/** The actions a row's menu offers. The menu is closed by its own button: under jsdom a menu opened after a dialog does not take focus, so Escape would not reach it. */
async function offered(user: UserEvent, name: string): Promise<(string | null)[]> {
  await user.click(within(await accounts()).getByRole('button', { name: `Actions for ${name}` }));
  const items = (await screen.findAllByRole('menuitem')).map((item) => item.textContent);
  await user.click(within(await accounts()).getByRole('button', { name: `Actions for ${name}` }));
  await waitFor(() => expect(screen.queryAllByRole('menuitem')).toHaveLength(0));
  return items;
}

describe('AdminUsers', () => {
  it('lists the accounts by name with their state, operator, second factors, last sign-in and workspaces, the deleted left out', async () => {
    renderApp('/admin/users');
    const table = await accounts();
    expect(names(table)).toEqual(['Ana Ferreira', 'Dana Ilić', 'Lee Park', 'Noor Haddad', 'Sam Okafor']);
    expect(screen.getByText('5 accounts')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Users' })).toHaveAttribute('aria-selected', 'true');

    const ana = rowOf(table, 'Ana Ferreira');
    expect(ana).toHaveTextContent('ana@example.test');
    expect(ana).toHaveTextContent('Provisioned');
    expect(ana).toHaveTextContent('Active');
    expect(ana).toHaveTextContent('None');
    expect(within(ana).getAllByRole('cell')[6]).toHaveTextContent('1');
    expect(ana).not.toHaveTextContent('Operator');

    const dana = rowOf(table, 'Dana Ilić');
    expect(dana).toHaveTextContent('You');
    expect(dana).toHaveTextContent('Operator');
    expect(dana).toHaveTextContent('Passkey');

    const noor = rowOf(table, 'Noor Haddad');
    expect(noor).toHaveTextContent('Disabled');
    expect(noor).toHaveTextContent('Never');
    expect(noor).toHaveTextContent('Address not confirmed');

    const sam = rowOf(table, 'Sam Okafor');
    expect(sam).toHaveTextContent('Authenticator app, Recovery codes');
    expect(within(sam).getAllByRole('cell')[6]).toHaveTextContent('2');
    await expectAccessible();
  });

  it('searches by name or address on the server, keeps the search in the address, and clears it', async () => {
    const searched: (string | null)[] = [];
    server.events.on('request:start', ({ request }) => { const url = new URL(request.url); if (url.pathname === '/api/v1/admin/users') searched.push(url.searchParams.get('search')); });
    const { user, router } = renderApp('/admin/users');
    await accounts();
    const search = screen.getByRole('searchbox', { name: 'Search by name or address' });
    await user.type(search, 'okaf');
    await waitFor(async () => expect(names(await accounts())).toEqual(['Sam Okafor']));
    expect(screen.getByText('1 account')).toBeInTheDocument();
    expect(searched).toContain('okaf');
    expect(router.state.location.search).toBe('?q=okaf');

    await user.clear(search);
    await user.type(search, 'LEE@example');
    await waitFor(async () => expect(names(await accounts())).toEqual(['Lee Park']));

    await user.clear(search);
    await user.type(search, 'nobody of that name');
    expect(await screen.findByText('Nothing matches these filters')).toBeInTheDocument();
    await user.click(screen.getAllByRole('button', { name: 'Clear filters' }).at(-1)!);
    await waitFor(async () => expect(names(await accounts())).toHaveLength(5));
    expect(screen.getByRole('searchbox', { name: 'Search by name or address' })).toHaveValue('');
    expect(router.state.location.search).toBe('');
    server.events.removeAllListeners();
  });

  it('filters by state, one at a time: the deleted on asking, with nothing to do to them', async () => {
    const { user, router } = renderApp('/admin/users');
    await accounts();
    await user.click(screen.getByRole('button', { name: 'State' }));
    await user.click(await screen.findByRole('menuitemcheckbox', { name: 'Deleted' }));
    await waitFor(async () => expect(names(await accounts())).toEqual(['Kit Moreau']));
    expect(router.state.location.search).toBe('?state=deleted');
    const kit = rowOf(await accounts(), 'Kit Moreau');
    expect(kit).toHaveTextContent('Deleted');
    expect(within(kit).queryByRole('button', { name: 'Actions for Kit Moreau' })).not.toBeInTheDocument();

    // Choosing another state replaces the one chosen.
    await user.click(await screen.findByRole('menuitemcheckbox', { name: 'Disabled' }));
    await waitFor(async () => expect(names(await accounts())).toEqual(['Noor Haddad']));
    expect(router.state.location.search).toBe('?state=disabled');
  });

  it('reads an address that names a state and a search', async () => {
    renderApp('/admin/users?state=active&q=a');
    expect(names(await accounts())).toEqual(['Ana Ferreira', 'Dana Ilić', 'Lee Park', 'Sam Okafor']);
    expect(screen.getByRole('searchbox', { name: 'Search by name or address' })).toHaveValue('a');
  });

  it('loads the next page on asking, and says how many accounts there are', async () => {
    for (let n = 10; n < 70; n += 1) {
      db.insert('adminUsers', { id: `usr_more_${n}`, name: `Zed Person ${n}`, email: `zed${n}@example.test`, state: 'active', isOperator: false, mfa: { enrolled: false, methods: [] }, createdAt: '2026-12-01T10:00:00Z', lastSignInAt: null, emailConfirmed: true, provisioned: false, sessions: 0, workspaces: [] });
    }
    const { user } = renderApp('/admin/users');
    expect(names(await accounts())).toHaveLength(50);
    expect(screen.getByText('65 accounts')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Show more' }));
    await waitFor(async () => expect(names(await accounts())).toHaveLength(65));
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('disables an account after saying what stops', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Ana Ferreira', 'Disable account');
    const dialog = await screen.findByRole('alertdialog', { name: "Disable Ana Ferreira's account?" });
    expect(dialog).toHaveTextContent("Ana Ferreira can't sign in until the account is enabled again, and their open sessions end now.");
    // The identity provider provisions this one, and may change it again.
    expect(dialog).toHaveTextContent('Your identity provider provisions this account');
    await user.click(within(dialog).getByRole('button', { name: 'Disable account' }));
    await waitFor(() => expect(account('usr_ana')).toMatchObject({ state: 'disabled', sessions: 0 }));
    expect(await screen.findByText('Ana Ferreira can no longer sign in')).toBeInTheDocument();
    await waitFor(async () => expect(rowOf(await accounts(), 'Ana Ferreira')).toHaveTextContent('Disabled'));
    expect(await offered(user, 'Ana Ferreira')).toEqual(['Enable account', 'Make operator', 'Delete account']);
  });

  it('enables a disabled account without asking: nothing stops', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Noor Haddad', 'Enable account');
    await waitFor(() => expect(account('usr_noor').state).toBe('active'));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(await screen.findByText('Noor Haddad can sign in again')).toBeInTheDocument();
    await waitFor(async () => expect(rowOf(await accounts(), 'Noor Haddad')).toHaveTextContent('Active'));
  });

  it('resets a second factor after saying what stops, and no longer offers it for an account that has none', async () => {
    const { user } = renderApp('/admin/users');
    expect(await offered(user, 'Ana Ferreira')).not.toContain('Reset second factor');
    await choose(user, 'Sam Okafor', 'Reset second factor');
    const dialog = await screen.findByRole('alertdialog', { name: "Reset Sam Okafor's second factor?" });
    expect(dialog).toHaveTextContent('Their authenticator app, passkeys and recovery codes stop working, and their open sessions end now.');
    await user.click(within(dialog).getByRole('button', { name: 'Reset second factor' }));
    await waitFor(() => expect(account('usr_sam')).toMatchObject({ mfa: { enrolled: false, methods: [] }, sessions: 0 }));
    expect(await screen.findByText("Removed Sam Okafor's second factors")).toBeInTheDocument();
    await waitFor(async () => expect(rowOf(await accounts(), 'Sam Okafor')).toHaveTextContent('None'));
    expect(await offered(user, 'Sam Okafor')).not.toContain('Reset second factor');
  });

  it('ends an account\'s sessions after asking', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Sam Okafor', 'End sessions');
    const dialog = await screen.findByRole('alertdialog', { name: "End Sam Okafor's sessions?" });
    expect(dialog).toHaveTextContent('Sam Okafor is signed out on every device now, and can sign in again.');
    await user.click(within(dialog).getByRole('button', { name: 'End sessions' }));
    await waitFor(() => expect(account('usr_sam').sessions).toBe(0));
    expect(account('usr_sam').state).toBe('active');
    expect(await screen.findByText("Ended Sam Okafor's sessions")).toBeInTheDocument();
  });

  it('makes an account an operator, saying that its sessions end', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Sam Okafor', 'Make operator');
    const make = await screen.findByRole('alertdialog', { name: 'Make Sam Okafor an operator?' });
    expect(make).toHaveTextContent('Their open sessions end now, so that they sign in again as an operator.');
    await user.click(within(make).getByRole('button', { name: 'Make operator' }));
    await waitFor(() => expect(account('usr_sam')).toMatchObject({ isOperator: true, sessions: 0 }));
    expect(await screen.findByText('Sam Okafor is now an operator')).toBeInTheDocument();
    await waitFor(async () => expect(rowOf(await accounts(), 'Sam Okafor')).toHaveTextContent('Operator'));
    expect(await offered(user, 'Sam Okafor')).toContain('Remove as operator');
  });

  it('removes an account as an operator, saying that its sessions end', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Lee Park', 'Remove as operator');
    const remove = await screen.findByRole('alertdialog', { name: 'Remove Lee Park as an operator?' });
    expect(remove).toHaveTextContent('Lee Park no longer reaches Admin. Their open sessions end now, and they sign in again.');
    await user.click(within(remove).getByRole('button', { name: 'Remove as operator' }));
    await waitFor(() => expect(account('usr_lee').isOperator).toBe(false));
    expect(await screen.findByText('Lee Park is no longer an operator')).toBeInTheDocument();
    expect(await offered(user, 'Lee Park')).toContain('Make operator');
  });

  it('deletes an account only once its address is typed, having said that it cannot be undone', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Ana Ferreira', 'Delete account');
    const dialog = await screen.findByRole('alertdialog', { name: "Delete Ana Ferreira's account?" });
    expect(dialog).toHaveTextContent("The account stops working at once, and Ana Ferreira's data is erased in each of their workspaces. This can't be undone.");
    const confirm = within(dialog).getByRole('button', { name: 'Delete account' });
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: 'Type ana@example.test to confirm' }), 'Ana Ferreira');
    expect(confirm).toBeDisabled();
    await user.clear(within(dialog).getByRole('textbox', { name: 'Type ana@example.test to confirm' }));
    await user.type(within(dialog).getByRole('textbox', { name: 'Type ana@example.test to confirm' }), 'ana@example.test');
    await user.click(confirm);
    await waitFor(() => expect(account('usr_ana').state).toBe('deleted'));
    expect(await screen.findByText("Deleted Ana Ferreira's account")).toBeInTheDocument();
    await waitFor(async () => expect(names(await accounts())).toEqual(['Dana Ilić', 'Lee Park', 'Noor Haddad', 'Sam Okafor']));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });

  it('offers on the operator\'s own account only what does not lock them out', async () => {
    const { user } = renderApp('/admin/users');
    expect(await offered(user, 'Dana Ilić')).toEqual(['End sessions']);
    expect(await offered(user, 'Lee Park')).toEqual(['Disable account', 'Reset second factor', 'End sessions', 'Remove as operator', 'Delete account']);
    expect(await offered(user, 'Noor Haddad')).toEqual(['Enable account', 'Make operator', 'Delete account']);
    await choose(user, 'Dana Ilić', 'End sessions');
    expect(await screen.findByRole('alertdialog', { name: "End Dana Ilić's sessions?" })).toHaveTextContent('You are signed out on every device now, this one included, and sign in again.');
  });

  it('says in the dialog that an account which alone owns a workspace is not deleted, naming the workspace, and changes nothing', async () => {
    const { user } = renderApp('/admin/users');
    await choose(user, 'Sam Okafor', 'Delete account');
    const dialog = await screen.findByRole('alertdialog', { name: "Delete Sam Okafor's account?" });
    await user.type(within(dialog).getByRole('textbox', { name: 'Type sam@example.test to confirm' }), 'sam@example.test');
    await user.click(within(dialog).getByRole('button', { name: 'Delete account' }));
    const refusal = await within(dialog).findByRole('alert');
    expect(refusal).toHaveTextContent("This account can't be deleted yet");
    expect(refusal).toHaveTextContent('The account is the only owner of "Finance operations". Make another member the owner of each, or delete them, first.');
    // The sentence for a person deleting their own account is not this one's.
    expect(dialog).not.toHaveTextContent('You still own other workspaces');
    expect(account('usr_sam').state).toBe('active');
    expect(screen.queryByText("Deleted Sam Okafor's account")).not.toBeInTheDocument();
    // The dialog stays, to be cancelled.
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    // Asked again, the refusal of the last time is not there.
    await choose(user, 'Sam Okafor', 'Delete account');
    expect(within(await screen.findByRole('alertdialog', { name: "Delete Sam Okafor's account?" })).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('says that Studio keeps an active operator when the last one would be removed, disabled or deleted', async () => {
    // Lee is the only active operator left besides nobody: the operator signed in here is disabled meanwhile.
    db.update('adminUsers', 'usr_dana', { state: 'disabled' });
    db.update('adminWorkspaces', 'labs', { owners: ['Lee Park', 'Sam Okafor'] });
    const { user } = renderApp('/admin/users');
    await choose(user, 'Lee Park', 'Remove as operator');
    const remove = await screen.findByRole('alertdialog', { name: 'Remove Lee Park as an operator?' });
    await user.click(within(remove).getByRole('button', { name: 'Remove as operator' }));
    expect(await within(remove).findByText('Studio must keep an active operator. Make someone else one first.')).toBeInTheDocument();
    expect(account('usr_lee').isOperator).toBe(true);
    await user.click(within(remove).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    await choose(user, 'Lee Park', 'Disable account');
    const disable = await screen.findByRole('alertdialog', { name: "Disable Lee Park's account?" });
    await user.click(within(disable).getByRole('button', { name: 'Disable account' }));
    expect(await within(disable).findByText('Studio must keep an active operator. Make someone else one first.')).toBeInTheDocument();
    expect(account('usr_lee').state).toBe('active');
    await user.click(within(disable).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    await choose(user, 'Lee Park', 'Delete account');
    const remove2 = await screen.findByRole('alertdialog', { name: "Delete Lee Park's account?" });
    await user.type(within(remove2).getByRole('textbox', { name: 'Type lee@example.test to confirm' }), 'lee@example.test');
    await user.click(within(remove2).getByRole('button', { name: 'Delete account' }));
    expect(await within(remove2).findByText('Studio must keep an active operator. Make someone else one first.')).toBeInTheDocument();
    expect(account('usr_lee').state).toBe('active');
  });

  it('says the server\'s other refusals in words: one\'s own account, an account that is gone, and a change without a dialog', async () => {
    server.use(
      http.post(`${testOrigin}/api/v1/admin/users/usr_ana:disable`, () => problem('studio.user.own_account', 'This is your own account: another operator makes this change.', 409)),
      http.post(`${testOrigin}/api/v1/admin/users/usr_sam:end-sessions`, () => problem('studio.user.not_found', 'There is no such account.', 404)),
      http.post(`${testOrigin}/api/v1/admin/users/usr_noor:enable`, () => problem('studio.user.not_found', 'There is no such account.', 404)),
    );
    const { user } = renderApp('/admin/users');
    await choose(user, 'Ana Ferreira', 'Disable account');
    const disable = await screen.findByRole('alertdialog', { name: "Disable Ana Ferreira's account?" });
    await user.click(within(disable).getByRole('button', { name: 'Disable account' }));
    expect(await within(disable).findByText('This is your own account. Another operator makes this change.')).toBeInTheDocument();
    expect(account('usr_ana').state).toBe('active');
    await user.click(within(disable).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    await choose(user, 'Sam Okafor', 'End sessions');
    const end = await screen.findByRole('alertdialog', { name: "End Sam Okafor's sessions?" });
    await user.click(within(end).getByRole('button', { name: 'End sessions' }));
    expect(await within(end).findByText("This account doesn't exist.")).toBeInTheDocument();
    await user.click(within(end).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    // Enabling asks nothing first, so its refusal is a toast.
    await choose(user, 'Noor Haddad', 'Enable account');
    expect(await screen.findByText("This account doesn't exist.")).toBeInTheDocument();
    expect(account('usr_noor').state).toBe('disabled');
  });

  it('lets only an operator reach the tab, and says the server\'s refusal in words', async () => {
    const me = db.list('me')[0]!;
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...me, isOperator: false })));
    const first = renderApp('/admin/users');
    expect(await screen.findByText("You don't have access to this")).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Accounts' })).not.toBeInTheDocument();
    first.unmount();

    // The session says operator and the server no longer does: the refusal, and no list.
    server.resetHandlers();
    db.update('me', me.id, { isOperator: false });
    server.use(http.get(`${testOrigin}/api/v1/me`, () => HttpResponse.json({ ...me, isOperator: true })));
    renderApp('/admin/users');
    expect(await screen.findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Accounts' })).not.toBeInTheDocument();
  });

  it('says so when the list cannot be read, and reads it again on asking', async () => {
    server.use(http.get(`${testOrigin}/api/v1/admin/users`, () => problem('studio.internal', 'Boom.', 500), { once: true }));
    const { user } = renderApp('/admin/users');
    await user.click(await screen.findByRole('button', { name: 'Try again' }));
    expect(names(await accounts())).toHaveLength(5);
  });
});

describe('AdminUserPage', () => {
  it('opens from the list and shows the account with its workspaces and roles, linked where the operator can open them, and its open sessions', async () => {
    const { user, router } = renderApp('/admin/users');
    await user.click(within(await accounts()).getByRole('link', { name: 'Sam Okafor' }));
    expect(await screen.findByRole('heading', { level: 2, name: 'Sam Okafor' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/admin/users/usr_sam');
    expect(screen.getByRole('tab', { name: 'Users' })).toHaveAttribute('aria-selected', 'true');
    const term = (name: string) => screen.getByText(name, { selector: 'dt' }).nextElementSibling;
    expect(term('Address')).toHaveTextContent('sam@example.test');
    expect(term('Second factor')).toHaveTextContent('Authenticator app, Recovery codes');
    expect(term('Open sessions')).toHaveTextContent('1');
    const table = screen.getByRole('table', { name: 'Workspaces of Sam Okafor' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows.map((r) => r.textContent)).toEqual(['Customer careBuilder', 'Finance operationsOwner']);
    expect(within(table).getByRole('link', { name: 'Customer care' })).toHaveAttribute('href', '/w/default/settings/members');
    expect(within(table).getByRole('link', { name: 'Finance operations' })).toHaveAttribute('href', '/w/finance/settings/members');
    expect(within(screen.getByRole('group', { name: 'Actions for Sam Okafor' })).getAllByRole('button').map((b) => b.textContent))
      .toEqual(['Disable account', 'Reset second factor', 'End sessions', 'Make operator', 'Delete account']);
    await expectAccessible();
    await user.click(screen.getByRole('link', { name: 'All accounts' }));
    expect(await accounts()).toBeInTheDocument();
  });

  it('does not link a workspace the operator does not belong to, and says what an account is', async () => {
    renderApp('/admin/users/usr_lee');
    expect(await screen.findByRole('heading', { level: 2, name: 'Lee Park' })).toBeInTheDocument();
    const table = screen.getByRole('table', { name: 'Workspaces of Lee Park' });
    expect(table).toHaveTextContent('LabsOwner');
    expect(within(table).queryByRole('link', { name: 'Labs' })).not.toBeInTheDocument();
    expect(screen.getByText('Operator')).toBeInTheDocument();
  });

  it('changes the account from its page, and goes back to the list once it is deleted', async () => {
    const { user, router } = renderApp('/admin/users/usr_ana');
    const actions = await screen.findByRole('group', { name: 'Actions for Ana Ferreira' });
    expect(screen.getByText(/^Your identity provider provisions this account/)).toBeInTheDocument();
    await user.click(within(actions).getByRole('button', { name: 'End sessions' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: "End Ana Ferreira's sessions?" })).getByRole('button', { name: 'End sessions' }));
    await waitFor(() => expect(account('usr_ana').sessions).toBe(0));
    await waitFor(() => expect(screen.getByText('Open sessions', { selector: 'dt' }).nextElementSibling).toHaveTextContent('0'));

    await user.click(within(screen.getByRole('group', { name: 'Actions for Ana Ferreira' })).getByRole('button', { name: 'Delete account' }));
    const dialog = await screen.findByRole('alertdialog', { name: "Delete Ana Ferreira's account?" });
    await user.type(within(dialog).getByRole('textbox', { name: 'Type ana@example.test to confirm' }), 'ana@example.test');
    await user.click(within(dialog).getByRole('button', { name: 'Delete account' }));
    await waitFor(() => expect(account('usr_ana').state).toBe('deleted'));
    await waitFor(() => expect(router.state.location.pathname).toBe('/admin/users'));
    expect(names(await accounts())).not.toContain('Ana Ferreira');
  });

  it('offers on the operator\'s own page only ending their sessions, and says why', async () => {
    renderApp('/admin/users/usr_dana');
    const actions = await screen.findByRole('group', { name: 'Actions for Dana Ilić' });
    expect(within(actions).getAllByRole('button').map((b) => b.textContent)).toEqual(['End sessions']);
    expect(screen.getByText(/^This is your own account\. Another operator disables it/)).toBeInTheDocument();
  });

  it('shows a deleted account with nothing to do to it', async () => {
    renderApp('/admin/users/usr_kit');
    expect(await screen.findByRole('heading', { level: 2, name: 'Kit Moreau' })).toBeInTheDocument();
    expect(screen.getByText(/^This account is deleted\./)).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Actions for Kit Moreau' })).not.toBeInTheDocument();
    expect(screen.getByText('Belongs to no workspace')).toBeInTheDocument();
  });

  it('says that an account does not exist, with the way back', async () => {
    renderApp('/admin/users/usr_nobody');
    expect(await screen.findByText("This account doesn't exist.")).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All accounts' })).toHaveAttribute('href', '/admin/users');
  });
});
