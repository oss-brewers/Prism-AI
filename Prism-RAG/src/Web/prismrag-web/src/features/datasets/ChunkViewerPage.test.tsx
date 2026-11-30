import type { components } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { useSessionStore } from '@/api/client';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, origin, signedIn } from '@/test/api';
import { findDialog, renderRoutes } from '@/test/render';
import { server } from '@/test/server';
import { present } from '@/test/present';

import { ChunkViewerPage, highlightsOf, markText } from './ChunkViewerPage';
import { document } from './datasetFixtures';

type Schemas = components['schemas'];

vi.mock('pdfjs-dist', () => ({
  GlobalWorkerOptions: {},
  getDocument: () => ({
    promise: Promise.resolve({
      numPages: 3,
      getPage: () =>
        Promise.resolve({
          getViewport: ({ scale }: { scale: number }) => ({ width: 600 * scale, height: 800 * scale }),
          render: () => ({ promise: Promise.resolve(), cancel: () => undefined }),
        }),
    }),
    destroy: () => Promise.resolve(),
  }),
}));

function chunk(change: Partial<Schemas['ChunkView']> = {}): Schemas['ChunkView'] {
  return {
    id: 'c1',
    ordinal: 0,
    kind: 'text',
    text: 'Annual leave is twenty-five days.',
    tokenCount: 7,
    pages: [1],
    headingPath: [],
    available: true,
    imageId: null,
    keywords: ['leave'],
    questions: [],
    tags: [],
    manual: false,
    positions: null,
    ...change,
  };
}

function viewerAnswers(
  mediaType = 'text/plain',
  chunks = [chunk(), chunk({ id: 'c2', ordinal: 1, text: 'Carry-over is five days.', manual: true })],
) {
  signedIn();
  answer('get', '/api/v1/datasets/ds1/documents', { items: [document({ mediaType })], nextCursor: null, total: null });
  const listed = answer('get', '/api/v1/datasets/ds1/documents/doc1/chunks', {
    items: chunks,
    nextCursor: null,
    total: null,
  });
  answer('get', '/api/v1/datasets/ds1/documents/doc1/edits', {
    edited: 1,
    added: 0,
    disabled: 0,
    deleted: 0,
    total: 1,
    documents: 1,
  });
  answer('get', '/api/v1/datasets/ds1/documents/doc1/parsed', {
    generation: 1,
    parserId: 'text.plain',
    pageCount: 1,
    blocks: [
      { order: 0, kind: 'heading', text: 'Leave', page: 0, box: [10, 10, 200, 30], level: 1 },
      {
        order: 1,
        kind: 'paragraph',
        text: 'Annual leave is twenty-five days. Carry-over is five days.',
        page: 0,
        box: null,
        level: null,
      },
    ],
  });
  server.use(
    http.get(`${origin}/api/v1/datasets/ds1/documents/doc1/content`, () =>
      HttpResponse.arrayBuffer(new ArrayBuffer(16)),
    ),
  );
  return listed;
}

function renderViewer() {
  return renderRoutes(
    [{ path: '/datasets/:datasetId/documents/:documentId/chunks', element: <ChunkViewerPage /> }],
    '/datasets/ds1/documents/doc1/chunks',
  );
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
  HTMLCanvasElement.prototype.getContext = vi.fn(() => ({})) as never;
});

describe('ChunkViewerPageTests', () => {
  it('saves an edit of a chunk and reads the list again', async () => {
    const listed = viewerAnswers();
    const saved = answer(
      'patch',
      '/api/v1/datasets/ds1/documents/doc1/chunks/c1',
      chunk({ text: 'Annual leave is thirty days.', manual: true }),
    );
    renderViewer();

    const first = await screen.findByRole('article', { name: 'Chunk 1' });
    await userEvent.click(within(first).getByRole('button', { name: 'Edit' }));
    const { dialog, button } = await findDialog();
    const text = within(dialog).getByRole('textbox', { name: 'Text', hidden: true });
    await userEvent.clear(text);
    await userEvent.type(text, 'Annual leave is thirty days.');
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Questions', hidden: true }), 'How much leave?');
    await userEvent.click(button('Save'));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toEqual({
      text: 'Annual leave is thirty days.',
      keywords: ['leave'],
      questions: ['How much leave?'],
      tags: [],
    });
    await waitFor(() => {
      expect(listed.length).toBeGreaterThan(1);
    });
    expect(
      within(await screen.findByRole('article', { name: 'Chunk 2' }, { timeout: 5000 })).getByText('Changed by hand'),
    ).toBeInTheDocument();
  });

  it('disables a chunk with its switch, adds one, and deletes one after asking', async () => {
    viewerAnswers();
    const batches = answer('post', '/api/v1/datasets/ds1/documents/doc1/chunks:batch', { affected: 1, failures: [] });
    const added = answer(
      'post',
      '/api/v1/datasets/ds1/documents/doc1/chunks',
      chunk({ id: 'c3', ordinal: 2, text: 'Parking is free.', manual: true }),
      201,
    );
    renderViewer();

    const first = await screen.findByRole('article', { name: 'Chunk 1' });
    await userEvent.click(within(first).getByRole('switch', { name: 'Used by retrieval' }));
    await waitFor(() => {
      expect(batches).toHaveLength(1);
    });
    expect(await batches[0]?.json()).toEqual({ action: 'disable', chunkIds: ['c1'] });

    await userEvent.click(screen.getByRole('button', { name: 'Add a chunk' }));
    const adding = await findDialog();
    await userEvent.type(
      within(adding.dialog).getByRole('textbox', { name: 'Text', hidden: true }),
      'Parking is free.',
    );
    await userEvent.click(adding.button('Save'));
    await waitFor(() => {
      expect(added).toHaveLength(1);
    });

    await userEvent.click(
      within(await screen.findByRole('article', { name: 'Chunk 2' }, { timeout: 5000 })).getByRole('button', {
        name: 'Delete',
      }),
    );
    const deleting = await findDialog();
    await userEvent.click(deleting.button('Delete'));
    await waitFor(() => {
      expect(batches).toHaveLength(2);
    });
    expect(await batches[1]?.json()).toEqual({ action: 'delete', chunkIds: ['c2'] });
  });

  it('filters the chunks by whether retrieval uses them, finds them by text, and keeps a chunk whose deletion is cancelled', async () => {
    const listed = viewerAnswers();
    const batches = answer('post', '/api/v1/datasets/ds1/documents/doc1/chunks:batch', { affected: 1, failures: [] });
    renderViewer();

    await screen.findByRole('article', { name: 'Chunk 1' });
    await userEvent.click(screen.getByRole('combobox', { name: 'Show' }));
    await userEvent.click(screen.getByRole('option', { name: 'Disabled' }));
    await waitFor(() => {
      expect(listed.some((request) => new URL(request.url).searchParams.get('available') === 'false')).toBe(true);
    });
    await userEvent.click(screen.getByRole('combobox', { name: 'Show' }));
    await userEvent.click(screen.getByRole('option', { name: 'Used by retrieval' }));
    await waitFor(() => {
      expect(listed.some((request) => new URL(request.url).searchParams.get('available') === 'true')).toBe(true);
    });
    await userEvent.type(screen.getByRole('textbox', { name: 'Search the chunks' }), 'carry');
    expect(await screen.findByRole('article', { name: 'Chunk 2' })).toBeInTheDocument();
    expect(screen.queryByRole('article', { name: 'Chunk 1' })).not.toBeInTheDocument();

    await userEvent.click(
      within(screen.getByRole('article', { name: 'Chunk 2' })).getByRole('button', { name: 'Delete' }),
    );
    const { button } = await findDialog();
    await userEvent.click(button('Cancel'));
    await userEvent.click(screen.getByRole('button', { name: 'Parse again' }));
    const reparse = await findDialog();
    await userEvent.click(reparse.button('Cancel'));
    expect(batches).toHaveLength(0);
  });

  it('warns before a re-parse with the number of chunks changed by hand', async () => {
    viewerAnswers();
    const parsed = answer('post', '/api/v1/datasets/ds1/documents:parse', [], 202);
    renderViewer();

    await userEvent.click(await screen.findByRole('button', { name: 'Parse again' }));
    const { dialog, button } = await findDialog();
    expect(within(dialog).getByText('This drops the manual changes to 1 chunks.')).toBeInTheDocument();
    await userEvent.click(button('Parse again'));

    await waitFor(() => {
      expect(parsed).toHaveLength(1);
    });
    expect(await parsed[0]?.json()).toEqual({ documentIds: ['doc1'] });
  });

  it('shows the parsed blocks with their kinds and pages', async () => {
    viewerAnswers();
    const { container } = renderViewer();

    await userEvent.click(await screen.findByRole('tab', { name: 'Parsed output' }));
    const parsed = await screen.findByRole('region', { name: 'Parsed output' });

    expect(within(parsed).getByText('Heading')).toBeInTheDocument();
    expect(within(parsed).getAllByText('page 1')).toHaveLength(2);
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});

describe('SourceViewerTests', () => {
  it('selecting a chunk brings its region into view, and clicking a region selects its chunk', async () => {
    viewerAnswers('application/pdf', [
      chunk({ positions: [{ page: 0, box: [10, 20, 110, 70] }] }),
      chunk({
        id: 'c2',
        ordinal: 1,
        text: 'Carry-over is five days.',
        positions: [{ page: 2, box: [10, 400, 110, 450] }],
      }),
    ]);
    renderViewer();

    const regions = await screen.findAllByRole('button', { name: /A chunk on page/ });
    await userEvent.click(present(regions[0]));
    expect(screen.getByRole('article', { name: 'Chunk 1' })).toHaveAttribute('aria-current', 'true');

    await userEvent.click(
      within(screen.getByRole('article', { name: 'Chunk 2' })).getByRole('button', { name: 'Chunk 2' }),
    );
    const viewer = screen.getByRole('document', { name: 'Source document' });
    expect(viewer.scrollTop).toBe(16 + 2 * (800 * 1.25 + 16) + 400 * 1.25 - 16);
    expect(await screen.findByRole('region', { name: 'Page 3' })).toBeInTheDocument();
    expect(screen.getByRole('article', { name: 'Chunk 2' })).toHaveAttribute('aria-current', 'true');
  });

  it('marks the chosen chunk in the text of a format without positions', async () => {
    viewerAnswers();
    renderViewer();

    await userEvent.click(
      within(await screen.findByRole('article', { name: 'Chunk 2' })).getByRole('button', { name: 'Chunk 2' }),
    );

    const source = await screen.findByLabelText('Text of the source document');
    await waitFor(() => {
      expect(within(source).getByText('Carry-over is five days.', { selector: 'mark' })).toBeInTheDocument();
    });
  });

  it('finds the regions of chunks and the place of a text', () => {
    expect(
      highlightsOf([
        chunk({
          positions: [
            { page: 1, box: [1, 2, 3, 4] },
            { page: 2, box: [5, 6, 7, 8] },
          ],
        }),
        chunk({ id: 'c2' }),
      ]),
    ).toEqual([
      { id: 'c1', page: 1, box: [1, 2, 3, 4] },
      { id: 'c1', page: 2, box: [5, 6, 7, 8] },
    ]);
    expect(markText('One two three', 'two')).toEqual([
      { text: 'One ', marked: false },
      { text: 'two', marked: true },
      { text: ' three', marked: false },
    ]);
    expect(markText('One two', 'four')).toEqual([{ text: 'One two', marked: false }]);
    expect(markText('One two', undefined)).toEqual([{ text: 'One two', marked: false }]);
  });
});
