import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';

function transfer(files: File[]) {
  return { types: ['Files'], files, items: files.map((f) => ({ kind: 'file', type: f.type })), dropEffect: 'none' };
}

const packageFile = () => new File([JSON.stringify({
  format: 'prism-solution', version: 1, solution: { name: 'Returns', description: 'Handles returns.' },
  designs: [{ slug: 'returns-agent', name: 'Returns agent', kind: 'agent', draftRevision: 1, document: { schemaVersion: '2.0', kind: 'agent', settings: {}, variables: {}, nodes: [], edges: [], layout: {} } }],
})], 'returns.prism.json', { type: 'application/json' });

describe('Solutions', () => {
  it('shows solutions as cards with designs by kind, and as a list kept in the address', async () => {
    const { user, router } = renderApp('/w/default/solutions');
    const cards = await screen.findByRole('list', { name: 'Solutions' });
    const support = within(cards).getByRole('link', { name: 'Support assistant' }).closest('li')!;
    await waitFor(() => expect(support).toHaveTextContent('1 agent'));
    expect(support).toHaveTextContent('1 team');
    expect(support).toHaveTextContent('1 flow');
    await expectAccessible();
    await user.click(screen.getByRole('button', { name: 'Show as a list' }));
    expect(router.state.location.search).toBe('?view=list');
    expect(await screen.findByRole('table', { name: 'Solutions' })).toBeInTheDocument();
  });

  it('searches by name and says when nothing matches', async () => {
    const { user } = renderApp('/w/default/solutions');
    await screen.findByRole('list', { name: 'Solutions' });
    await user.type(screen.getByRole('searchbox', { name: 'Search solutions' }), 'staff');
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Solutions' })).getAllByRole('listitem')).toHaveLength(1));
    await user.type(screen.getByRole('searchbox'), 'zzz');
    expect(await screen.findByText('Nothing matches these filters')).toBeInTheDocument();
  });

  it('makes a new solution and opens it', async () => {
    const { user, router } = renderApp('/w/default/solutions');
    await user.click(await screen.findByRole('button', { name: 'New solution' }));
    const dialog = await screen.findByRole('dialog', { name: 'New solution' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Claims');
    await user.click(within(dialog).getByRole('button', { name: 'Create solution' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/claims'));
    expect(await screen.findByText('No designs yet')).toBeInTheDocument();
  });

  it('starts empty with the first solution\'s two ways in', async () => {
    for (const s of db.list('solutions')) db.remove('solutions', s.id);
    renderApp('/w/default/solutions');
    expect(await screen.findByRole('heading', { name: 'Build your first solution' })).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'From template' }).length).toBeGreaterThan(0);
  });
});

describe('A solution', () => {
  it('groups its designs by kind, each with its state', async () => {
    renderApp('/w/default/solutions/support');
    const flows = await screen.findByRole('region', { name: 'Flow' });
    expect(within(flows).getByRole('link', { name: 'Intake' }).closest('li')).toHaveTextContent('Live in 1 app');
    const teams = screen.getByRole('region', { name: 'Team' });
    expect(within(teams).getByRole('link', { name: 'Service desk team' }).closest('li')).toHaveTextContent('Draft');
    await expectAccessible();
  });

  it('lists its apps on their tab', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('tab', { name: 'Apps' }));
    const apps = await screen.findByRole('list', { name: 'Apps' });
    expect(within(apps).getByRole('link', { name: 'Support chat' })).toBeInTheDocument();
    expect(within(apps).getByRole('link', { name: 'Triage API' })).toBeInTheDocument();
  });

  it('publishes several designs as one release', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'Publish several' }));
    const dialog = await screen.findByRole('dialog', { name: 'Publish several designs' });
    await user.click(within(dialog).getByRole('checkbox', { name: 'Intake (Flow)' }));
    await user.click(within(dialog).getByRole('checkbox', { name: 'Service desk team (Team)' }));
    await user.click(within(dialog).getByRole('button', { name: 'Publish 2 designs' }));
    expect(await screen.findByText('Published 2 designs')).toBeInTheDocument();
    await waitFor(() => expect(within(screen.getByRole('region', { name: 'Team' })).getByText('Published: version 1')).toBeInTheDocument());
  });

  it('lists its releases, newest first, with the version each gave its designs', async () => {
    const { user } = renderApp('/w/default/solutions/support?tab=releases');
    const list = await screen.findByRole('list', { name: 'Releases of this solution' });
    const first = within(list).getByText('Release 1').closest('li')!;
    expect(first).toHaveTextContent('Adds the refund branch.');
    expect(within(first).getByRole('link', { name: 'Intake: version 8' })).toHaveAttribute('href', '/w/default/solutions/support/designs/intake');
    await expectAccessible();

    await user.click(screen.getAllByRole('button', { name: 'Publish several' }).at(-1)!);
    const dialog = await screen.findByRole('dialog', { name: 'Publish several designs' });
    await user.click(within(dialog).getByRole('checkbox', { name: 'Service desk team (Team)' }));
    await user.click(within(dialog).getByRole('button', { name: 'Publish 1 design' }));
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Releases of this solution' })).getAllByRole('listitem')[0]).toHaveTextContent('Release 2'));
    expect(within(screen.getByRole('list', { name: 'Releases of this solution' })).getAllByRole('listitem')[0]).toHaveTextContent('Service desk team: version 1');
  });

  it('renames in place and deletes only after its address is typed', async () => {
    const { user, router } = renderApp('/w/default/solutions/handbook');
    await user.click(await screen.findByRole('button', { name: 'Name: Staff handbook. Edit' }));
    const input = screen.getByRole('textbox', { name: 'Name' });
    await user.clear(input);
    await user.type(input, 'People handbook{Enter}');
    await waitFor(() => expect(db.find('solutions', 'handbook')!.name).toBe('People handbook'));
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete solution' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete People handbook?' });
    const confirm = await within(dialog).findByRole('button', { name: 'Delete solution' });
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox'), 'handbook');
    await user.click(confirm);
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions'));
  });

  it('exports itself as a package to download', async () => {
    const created = vi.fn(() => 'blob:mock');
    Object.assign(URL, { createObjectURL: created, revokeObjectURL: vi.fn() });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Export' }));
    expect(await screen.findByText('Exported support.prism.json')).toBeInTheDocument();
    expect(created).toHaveBeenCalledOnce();
    expect(click).toHaveBeenCalledOnce();
    click.mockRestore();
  });
});

describe('NewDesign', () => {
  it.each([
    ['agent', 'Support agent'], ['team', 'Research team'], ['flow', 'Approval flow'], ['context', 'Document Q&A'],
  ] as const)('a new %s opens with its kind\'s templates offered', async (kind, template) => {
    const { user, router } = renderApp('/w/default/solutions/invoices');
    await user.click(await screen.findByRole('button', { name: 'New design' }));
    const dialog = await screen.findByRole('dialog', { name: 'New design' });
    await user.click(within(dialog).getByRole('radio', { name: new RegExp(`^${{ agent: 'Agent', team: 'Team', flow: 'Flow', context: 'Context layer' }[kind]} —`) }));
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), `My ${kind}`);
    await user.click(within(dialog).getByRole('button', { name: 'Create design' }));
    await waitFor(() => expect(router.state.location.pathname).toBe(`/w/default/solutions/invoices/designs/my-${kind}`));
    if (kind === 'team') {
      // A team chooses its pattern first: it decides what a connection means.
      const chooser = await screen.findByRole('group', { name: 'Choose how this team works' });
      await user.click(within(chooser).getByRole('button', { name: 'Use this pattern' }));
    }
    const templates = await screen.findByRole('list', { name: 'Templates for this kind' });
    expect(within(templates).getAllByRole('listitem')).toHaveLength(1);
    expect(within(templates).getByText(template)).toBeInTheDocument();
  });

  it('starts the draft from a chosen template', async () => {
    const { user } = renderApp('/w/default/solutions/invoices');
    await user.click(await screen.findByRole('button', { name: 'New design' }));
    const dialog = await screen.findByRole('dialog', { name: 'New design' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Helper');
    await user.click(within(dialog).getByRole('button', { name: 'Create design' }));
    await user.click(await screen.findByRole('button', { name: 'Use the Support agent template' }));
    // The template is a change to the draft, saved by the canvas's autosave.
    await waitFor(() => expect(Number(db.find('designs', 'helper')!.draftRevision)).toBe(2), { timeout: 5000 });
  });
});

describe('SolutionImport', () => {
  beforeEach(() => { vi.useFakeTimers({ shouldAdvanceTime: true }); });
  afterEach(() => { vi.useRealTimers(); });

  it('imports a dropped package and opens the solution', async () => {
    const { user, router } = renderApp('/w/default/solutions');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Import' }));
    const dialog = await screen.findByRole('dialog', { name: 'Import a solution' });
    const file = packageFile();
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([file]) }); });
    const zone = within(dialog).getByRole('region', { name: 'Drop to import this package' });
    fireEvent.dragOver(zone, { dataTransfer: transfer([file]) });
    fireEvent.drop(zone, { dataTransfer: transfer([file]) });
    expect(within(dialog).getByRole('status')).toHaveTextContent('Ready to import returns.prism.json');
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/returns'));
    expect(await screen.findByRole('link', { name: 'Returns agent' })).toBeInTheDocument();
  });

  it('refuses a wrong file before anything is uploaded', async () => {
    const { user } = renderApp('/w/default/solutions');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Import' }));
    const dialog = await screen.findByRole('dialog', { name: 'Import a solution' });
    const image = new File(['x'], 'photo.png', { type: 'image/png' });
    act(() => { fireEvent.dragEnter(window, { dataTransfer: transfer([image]) }); });
    fireEvent.drop(within(dialog).getByRole('region'), { dataTransfer: transfer([image]) });
    expect(within(dialog).getByRole('alert')).toHaveTextContent("photo.png isn't a file this accepts");
    expect(within(dialog).getByRole('button', { name: 'Import' })).toBeDisabled();
  });

  it('says so when a file is not a solution package', async () => {
    const { user } = renderApp('/w/default/solutions');
    await user.click(await screen.findByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Import' }));
    const dialog = await screen.findByRole('dialog', { name: 'Import a solution' });
    await user.upload(dialog.querySelector('input[type=file]') as HTMLInputElement, new File(['{"hello":1}'], 'other.json', { type: 'application/json' }));
    await user.click(within(dialog).getByRole('button', { name: 'Import' }));
    expect(await within(dialog).findByText("This design can't be read.")).toBeInTheDocument();
  });
});
