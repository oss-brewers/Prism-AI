// A design's own actions (design 12, sections 6.3 and 6.4): renamed from its row and in place on its canvas; deleted after a confirmation that
// names the apps using it; and a flow, alone, exported as a Prism AI Workflow document, or the nodes that prevent it named.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const flow = {
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Hello' } }],
  edges: [{ from: 'begin', to: 'reply' }],
  layout: { begin: { x: 0, y: 0 }, reply: { x: 400, y: 0 } },
};

function setDocument(document: Record<string, unknown>) {
  db.update('designs', db.find('designs', 'intake')!.id, { document });
}

function captureDownloads() {
  const created = vi.fn((_blob: Blob) => 'blob:mock');
  Object.assign(URL, { createObjectURL: created, revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  return { created, click };
}

afterEach(() => { vi.restoreAllMocks(); });

describe('A design\'s actions on its solution', () => {
  it('renames a design from its row', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'Actions for Intake' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const dialog = await screen.findByRole('dialog', { name: 'Rename Intake' });
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await user.clear(name);
    expect(within(dialog).getByRole('button', { name: 'Rename' })).toBeDisabled();
    await user.type(name, 'Customer intake');
    await user.click(within(dialog).getByRole('button', { name: 'Rename' }));
    await waitFor(() => expect(db.find('designs', 'intake')!.name).toBe('Customer intake'));
    expect(await screen.findByRole('link', { name: 'Customer intake' })).toBeInTheDocument();
  });

  it('deletes a design after naming the apps that use it', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'Actions for Intake' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete design' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete Intake?' });
    expect(dialog).toHaveTextContent('1 app uses this design');
    expect(dialog).toHaveTextContent('Support chat');
    await user.click(within(dialog).getByRole('button', { name: 'Delete design' }));
    await waitFor(() => expect(db.find('designs', 'intake')).toBeUndefined());
    await waitFor(() => expect(screen.queryByRole('link', { name: 'Intake' })).not.toBeInTheDocument());
  });

  it('keeps the design and says why when the server refuses to delete it', async () => {
    server.use(http.delete(/\/designs\/desk-team$/, () => HttpResponse.json(
      { type: 'about:blank', title: 'Forbidden', status: 403, code: 'studio.auth.forbidden', detail: 'design.delete' }, { status: 403, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'Actions for Service desk team' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete design' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete Service desk team?' });
    expect(dialog).not.toHaveTextContent('uses this design');
    await user.click(within(dialog).getByRole('button', { name: 'Delete design' }));
    expect(await within(dialog).findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(db.find('designs', 'desk-team')).toBeDefined();
  });

  it('offers the export as a workflow document for a flow alone', async () => {
    const { user } = renderApp('/w/default/solutions/support');
    await user.click(await screen.findByRole('button', { name: 'Actions for Triage agent' }));
    const items = await screen.findAllByRole('menuitem');
    expect(items.map((i) => i.textContent)).toEqual(['Rename', 'Delete design']);
  });
});

describe('A design\'s actions on its canvas', () => {
  it('renames the design in place', async () => {
    setDocument(flow);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('button', { name: 'Name: Intake. Edit' }));
    const input = screen.getByRole('textbox', { name: 'Name' });
    await user.clear(input);
    await user.type(input, 'Front desk{Enter}');
    await waitFor(() => expect(db.find('designs', 'intake')!.name).toBe('Front desk'));
  });

  it('exports a flow as a Prism AI Workflow document to download', async () => {
    setDocument(flow);
    const { created, click } = captureDownloads();
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await screen.findByRole('application', { name: /^Canvas/ });
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Export as a workflow document' }));
    const dialog = await screen.findByRole('dialog', { name: 'Export Intake as a workflow document' });
    await within(dialog).findByRole('option', { name: 'Version 8' });
    await user.click(within(dialog).getByRole('button', { name: 'Export' }));
    expect(await within(dialog).findByText('Downloaded intake.workflow.json')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('Document version 0.0.0-draft.h-intake-63.');
    expect(created).toHaveBeenCalledOnce();
    expect(JSON.parse(await created.mock.calls[0]![0].text())).toMatchObject({ format: 'prism.workflow/1.0', name: 'intake' });
    expect(click).toHaveBeenCalledOnce();
    await user.click(within(dialog).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('names each node that keeps a flow from being a workflow document', async () => {
    setDocument({ ...flow, nodes: [...flow.nodes, { id: 'calc', type: 'code', name: 'Work out the refund', config: { source: '1' } }] });
    const { created } = captureDownloads();
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await screen.findByRole('application', { name: /^Canvas/ });
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Export as a workflow document' }));
    const dialog = await screen.findByRole('dialog', { name: 'Export Intake as a workflow document' });
    await user.click(within(dialog).getByRole('button', { name: 'Export' }));
    const blockers = await within(dialog).findByRole('list', { name: 'What prevents it' });
    expect(blockers).toHaveTextContent('Work out the refund: Prism AI Workflow has no step that runs code.');
    expect(dialog).toHaveTextContent("This flow can't be written as a workflow document");
    expect(created).not.toHaveBeenCalled();
  });

  it('deletes the design from its canvas and returns to the solution', async () => {
    setDocument(flow);
    const { user, router } = renderApp('/w/default/solutions/support/designs/desk-team');
    await screen.findByRole('application', { name: /^Canvas/ });
    await user.click(screen.getByRole('button', { name: 'More actions' }));
    expect(screen.queryByRole('menuitem', { name: 'Export as a workflow document' })).not.toBeInTheDocument();
    await user.click(await screen.findByRole('menuitem', { name: 'Delete design' }));
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Delete Service desk team?' })).getByRole('button', { name: 'Delete design' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/w/default/solutions/support'));
    expect(db.find('designs', 'desk-team')).toBeUndefined();
  });
});
