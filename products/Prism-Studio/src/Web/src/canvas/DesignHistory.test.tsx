// A design's versions, history and live saves on the canvas (design 12, section 6.4): two versions compared by the server; the draft's saves
// listed, one opened against the draft and restored; a canvas open read-only following the holder's saves and taking the lock when it is given back; and a context layer's pinned
// question asked through the draft's retrieval, two strategies side by side.
import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

const flow = {
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'reply', type: 'message', name: 'Reply', config: { text: 'Hello' } }],
  edges: [{ from: 'begin', to: 'reply' }],
  layout: { begin: { x: 0, y: 0 }, reply: { x: 400, y: 0 } },
};

function setDocument(slug: string, document: Record<string, unknown>, changes: Record<string, unknown> = {}) {
  const row = db.find('designs', slug)!;
  db.update('designs', row.id, { document, ...changes });
}

function setVersion(number: number, document: Record<string, unknown>) {
  const row = db.find('designs', 'intake')!;
  const version = db.list('versions').find((v) => v.design === row.id && v.number === number)!;
  db.update('versions', version.id, { document });
}

const steps = () => within(screen.getByRole('list', { name: 'Steps of the design' })).getAllByRole('listitem')
  .filter((li) => li.parentElement?.getAttribute('aria-label') === 'Steps of the design').map((li) => li.getAttribute('aria-label'));

describe('Versions compared', () => {
  it('compares a version with another version through the server, by node', async () => {
    setDocument('intake', flow);
    setVersion(8, { ...flow, nodes: [flow.nodes[0], { ...flow.nodes[1], config: { text: 'Hi' } }, { id: 'old', type: 'code', name: 'Old step', config: { source: '1' } }] });
    setVersion(7, { ...flow, nodes: [flow.nodes[0], flow.nodes[1]] });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'Versions' }));
    const list = await screen.findByRole('list', { name: 'Versions' });
    await user.click(within(list).getByRole('button', { name: /Version 8/ }));
    expect(await within(screen.getByRole('region', { name: 'Difference from the draft' })).findByText('1 step removed')).toBeInTheDocument();

    await user.selectOptions(screen.getByRole('combobox', { name: 'Compare with' }), 'Version 7');
    const diff = screen.getByRole('region', { name: 'Difference from another version' });
    expect(await within(diff).findByText('Version 8 against version 7')).toBeInTheDocument();
    expect(diff).toHaveTextContent('1 step removed');
    expect(diff).toHaveTextContent('Old step');
    expect(diff).toHaveTextContent('1 step changed');
    expect(diff).toHaveTextContent('Reply: text');
  });

  it('says so when the server cannot compare them', async () => {
    setDocument('intake', flow);
    setVersion(8, flow);
    server.use(http.get(/\/designs\/intake\/versions\/8\/diff$/, () => HttpResponse.json(
      { type: 'about:blank', title: 'Not found', status: 404, code: 'studio.not_found', detail: 'The design has no such version.' }, { status: 404, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'Versions' }));
    await user.click(within(await screen.findByRole('list', { name: 'Versions' })).getByRole('button', { name: /Version 8/ }));
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Compare with' }), 'Version 7');
    expect(await within(screen.getByRole('region', { name: 'Difference from another version' })).findByRole('alert')).toHaveTextContent("This doesn't exist, or you can't see it.");
  });
});

describe('The draft\'s history', () => {
  it('lists the draft\'s saves, newest first, with who saved each', async () => {
    setDocument('intake', flow);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    const saves = await screen.findByRole('list', { name: 'Saves of the draft' });
    const items = within(saves).getAllByRole('listitem');
    expect(items.map((i) => i.textContent)).toEqual([expect.stringContaining('Save 63'), expect.stringContaining('Save 60'), expect.stringContaining('Save 52')]);
    expect(items[2]).toHaveTextContent('Dana Ilić');
  });

  it('opens an earlier save, shows what changed since, and restores it as an undoable change', async () => {
    setDocument('intake', flow);
    db.update('draftHistory', 'dh_intake_60', { document: { ...flow, nodes: [flow.nodes[0], { ...flow.nodes[1], config: { text: 'Hi' } }, { id: 'old', type: 'code', name: 'Old step', config: { source: '1' } }] } });
    const read: string[] = [];
    server.events.on('request:start', ({ request }) => { if (/\/draft\/history\/\d+$/.test(request.url)) read.push(new URL(request.url).pathname); });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    const saves = await screen.findByRole('list', { name: 'Saves of the draft' });
    const diff = screen.getByRole('region', { name: 'Difference from the draft' });
    expect(diff).toHaveTextContent('Choose a save to compare it with the draft.');

    await user.click(within(saves).getByRole('button', { name: /Save 60/ }));
    expect(await within(diff).findByText('Save 60 against the draft')).toBeInTheDocument();
    expect(within(saves).getByRole('button', { name: /Save 60/ })).toHaveAttribute('aria-pressed', 'true');
    expect(diff).toHaveTextContent('1 step removed');
    expect(diff).toHaveTextContent('Old step');
    expect(diff).toHaveTextContent('1 step changed');
    expect(diff).toHaveTextContent('Reply: text');
    expect(read).toEqual(['/api/v1/workspaces/default/solutions/support/designs/intake/draft/history/60']);
    server.events.removeAllListeners();

    await user.click(within(diff).getByRole('button', { name: 'Restore' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Restore save 60?' });
    expect(confirm).toHaveTextContent("The draft becomes save 60's document. You can undo this.");
    await user.click(within(confirm).getByRole('button', { name: 'Restore' }));
    expect(await within(diff).findByText('The draft is the same as this save.')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Outline' }));
    await waitFor(() => expect(steps()).toEqual(['Start', 'Reply', 'Old step']));
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(steps()).toEqual(['Start', 'Reply']));
  });

  it('says so when the history no longer keeps a save, and lists the saves again', async () => {
    setDocument('intake', flow);
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    const saves = await screen.findByRole('list', { name: 'Saves of the draft' });
    // The save's 30 days pass after the list is read.
    db.remove('draftHistory', 'dh_intake_52');
    await user.click(within(saves).getByRole('button', { name: /Save 52/ }));
    const diff = screen.getByRole('region', { name: 'Difference from the draft' });
    expect(await within(diff).findByText('The history no longer keeps save 52.')).toBeInTheDocument();
    expect(within(diff).queryByRole('button', { name: 'Restore' })).not.toBeInTheDocument();
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Saves of the draft' })).queryByRole('button', { name: /Save 52/ })).not.toBeInTheDocument());
  });

  it('offers no Restore of a save to a person who only views the design', async () => {
    setDocument('intake', flow, { lockedBy: { id: 'usr_sam', name: 'Sam Okafor' } });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    await user.click(within(await screen.findByRole('list', { name: 'Saves of the draft' })).getByRole('button', { name: /Save 60/ }));
    const diff = screen.getByRole('region', { name: 'Difference from the draft' });
    expect(await within(diff).findByText('Save 60 against the draft')).toBeInTheDocument();
    expect(within(diff).getByRole('button', { name: 'Restore' })).toBeDisabled();
  });
});

describe('A draft another person holds', () => {
  it('follows their saves live and takes the lock when they give it back', async () => {
    setDocument('intake', flow, { lockedBy: { id: 'usr_sam', name: 'Sam Okafor' } });
    const encoder = new TextEncoder();
    let push: ((frame: string) => void) | undefined;
    server.use(http.get(/\/designs\/intake\/draft\/events$/, () => new HttpResponse(new ReadableStream<Uint8Array>({
      start(controller) { push = (frame) => controller.enqueue(encoder.encode(frame)); },
    }), { headers: { 'Content-Type': 'text/event-stream' } })));
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    expect(await screen.findByText('Sam Okafor is editing this design. You see their changes as they save.')).toBeInTheDocument();
    await user.click(await screen.findByRole('tab', { name: 'Outline' }));
    await waitFor(() => expect(steps()).toEqual(['Start', 'Reply']));
    await waitFor(() => expect(push).toBeDefined());

    // Sam saves a new step.
    setDocument('intake', { ...flow, nodes: [...flow.nodes, { id: 'thanks', type: 'message', name: 'Thanks', config: { text: 'Thank you' } }] }, { documentHash: 'h-intake-64', draftRevision: 64 });
    push!('event: draft.saved\ndata: {"revision":64,"documentHash":"h-intake-64","by":"usr_sam"}\n\n');
    await waitFor(() => expect(steps()).toEqual(['Start', 'Reply', 'Thanks']));

    // Sam gives the draft back: the canvas takes the lock and can be edited, against Sam's last save.
    setDocument('intake', db.find('designs', 'intake')!.document as Record<string, unknown>, { lockedBy: undefined });
    push!('event: draft.unlocked\ndata: {"by":"usr_sam"}\n\n');
    await waitFor(() => expect(screen.queryByText(/Sam Okafor is editing this design/)).not.toBeInTheDocument());
    const palette = screen.getByRole('navigation', { name: 'Steps' });
    await waitFor(() => expect(within(palette).getByRole('button', { name: 'Add Message' })).not.toHaveAttribute('aria-disabled', 'true'));
  });
});

const layer = {
  schemaVersion: '2.0', kind: 'context', settings: { binding: 'main' }, variables: { conversation: [], environment: [] },
  nodes: [
    { id: 'policies', type: 'dataset', name: 'Policies', config: { dataset: 'ds_policies' } },
    { id: 'strategy', type: 'strategy', name: 'Hybrid search', config: { strategy: 'hybrid' } },
    { id: 'graph', type: 'strategy', name: 'Graph search', config: { strategy: 'graph' } },
  ],
  edges: [],
};

describe('The pinned question', () => {
  it('asks the draft a question through two strategies side by side, and keeps it to ask again', async () => {
    setDocument('policies', layer);
    const sent: unknown[] = [];
    server.events.on('request:start', ({ request }) => { if (request.url.endsWith('draft:try-retrieval')) void request.clone().json().then((b) => sent.push(b)); });
    const { user } = renderApp('/w/default/solutions/handbook/designs/policies');
    await user.click(await screen.findByRole('tab', { name: 'Question' }));
    const pane = await screen.findByRole('region', { name: 'Question' });
    await user.type(within(pane).getByRole('textbox', { name: /Question/ }), 'How long do refunds take?');
    await user.selectOptions(within(pane).getByRole('combobox', { name: 'Compare with' }), 'Graph search');
    await user.click(within(pane).getByRole('button', { name: 'Ask' }));

    const first = await within(pane).findByRole('region', { name: 'Trial of Hybrid search' });
    expect(first).toHaveTextContent('Refunds are issued within 14 days…');
    expect(first).toHaveTextContent('Within 14 days.');
    expect(within(pane).getByRole('region', { name: 'Trial of Graph search' })).toHaveTextContent('Template: layer-graph');
    expect(sent).toEqual([{ question: 'How long do refunds take?', compare: 'graph' }]);
    server.events.removeAllListeners();

    // The question stays while another tab is open.
    await user.click(screen.getByRole('tab', { name: 'Sample' }));
    await user.click(screen.getByRole('tab', { name: 'Question' }));
    expect(within(await screen.findByRole('region', { name: 'Question' })).getByRole('textbox', { name: /Question/ })).toHaveValue('How long do refunds take?');
  });

  it('offers only the draft\'s strategies to compare with, by the catalogue\'s mark on their type', async () => {
    // The answer's settings are in the retrieval lane too, and are no strategy.
    setDocument('policies', { ...layer, nodes: [...layer.nodes, { id: 'answer', type: 'answer-settings', name: 'Answer settings', config: {} }] });
    const { user } = renderApp('/w/default/solutions/handbook/designs/policies');
    await user.click(await screen.findByRole('tab', { name: 'Question' }));
    const compare = within(await screen.findByRole('region', { name: 'Question' })).getByRole('combobox', { name: 'Compare with' });
    await waitFor(() => expect(within(compare).getAllByRole('option').map((o) => o.textContent)).toEqual(['No comparison', 'Hybrid search', 'Graph search']));
  });

  it('places the server\'s refusal on the field it concerns', async () => {
    setDocument('policies', layer);
    server.use(http.post(/\/designs\/policies\/draft:try-retrieval$/, () => HttpResponse.json({
      type: 'about:blank', title: 'Invalid', status: 400, code: 'studio.validation', detail: "The node 'graph' is no strategy of the draft.",
      errors: [{ field: 'compare', code: 'invalid', message: "The node 'graph' is no strategy of the draft." }],
    }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })));
    const { user } = renderApp('/w/default/solutions/handbook/designs/policies');
    await user.click(await screen.findByRole('tab', { name: 'Question' }));
    const pane = await screen.findByRole('region', { name: 'Question' });
    await user.type(within(pane).getByRole('textbox', { name: /Question/ }), 'Refunds?');
    await user.selectOptions(within(pane).getByRole('combobox', { name: 'Compare with' }), 'Graph search');
    await user.click(within(pane).getByRole('button', { name: 'Ask' }));
    expect(await within(pane).findByText("The node 'graph' is no strategy of the draft.")).toBeInTheDocument();
    // On the field, not as the pane's error.
    expect(pane.querySelector('[data-state="error"]')).toBeNull();
  });
});
