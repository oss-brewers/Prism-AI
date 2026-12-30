// A person's data against the mock server (T11.6): an export asked for a member and followed to its end, with its file and what the file
// lacks; a deletion confirmed by typing who it is for, which takes their grants and membership; a visitor by their identifier; a request that
// fails in one part; the workspace's requests as the server lists them, with who asked each, a page at a time and for one person; an export
// of the list read for its file; and, with a server that lists no requests, those asked from this browser.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { knownRequests } from '@/api/privacy';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { server, testOrigin } from '@/test/server';
import { privacyList, privacyTiming } from './PrivacyPage';

async function choose(user: ReturnType<typeof renderApp>['user'], option: string, name = 'Whose data') {
  const who = await screen.findByRole('combobox', { name });
  await within(who).findByRole('option', { name: option });
  await user.selectOptions(who, option);
}

/** The request of the list with this title, once the list shows it. */
async function requestTitled(title: string): Promise<HTMLElement> {
  const requests = await screen.findByRole('list', { name: 'Requests' });
  return (await within(requests).findByText(title)).closest('li')!;
}

/** What the page saves as files: each with its name and its text. */
function savedFiles(): { name: string; text: Promise<string> }[] {
  const saved: { name: string; text: Promise<string> }[] = [];
  URL.createObjectURL = vi.fn((blob: Blob) => { saved.push({ name: '', text: blob.text() }); return 'blob:export'; });
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click(this: HTMLAnchorElement) { saved[saved.length - 1]!.name = this.download; });
  return saved;
}

const titles = () => within(screen.getByRole('list', { name: 'Requests' })).getAllByText(/^(Export|Deletion) for /).map((e) => e.textContent);

describe('Privacy', () => {
  const before = privacyTiming.pollMs;
  const pageSize = privacyList.pageSize;
  beforeEach(() => { privacyTiming.pollMs = 20; });
  afterEach(() => {
    privacyTiming.pollMs = before;
    privacyList.pageSize = pageSize;
    vi.restoreAllMocks();
    Reflect.deleteProperty(URL, 'createObjectURL');
    Reflect.deleteProperty(URL, 'revokeObjectURL');
  });

  it('exports a member\'s data, follows the request to its end, downloads the file and says what the file lacks', async () => {
    const saved = savedFiles();
    // What this browser remembered before Studio listed the requests goes once the list has answered.
    localStorage.setItem('prism.studio.privacy.default', JSON.stringify([{ id: 'old', kind: 'export', subject: 'user:usr_sam', name: 'Sam Okafor' }]));
    const { user } = renderApp('/w/default/settings/privacy');
    expect(await screen.findByRole('tab', { name: 'Privacy', selected: true })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Export their data' })).toBeDisabled();
    await choose(user, 'Sam Okafor (sam@example.test)');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));

    const item = await requestTitled('Export for Sam Okafor');
    // The newest request is the list's first.
    expect(titles()[0]).toBe('Export for Sam Okafor');
    const steps = await within(item).findByRole('list', { name: 'Steps' }, { timeout: 5000 });
    expect(steps).toHaveTextContent('Membership and grants: 2 records exported');
    expect(steps).toHaveTextContent('Sessions and messages: 3 records exported');
    // The request's own state, and each part's.
    expect(within(item).getAllByText('Succeeded')).toHaveLength(5);
    expect(item).toHaveTextContent(/Asked .+ by Dana Ilić/);
    expect(db.list('privacyRequests').at(-1)).toMatchObject({ subject: 'user:usr_sam', kind: 'export' });
    expect(knownRequests('default')).toEqual([]);
    expect(screen.queryByText(/asked from this browser/)).not.toBeInTheDocument();
    expect(within(item).queryByRole('button', { name: /Remove from this list/ })).not.toBeInTheDocument();
    await expectAccessible(screen.getByRole('main'));

    await user.click(within(item).getByRole('button', { name: 'Download the export' }));
    await waitFor(() => expect(saved[0]?.name).toBe('privacy-export-Sam-Okafor.json'));
    expect(JSON.parse(await saved[0]!.text)).toMatchObject({ subject: 'user:usr_sam', parts: { workspaces: [{ membership: 'builder' }, { grant: 'solution' }] } });
    // What the parts say the file does not hold.
    const lacks = within(item).getByRole('list', { name: 'What it does not include: Export for Sam Okafor' });
    expect(within(lacks).getAllByRole('listitem')).toHaveLength(2);
    expect(lacks).toHaveTextContent("Prism-Agents' own sessions and memory of the person are not included");
    expect(lacks).toHaveTextContent('The documents the person uploaded are not included');
  });

  it('deletes a member\'s data only after their name is typed, and their grants and membership go', async () => {
    const { user } = renderApp('/w/default/settings/privacy');
    await choose(user, 'Sam Okafor (sam@example.test)');
    await user.click(screen.getByRole('button', { name: 'Delete their data' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete the data of Sam Okafor?' });
    expect(dialog).toHaveTextContent("it can't be undone");
    expect(dialog).toHaveTextContent('Their grants and their membership of this workspace');
    const confirm = within(dialog).getByRole('button', { name: 'Delete their data' });
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox'), 'Sam Okafo');
    expect(confirm).toBeDisabled();
    expect(db.list('privacyRequests')).toHaveLength(2);
    await user.type(within(dialog).getByRole('textbox'), 'r');
    await user.click(confirm);

    const item = await requestTitled('Deletion for Sam Okafor');
    const steps = await within(item).findByRole('list', { name: 'Steps' }, { timeout: 5000 });
    expect(steps).toHaveTextContent('Membership and grants: 2 records removed');
    expect(steps).toHaveTextContent('Prism-Agents: 1 record removed');
    expect(within(item).queryByRole('button', { name: 'Download the export' })).not.toBeInTheDocument();
    expect(db.list('members', 'default').map((m) => m.id)).toEqual(['mem_dana', 'mem_ana']);
    expect(db.list('grants', 'default').some((g) => (g.subject as { id: string }).id === 'usr_sam')).toBe(false);
    // The person is gone from the members the page offers.
    await waitFor(() => expect(within(screen.getByRole('combobox', { name: 'Whose data' })).queryByRole('option', { name: /Sam Okafor/ })).not.toBeInTheDocument());
    // The request keeps the name it was asked with while the page is open.
    expect(titles()[0]).toBe('Deletion for Sam Okafor');
  });

  it('asks for a visitor by their identifier, refusing one with a space', async () => {
    const { user } = renderApp('/w/default/settings/privacy');
    await choose(user, 'A visitor of a shared app…');
    const identifier = screen.getByRole('textbox', { name: /^Visitor's identifier/ });
    await user.type(identifier, 'cust 17');
    expect(await screen.findByText('An identifier has no spaces.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Export their data' })).toBeDisabled();
    await user.clear(identifier);
    await user.type(identifier, 'cust_17');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));
    expect(await screen.findByText('Export for cust_17')).toBeInTheDocument();
    expect(db.list('privacyRequests').at(-1)).toMatchObject({ subject: 'cust_17', kind: 'export' });
  });

  it('shows the part that failed, and that Studio takes the request up again', async () => {
    const { user } = renderApp('/w/default/settings/privacy');
    await choose(user, 'A visitor of a shared app…');
    await user.type(screen.getByRole('textbox', { name: /^Visitor's identifier/ }), 'fail-visitor');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));
    const item = await requestTitled('Export for fail-visitor');
    const steps = await within(item).findByRole('list', { name: 'Steps' }, { timeout: 5000 });
    expect(steps).toHaveTextContent('Prism-Agents: Prism-Agents did not answer.');
    expect(within(item).getByRole('alert')).toHaveTextContent("Part of this request didn't finish. Try it again.");
    expect(item).toHaveTextContent('Studio takes a failed request up again by itself, five times in all.');
    expect(within(item).getByRole('button', { name: 'Check again' })).toBeInTheDocument();
    expect(within(item).queryByRole('button', { name: 'Download the export' })).not.toBeInTheDocument();
  });

  it('lists the workspace\'s requests as the server has them, with who asked each, and finds one asked here again after the page is left', async () => {
    const { user, router } = renderApp('/w/default/settings/privacy');
    // Asked by another administrator, and the erasure Studio started for an account that was deleted: neither was asked from this browser.
    const exported = await requestTitled('Export for Ana Ferreira');
    expect(exported).toHaveTextContent(/Asked .+ by Dana Ilić · ended/);
    expect(within(exported).getByRole('list', { name: 'Steps' })).toHaveTextContent('Membership and grants: 2 records exported');
    const erased = await requestTitled('Deletion for the account usr_kit');
    expect(erased).toHaveTextContent(/Asked .+ by Studio, when their account was deleted/);
    expect(within(erased).getByRole('list', { name: 'Steps' })).toHaveTextContent('Membership and grants: 1 record removed');
    expect(within(erased).queryByRole('button', { name: 'Download the export' })).not.toBeInTheDocument();
    // A request that has ended is not read again: the list says all of it.
    expect(db.list('privacyRequests').map((r) => r.reads)).toEqual([9, 9]);

    await choose(user, 'Sam Okafor (sam@example.test)');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));
    await requestTitled('Export for Sam Okafor');
    await router.navigate('/w/default/settings/retention');
    expect(await screen.findByRole('tab', { name: 'Retention', selected: true })).toBeInTheDocument();
    await router.navigate('/w/default/settings/privacy');
    const again = await requestTitled('Export for Sam Okafor');
    expect(await within(again).findByRole('button', { name: 'Download the export' }, { timeout: 5000 })).toBeInTheDocument();
    expect(titles()).toEqual(['Export for Sam Okafor', 'Export for Ana Ferreira', 'Deletion for the account usr_kit']);
  });

  it('shows the requests a page at a time, and those of one person', async () => {
    privacyList.pageSize = 2;
    const asked = (minute: number) => new Date(Date.UTC(2026, 11, 24, 10, minute)).toISOString();
    db.insert('privacyRequests', { id: 'aaaaaaaa-0000-4000-8000-000000000001', workspace: 'default', subject: 'cust_17', kind: 'export', reads: 9, removed: 0, createdAt: asked(1), requestedBy: 'user:usr_ana' });
    db.insert('privacyRequests', { id: 'aaaaaaaa-0000-4000-8000-000000000002', workspace: 'default', subject: 'user:usr_ana', kind: 'delete', reads: 9, removed: 2, createdAt: asked(2), requestedBy: 'user:usr_dana' });
    db.insert('privacyRequests', { id: 'aaaaaaaa-0000-4000-8000-000000000003', workspace: 'default', subject: 'cust_18', kind: 'export', reads: 9, removed: 0, createdAt: asked(3), requestedBy: 'user:usr_gone' });
    const { user } = renderApp('/w/default/settings/privacy');
    const newest = await requestTitled('Export for cust_18');
    expect(newest).toHaveTextContent(/Asked .+ by the account usr_gone/);
    expect(titles()).toEqual(['Export for cust_18', 'Deletion for Ana Ferreira']);
    await user.click(screen.getByRole('button', { name: 'Show more' }));
    expect(await requestTitled('Export for cust_17')).toHaveTextContent(/Asked .+ by Ana Ferreira/);
    expect(titles()).toEqual(['Export for cust_18', 'Deletion for Ana Ferreira', 'Export for cust_17', 'Export for Ana Ferreira']);
    await user.click(screen.getByRole('button', { name: 'Show more' }));
    await requestTitled('Deletion for the account usr_kit');
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();

    // One member's requests.
    await choose(user, 'Ana Ferreira (ana@example.test)', 'Show the requests for');
    await waitFor(() => expect(titles()).toEqual(['Deletion for Ana Ferreira', 'Export for Ana Ferreira']));
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
    await choose(user, 'Sam Okafor (sam@example.test)', 'Show the requests for');
    expect(await screen.findByText('No request has been asked for this person.')).toBeInTheDocument();
    // A visitor's, by their identifier: nothing is listed until it is one.
    await choose(user, 'A visitor of a shared app…', 'Show the requests for');
    expect(screen.queryByRole('list', { name: 'Requests' })).not.toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /^Identifier of the visitor to show/ }), 'cust_17');
    await waitFor(() => expect(titles()).toEqual(['Export for cust_17']));
    // Everyone's again: the pages that were shown.
    await choose(user, 'Everyone', 'Show the requests for');
    await waitFor(() => expect(titles()).toHaveLength(5));
    await expectAccessible(screen.getByRole('main'));
  });

  it('reads an export of the list for its file, and says what the file lacks', async () => {
    const saved = savedFiles();
    const { user } = renderApp('/w/default/settings/privacy');
    const item = await requestTitled('Export for Ana Ferreira');
    expect(within(item).queryByText('What the export does not include')).not.toBeInTheDocument();
    await user.click(within(item).getByRole('button', { name: 'Download the export' }));
    await waitFor(() => expect(saved[0]?.name).toBe('privacy-export-Ana-Ferreira.json'));
    expect(JSON.parse(await saved[0]!.text)).toMatchObject({ subject: 'user:usr_ana', parts: { apps: [{ session: 'ses_1' }], 'prism-rag': { bindings: [] } } });
    expect(await within(item).findByRole('list', { name: 'What it does not include: Export for Ana Ferreira' })).toHaveTextContent('The documents the person uploaded are not included');
  });

  it('says why an export of the list could not be read', async () => {
    const { user } = renderApp('/w/default/settings/privacy');
    const item = await requestTitled('Export for Ana Ferreira');
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/privacy/requests/:id`, () => HttpResponse.json(
      { code: 'studio.not_found', title: 'Not found', status: 404, detail: 'There is no such request.' }, { status: 404, headers: { 'Content-Type': 'application/problem+json' } })));
    await user.click(within(item).getByRole('button', { name: 'Download the export' }));
    expect(await within(item).findByRole('alert')).toHaveTextContent("This doesn't exist, or you can't see it.");
  });

  it('follows the requests asked from this browser when the server lists none', async () => {
    // A server from before Studio listed the requests: the route is not there.
    server.use(http.get(`${testOrigin}/api/v1/workspaces/:ws/privacy/requests`, () => new HttpResponse(null, { status: 404 })));
    const { user, router } = renderApp('/w/default/settings/privacy');
    expect(await screen.findByText('No request has been asked from this browser.')).toBeInTheDocument();
    expect(screen.getByText(/This server keeps no list of requests/)).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Show the requests for' })).not.toBeInTheDocument();
    await choose(user, 'Ana Ferreira (ana@example.test)');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));
    await requestTitled('Export for Ana Ferreira');
    expect(knownRequests('default')).toMatchObject([{ kind: 'export', subject: 'user:usr_ana', name: 'Ana Ferreira' }]);
    await router.navigate('/w/default/settings/retention');
    expect(await screen.findByRole('tab', { name: 'Retention', selected: true })).toBeInTheDocument();
    await router.navigate('/w/default/settings/privacy');
    const item = await requestTitled('Export for Ana Ferreira');
    expect(await within(item).findByRole('button', { name: 'Download the export' }, { timeout: 5000 })).toBeInTheDocument();
    await user.click(within(item).getByRole('button', { name: 'Remove from this list: Export for Ana Ferreira' }));
    expect(await screen.findByText('No request has been asked from this browser.')).toBeInTheDocument();
    expect(knownRequests('default')).toEqual([]);
  });

  it('says why a request was refused', async () => {
    server.use(http.post(`${testOrigin}/api/v1/workspaces/:ws/privacy/requests`, () => HttpResponse.json(
      { code: 'studio.auth.forbidden', title: 'Forbidden', status: 403, detail: "Only an administrator or the owner asks for a person's data." },
      { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/settings/privacy');
    await choose(user, 'Sam Okafor (sam@example.test)');
    await user.click(screen.getByRole('button', { name: 'Export their data' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("You don't have permission to do this.");
    expect(db.list('privacyRequests')).toHaveLength(2);
    expect(titles()).toEqual(['Export for Ana Ferreira', 'Deletion for the account usr_kit']);
  });
});
