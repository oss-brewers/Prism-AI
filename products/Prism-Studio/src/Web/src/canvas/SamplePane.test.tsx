// The sample pane (design 12, section 6.4; T13.12): each stage's result for the pinned document, stepped through, with the stage's node
// selected on the canvas. jsdom cannot upload a File through Vitest's Request, so the design's service is the test's own.
import { act, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { DraftSample } from '@/api/pending';
import { catalogueFixture } from '@/test/canvasFixtures';
import { renderUi } from '@/test/render';
import { indexCatalogue } from './catalogue';
import { SamplePane } from './ContextPanes';
import type { DesignService } from './services';
import { CanvasStoreContext, createCanvasStore } from './store';

const sample: DraftSample = { document: 'Refund policy.pdf', stages: [
  { nodeId: 'parse', stage: '1', label: 'Parse', summary: '3 pages', items: ['Page 1: Refunds'] },
  { nodeId: 'chunk', stage: '2', label: 'Chunk', summary: '12 chunks', items: ['Refunds are issued within 14 days…'] },
  { nodeId: 'index', stage: '7', label: 'Index', summary: '12 chunks indexed', items: ['hybrid index'] },
] };

describe('SamplePane', () => {
  it('steps through each stage\'s result for the pinned document and selects its node', async () => {
    const store = createCanvasStore({ schemaVersion: '2.0', kind: 'context', settings: { binding: 'main' }, variables: { conversation: [], environment: [] },
      nodes: [{ id: 'parse', type: 'parse', name: 'Parse' }, { id: 'chunk', type: 'chunk', name: 'Chunk' }, { id: 'index', type: 'index', name: 'Index' }], edges: [] }, indexCatalogue(catalogueFixture().kinds.context));
    let sent: File | undefined;
    let progress: ((f: number) => void) | undefined;
    let finish: ((s: DraftSample) => void) | undefined;
    const service = { sample: (file: File, onProgress: (f: number) => void) => { sent = file; progress = onProgress; return new Promise<DraftSample>((r) => { finish = r; }); } } as unknown as DesignService;
    const { user } = renderUi(<CanvasStoreContext.Provider value={store}><SamplePane service={service} /></CanvasStoreContext.Provider>);
    const pane = screen.getByRole('region', { name: 'Sample' });
    await user.upload(pane.querySelector('input[type="file"]') as HTMLInputElement, new File(['%PDF'], 'Refund policy.pdf', { type: 'application/pdf' }));
    await waitFor(() => expect(sent?.name).toBe('Refund policy.pdf'));
    act(() => progress!(0.5));
    expect(within(pane).getByRole('progressbar', { name: 'Running the draft over the document' })).toHaveAttribute('aria-valuenow', '0.5');
    act(() => finish!(sample));
    expect(await within(pane).findByText('Pinned: Refund policy.pdf')).toBeInTheDocument();
    expect(within(pane).getByRole('region', { name: 'Result of Parse' })).toHaveTextContent('Page 1: Refunds');
    await waitFor(() => expect([...store.getState().selection]).toEqual(['parse']));
    await user.click(within(pane).getByRole('button', { name: 'Next stage' }));
    expect(within(pane).getByRole('region', { name: 'Result of Chunk' })).toHaveTextContent('Refunds are issued within 14 days');
    expect(pane).toHaveTextContent('Stage 2 of 3');
    await waitFor(() => expect([...store.getState().selection]).toEqual(['chunk']));
    await user.click(within(pane).getByRole('button', { name: 'Next stage' }));
    expect(within(pane).getByRole('button', { name: 'Next stage' })).toBeDisabled();
    expect(within(pane).getByRole('region', { name: 'Result of Index' })).toBeInTheDocument();
  });
});
