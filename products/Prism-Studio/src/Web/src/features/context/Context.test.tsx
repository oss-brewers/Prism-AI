// The Context area over the forwarded API (design 12, section 6.10): datasets and documents with ingestion progress following the dataset's
// stream; artifacts and the graph; a retrieval test with its trace and a comparison; a document opened at a cited passage; memories and
// sources; bindings checked under Settings; and a context layer's activation with its preview.
import { screen, waitFor, within } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';
import { server } from '@/test/server';

describe('Context', () => {
  it('lists datasets and a dataset\'s documents with their ingestion following the stream', async () => {
    const encoder = new TextEncoder();
    let push!: (text: string) => void;
    server.use(http.get(/\/context\/main\/api\/v1\/datasets\/ds_policies\/events$/, () => new Response(new ReadableStream<Uint8Array>({ start(c) { push = (x) => c.enqueue(encoder.encode(x)); } }), { headers: { 'Content-Type': 'text/event-stream' } })));
    const { user } = renderApp('/w/default/context');
    const datasets = await screen.findByRole('list', { name: 'Datasets' });
    expect(datasets).toHaveTextContent('2 documents · 48 chunks');
    await user.click(within(datasets).getByRole('link', { name: 'Policies' }));
    const delivery = await screen.findByRole('group', { name: 'Delivery terms.docx' });
    expect(delivery).toHaveTextContent('Parsing');
    expect(within(delivery).getByRole('progressbar')).toBeInTheDocument();
    await waitFor(() => expect(push).toBeDefined());
    push('event: document.progress\ndata: {"documentId":"doc_delivery","status":"embedding","progress":0.8}\n\n');
    await waitFor(() => expect(within(screen.getByRole('group', { name: 'Delivery terms.docx' })).getByRole('progressbar')).toHaveAttribute('aria-valuenow', '0.8'));
    expect(screen.getByRole('group', { name: 'Delivery terms.docx' })).toHaveTextContent('Embedding');
    db.update('ragDocuments', 'doc_delivery', { status: 'indexed' });
    push('event: document.progress\ndata: {"documentId":"doc_delivery","status":"indexed"}\n\n');
    await waitFor(() => expect(screen.getByRole('group', { name: 'Delivery terms.docx' })).toHaveTextContent('Ready'));
    await user.click(screen.getByRole('tab', { name: 'Artifacts' }));
    expect(await screen.findByRole('region', { name: 'Graph' })).toHaveTextContent('Damage leads to Refund');
    expect(screen.getByRole('region', { name: 'Artifacts' })).toHaveTextContent('Refunds in brief');
  });

  it('tests retrieval with its trace, and compares two settings', async () => {
    const { user } = renderApp('/w/default/context/retrieval');
    const pane = await screen.findByRole('region', { name: 'Retrieval test' });
    await user.type(within(pane).getByRole('textbox', { name: 'Question' }), 'When is a refund issued?');
    await waitFor(() => expect(within(pane).getByRole('button', { name: 'Search' })).toBeEnabled());
    await user.click(within(pane).getByRole('button', { name: 'Search' }));
    expect(await within(pane).findByRole('list', { name: 'Chunks found' })).toHaveTextContent('Refunds are issued within 14 days');
    expect(within(pane).getByRole('list', { name: 'How it searched' })).toHaveTextContent('weighted, keyword 0.3');
    await user.click(within(pane).getByRole('button', { name: 'Compare' }));
    expect(await within(pane).findByRole('list', { name: 'Ranks compared' })).toHaveTextContent('rank 1 → 2');
  });

  it('opens a document at a cited passage', async () => {
    renderApp('/w/default/context/datasets/ds_policies/documents/doc_refunds?passage=ch_2');
    const passages = await screen.findByRole('list', { name: 'Passages' });
    const current = within(passages).getAllByRole('listitem').find((li) => li.getAttribute('aria-current') === 'location')!;
    expect(current).toHaveTextContent('Damaged items are refunded in full');
  });

  it('shows memories with their items, and sources', async () => {
    const { user } = renderApp('/w/default/context/memories');
    await user.click(await screen.findByRole('button', { name: 'Show items' }));
    expect(await screen.findByRole('list', { name: 'Items of Support memory' })).toHaveTextContent('Prefers email over phone.');
    await user.click(screen.getByRole('tab', { name: 'Sources' }));
    expect(await screen.findByRole('list', { name: 'Sources' })).toHaveTextContent('Policies site');
  });

  it('checks a binding under Settings', async () => {
    const { user } = renderApp('/w/default/settings/bindings');
    const binding = await screen.findByRole('group', { name: 'Main knowledge' });
    expect(binding).toHaveTextContent('Reachable');
    await user.click(within(binding).getByRole('button', { name: 'Check' }));
    expect(await within(binding).findByText('Reached, version 5.0.3')).toBeInTheDocument();
  });

  it('previews what a context layer\'s version changes before activating it', async () => {
    const { user } = renderApp('/w/default/solutions/handbook/designs/policies');
    await user.click(await screen.findByRole('button', { name: 'Activate' }));
    const dialog = await screen.findByRole('dialog', { name: 'Activate a version' });
    expect(dialog).toHaveTextContent('Version 1 is current.');
    const preview = await within(dialog).findByRole('region', { name: 'What changes' });
    expect(await within(preview).findByText('Added: Chunk')).toBeInTheDocument();
    expect(preview).toHaveTextContent('Parse: plugin');
    await user.click(within(dialog).getByRole('button', { name: 'Activate' }));
    expect(await within(dialog).findByText('Version 2 is being activated.')).toBeInTheDocument();
    expect(db.find('designs', 'policies')!.activeVersion).toBe(2);
  });
});
