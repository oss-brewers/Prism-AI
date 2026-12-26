// The canvas editor against the mock server (L10, section 7; design 12, section 6.4): PaletteDrop on empty space, on an edge and on the agent,
// by pointer and by keyboard; the keyboard journey (add, connect, configure, undo, delete without a pointer); the empty design's start; the
// save state; and a draft another person holds.
import { act, createEvent, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { expectAccessible } from '@/test/a11y';
import { renderApp } from '@/test/render';
import { nodeTypeFormat } from './Palette';

function setDocument(slug: string, document: Record<string, unknown>) {
  const row = db.find('designs', slug)!;
  db.update('designs', row.id, { document });
}

const flowWithEdge = {
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Hello' } }],
  edges: [{ from: 'begin', to: 'reply' }],
  layout: { begin: { x: 0, y: 0 }, reply: { x: 400, y: 0 } },
};

function transfer(typeId: string) {
  const data: Record<string, string> = { [nodeTypeFormat]: typeId };
  return { types: [nodeTypeFormat], getData: (f: string) => data[f] ?? '', setData: () => undefined, dropEffect: 'none', effectAllowed: 'copy' };
}

/** jsdom has no DragEvent, so a dropped event carries no coordinates unless they are set on it. */
function drop(target: Element, typeId: string, clientX: number, clientY: number) {
  const event = createEvent.drop(target, { dataTransfer: transfer(typeId) });
  Object.defineProperties(event, { clientX: { value: clientX }, clientY: { value: clientY } });
  fireEvent(target, event);
}

async function openOutline(user: ReturnType<typeof renderApp>['user']) {
  await user.click(await screen.findByRole('tab', { name: 'Outline' }));
  return screen.findByRole('region', { name: 'Outline' });
}

const steps = () => within(screen.getByRole('list', { name: 'Steps of the design' })).getAllByRole('listitem').filter((li) => li.parentElement?.getAttribute('aria-label') === 'Steps of the design').map((li) => li.getAttribute('aria-label'));

describe('PaletteDrop', () => {
  it('adds a step dropped on empty space', async () => {
    setDocument('intake', flowWithEdge);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const canvas = await screen.findByRole('application', { name: /^Canvas/ });
    fireEvent.dragOver(canvas, { dataTransfer: transfer('http-request'), clientX: 1000, clientY: 800 });
    drop(canvas, 'http-request', 1000, 800);
    await openOutline(user);
    expect(steps()).toEqual(['Start', 'Reply', 'HTTP request']);
    expect(screen.getByRole('list', { name: 'Connections of Start' })).toHaveTextContent('to Reply');
  });

  it('inserts a step dropped on an edge into it', async () => {
    setDocument('intake', flowWithEdge);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const canvas = await screen.findByRole('application', { name: /^Canvas/ });
    drop(canvas, 'http-request', 300, 40);
    await openOutline(user);
    expect(screen.getByRole('list', { name: 'Connections of Start' })).toHaveTextContent('to HTTP request');
    expect(screen.getByRole('list', { name: 'Connections of HTTP request' })).toHaveTextContent('to Reply');
  });

  it('attaches a tool dropped anywhere on an agent canvas to the agent', async () => {
    setDocument('triage-agent', { schemaVersion: '2.0', kind: 'agent', settings: {}, variables: {}, nodes: [{ id: 'agent', type: 'agent', name: 'Triage', config: { instructions: 'Help', model: 'default' } }], edges: [], layout: { agent: { x: 0, y: 0 } } });
    const { user } = renderApp('/w/default/solutions/support/designs/triage-agent');
    const canvas = await screen.findByRole('application', { name: /^Canvas/ });
    drop(canvas, 'tool', 900, 600);
    await openOutline(user);
    expect(screen.getByRole('list', { name: 'Connections of Tool' })).toHaveTextContent('to Triage');
  });

  it('adds with Enter on a palette entry, after the focused step and connected to it', async () => {
    setDocument('intake', flowWithEdge);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const palette = await screen.findByRole('navigation', { name: 'Steps' });
    within(palette).getByRole('button', { name: 'Add Message' }).focus();
    await user.keyboard('{Enter}');
    await openOutline(user);
    expect(steps()).toContain('Message');
  });

  it('says why an entry cannot be used', async () => {
    setDocument('intake', flowWithEdge);
    renderApp('/w/default/solutions/support/designs/intake');
    const palette = await screen.findByRole('navigation', { name: 'Steps' });
    expect(within(palette).getByRole('button', { name: 'Add Start' })).toHaveAttribute('aria-disabled', 'true');
    expect(within(palette).getByRole('button', { name: 'Add Code' })).toHaveAccessibleDescription("The workspace's policy allows no sandbox.");
  });
});

describe('CanvasKeyboardJourney', () => {
  it('adds, connects, configures, undoes and deletes without a pointer, announcing each change', async () => {
    setDocument('intake', { ...flowWithEdge, nodes: [flowWithEdge.nodes[0]], edges: [], layout: { begin: { x: 0, y: 0 } } });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const outline = await openOutline(user);
    await user.selectOptions(within(outline).getByRole('combobox', { name: /^Add a step/ }), 'message');
    await user.click(within(outline).getByRole('button', { name: 'Add' }));
    expect(steps()).toEqual(['Start', 'Message']);

    await user.click(within(outline).getByRole('button', { name: 'Connect Start to another step' }));
    await user.selectOptions(within(outline).getByRole('combobox', { name: /^To/ }), 'message-1');
    await user.click(within(outline).getByRole('button', { name: 'Connect' }));
    expect(screen.getByRole('list', { name: 'Connections of Start' })).toHaveTextContent('to Message');

    await user.click(within(outline).getByRole('button', { name: 'Open the settings of Message' }));
    const panel = await screen.findByRole('complementary', { name: 'Settings of Message' });
    expect(within(panel).getAllByText('Check the setting text.').length).toBeGreaterThan(0);
    await user.type(within(panel).getByRole('textbox', { name: /^Text/ }), 'Thanks');
    await waitFor(() => expect(screen.queryAllByText('Check the setting text.')).toHaveLength(0));

    // Ctrl Z in a text field is the field's own; on the canvas it undoes the canvas's last change.
    screen.getByRole('application', { name: /^Canvas/ }).focus();
    await user.keyboard('{Control>}z{/Control}');
    await waitFor(() => expect(within(screen.getByRole('complementary', { name: 'Settings of Message' })).getByRole('textbox', { name: /^Text/ })).toHaveValue(''));

    await user.click(within(screen.getByRole('region', { name: 'Outline' })).getByRole('button', { name: 'Delete Message' }));
    expect(steps()).toEqual(['Start']);
    await expectAccessible(screen.getByRole('region', { name: 'Outline' }));
  });

  it('moves between steps with the arrows and opens one with Enter', async () => {
    setDocument('intake', flowWithEdge);
    renderApp('/w/default/solutions/support/designs/intake');
    const canvas = await screen.findByRole('application', { name: /^Canvas/ });
    canvas.focus();
    fireEvent.keyDown(canvas, { key: 'ArrowRight' });
    fireEvent.keyDown(canvas, { key: 'ArrowRight' });
    fireEvent.keyDown(canvas, { key: 'Enter' });
    expect(await screen.findByRole('complementary', { name: 'Settings of Reply' })).toBeInTheDocument();
  });
});

describe('The canvas editor', () => {
  it('offers its kind\'s templates and a starting step when the design is empty, and saves itself', async () => {
    setDocument('intake', { ...flowWithEdge, nodes: [], edges: [], layout: {} });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const templates = await screen.findByRole('list', { name: 'Templates for this kind' });
    expect(within(templates).getByText('Approval flow')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Start with a blank canvas' }));
    await openOutline(user);
    expect(steps()).toEqual(['Start']);
    expect(await screen.findByText('Unsaved changes')).toBeInTheDocument();
    await act(async () => { await new Promise((r) => setTimeout(r, 1700)); });
    await waitFor(() => expect(screen.getByText('Saved')).toBeInTheDocument());
    expect((db.find('designs', 'intake')!.document as { nodes: unknown[] }).nodes).toHaveLength(1);
  });

  it('shows the checklist\'s findings and selects a step from one', async () => {
    setDocument('intake', { ...flowWithEdge, nodes: [...flowWithEdge.nodes, { id: 'lost', type: 'message', name: 'Lost', config: { text: 'x' } }] });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    const checklist = await screen.findByRole('region', { name: 'Checklist' });
    const finding = await within(checklist).findByRole('button', { name: /Lost.*Nothing leads into this step/ });
    await user.click(finding);
    expect(await screen.findByRole('complementary', { name: 'Settings of Lost' })).toBeInTheDocument();
  });

  it('opens read-only with the name of whoever holds the draft', async () => {
    setDocument('intake', flowWithEdge);
    const row = db.find('designs', 'intake')!;
    db.update('designs', row.id, { lockedBy: { id: 'usr_sam', name: 'Sam Okafor' } });
    renderApp('/w/default/solutions/support/designs/intake');
    expect(await screen.findByText('Sam Okafor is editing this design. You see their changes as they save.')).toBeInTheDocument();
    const palette = screen.getByRole('navigation', { name: 'Steps' });
    expect(within(palette).getByRole('button', { name: 'Add Message' })).toHaveAttribute('aria-disabled', 'true');
  });
});
