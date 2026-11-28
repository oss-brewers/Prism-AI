import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes } from '@/test/render';

import { DatasetListPage, DocumentsPage } from './DatasetPages';
import { dataset, delayedProgressStream, document, run } from './datasetFixtures';

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('DatasetListPageTests', () => {
  it('shows the datasets as cards with their counts, without accessibility violations', async () => {
    signedIn();
    answer('get', '/api/v1/datasets', {
      items: [dataset({ stats: { documents: 3, chunks: '12', tokens: 0, bytes: 0 } })],
      nextCursor: null,
      total: null,
    });

    const { container } = renderRoutes([{ path: '/datasets', element: <DatasetListPage /> }], '/datasets');

    expect(await screen.findByRole('link', { name: 'Handbook' })).toHaveAttribute('href', '/datasets/ds1');
    expect(screen.getByText('3 documents · 12 chunks')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('creates a dataset with its name, language and template, and opens it', async () => {
    signedIn();
    answer('get', '/api/v1/datasets', { items: [], nextCursor: null, total: null });
    answer('get', '/api/v1/models', []);
    answer('get', '/api/v1/default-models', []);
    const created = answer('post', '/api/v1/datasets', dataset({ id: 'ds9', name: 'Policies' }), 201);
    answer('get', '/api/v1/datasets/ds9', dataset({ id: 'ds9', name: 'Policies' }));
    answer('get', '/api/v1/datasets/ds9/documents', { items: [], nextCursor: null, total: null });
    delayedProgressStream('ds9', 0);

    renderRoutes(
      [
        { path: '/datasets', element: <DatasetListPage /> },
        { path: '/datasets/:datasetId', element: <DocumentsPage /> },
      ],
      '/datasets',
    );
    expect(await screen.findByText('There are no datasets in this workspace yet.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create dataset' }));
    const { dialog, button } = await findDialog();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Name/, hidden: true }), 'Policies');
    await userEvent.click(within(dialog).getByRole('combobox', { name: 'Template', hidden: true }));
    await userEvent.click(await screen.findByRole('option', { name: 'One chunk per document', hidden: true }));
    await userEvent.click(button('Create'));

    expect(await screen.findByRole('heading', { name: 'Policies', level: 1 })).toBeInTheDocument();
    expect(await created[0]?.json()).toEqual({ name: 'Policies', language: 'English', template: 'one' });
  });
});

describe('DocumentsPageStreamTests', () => {
  it('updates the loaded list from the stream, and reads it again when a run ends', async () => {
    signedIn();
    answer('get', '/api/v1/datasets/ds1', dataset());
    const lists = answer('get', '/api/v1/datasets/ds1/documents', {
      items: [document({ status: 'queued' })],
      nextCursor: null,
      total: null,
    });
    delayedProgressStream('ds1', 300, run({ status: 'succeeded', stage: 'index', progress: 100 }));

    renderRoutes([{ path: '/datasets/:datasetId', element: <DocumentsPage /> }], '/datasets/ds1');

    expect(await screen.findByText('Succeeded')).toBeInTheDocument();
    await waitFor(() => {
      expect(lists.length).toBeGreaterThan(1);
    });
  });

  it('sends a large file in parts through a resumable upload', async () => {
    signedIn();
    answer('get', '/api/v1/datasets/ds1', dataset());
    answer('get', '/api/v1/datasets/ds1/documents', { items: [], nextCursor: null, total: null });
    delayedProgressStream('ds1', 0);
    const sessions = answer(
      'post',
      '/api/v1/datasets/ds1/uploads',
      {
        id: 'up1',
        datasetId: 'ds1',
        fileName: 'big.txt',
        maxPartBytes: 10 * 1024 * 1024,
        parts: [],
        expiresAt: '2026-11-29T09:00:00Z',
      },
      201,
    );
    const parts = answer('put', '/api/v1/datasets/ds1/uploads/up1/parts/:number', {
      id: 'up1',
      datasetId: 'ds1',
      fileName: 'big.txt',
      maxPartBytes: 10 * 1024 * 1024,
      parts: [],
      expiresAt: '2026-11-29T09:00:00Z',
    });
    const completed = answer('post', '/api/v1/datasets/ds1/uploads/up1/complete', document({ name: 'big.txt' }), 201);

    renderRoutes([{ path: '/datasets/:datasetId', element: <DocumentsPage /> }], '/datasets/ds1');
    await screen.findByText('This dataset has no documents yet. Upload some above.');
    await userEvent.upload(
      screen.getByLabelText('Choose files'),
      new File([new Uint8Array(16 * 1024 * 1024)], 'big.txt', { type: 'text/plain' }),
    );

    await waitFor(() => {
      expect(completed).toHaveLength(1);
    });
    expect(await sessions[0]?.json()).toEqual({ fileName: 'big.txt', size: 16 * 1024 * 1024 });
    expect(parts.map((request) => new URL(request.url).pathname.split('/').at(-1))).toEqual(['1', '2']);
    expect(await completed[0]?.json()).toMatchObject({
      autoParse: true,
      sha256: expect.stringMatching(/^[0-9a-f]{64}$/) as unknown,
    });
    expect(screen.getByRole('progressbar', { name: 'Upload of big.txt' })).toHaveAttribute('aria-valuenow', '1');
  });
});
