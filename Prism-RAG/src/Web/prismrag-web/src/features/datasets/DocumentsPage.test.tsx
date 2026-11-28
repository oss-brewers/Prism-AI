import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, HttpResponse, origin, problem, signedIn } from '@/test/api';
import { findAccessibilityViolations } from '@/test/a11y';
import { findDialog, renderRoutes } from '@/test/render';

import { DocumentsPage, rereadIntervalMs } from './DatasetPages';
import { dataset, document, progressStream, run } from './datasetFixtures';

function renderPage() {
  return renderRoutes([{ path: '/datasets/:datasetId', element: <DocumentsPage /> }], '/datasets/ds1');
}

function standardAnswers(documents = [document(), document({ id: 'doc2', name: 'travel.txt', status: 'failed' })]) {
  signedIn();
  answer('get', '/api/v1/datasets/ds1', dataset());
  answer('get', '/api/v1/datasets/ds1/documents', { items: documents, nextCursor: null, total: null });
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('DocumentsPageTests', () => {
  it('renders the documents with their statuses, without accessibility violations', async () => {
    standardAnswers([
      document(),
      document({ id: 'doc2', name: 'travel.txt', status: 'failed' }),
      document({ id: 'doc3', name: 'pay.txt', status: 'pending' }),
    ]);
    progressStream('ds1');

    const { container } = renderPage();

    expect(await screen.findByRole('link', { name: 'leave.txt' })).toHaveAttribute(
      'href',
      '/datasets/ds1/documents/doc1/chunks',
    );
    const [, first, second, third] = screen.getAllByRole('row');
    expect(first).toHaveTextContent('Succeeded');
    expect(second).toHaveTextContent('Failed');
    expect(third).toHaveTextContent('Pending');
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('updates a row from the progress stream: its state, its progress and its stage', async () => {
    standardAnswers([document({ status: 'queued' })]);
    progressStream('ds1', run({ status: 'running', stage: 'chunk', progress: 60 }));

    renderPage();

    expect(await screen.findByText('Running')).toBeInTheDocument();
    expect(await screen.findByText('Chunking')).toBeInTheDocument();
    expect(screen.getByRole('progressbar', { name: 'Progress' })).toBeInTheDocument();
  });

  it('keeps the newer event of a run when the stream delivers an older one after it', async () => {
    standardAnswers([document({ status: 'running' })]);
    progressStream(
      'ds1',
      run({ status: 'succeeded', stage: null, progress: 100, version: 3, finishedAt: '2026-11-28T09:00:09Z' }),
      run({ status: 'running', stage: 'index', progress: 80, version: 2 }),
    );

    renderPage();

    expect(await screen.findByText('Succeeded')).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(screen.queryByText('Indexing')).toBeNull();
  });

  it('shows the list once it was read after a stale event and says the document finished', async () => {
    standardAnswers([document({ status: 'succeeded', updatedAt: '2026-11-28T09:00:09Z' })]);
    progressStream('ds1', run({ status: 'running', stage: 'index', progress: 80, version: 2 }));

    renderPage();

    expect(await screen.findByText('Succeeded')).toBeInTheDocument();
    expect(screen.queryByText('Indexing')).toBeNull();
  });

  it('reads the list again while a document has not finished, in case the stream missed its end', async () => {
    signedIn();
    answer('get', '/api/v1/datasets/ds1', dataset());
    let reads = 0;
    answer('get', '/api/v1/datasets/ds1/documents', () => {
      reads += 1;
      const status = reads === 1 ? 'running' : 'succeeded';
      return HttpResponse.json({ items: [document({ status })], nextCursor: null, total: null });
    });
    progressStream('ds1');

    renderPage();

    expect(await screen.findByText('Running')).toBeInTheDocument();
    expect(await screen.findByText('Succeeded', {}, { timeout: rereadIntervalMs + 2000 })).toBeInTheDocument();
  });
  it('calls the API with the selected documents for each bulk action', async () => {
    standardAnswers();
    progressStream('ds1');
    const parsed = answer('post', '/api/v1/datasets/ds1/documents\\:parse', [], 202);
    const batched = answer('post', '/api/v1/datasets/ds1/documents\\:batch', { affected: 2, notFound: [] });

    renderPage();
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Select leave.txt' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Select travel.txt' }));
    await userEvent.click(screen.getByRole('button', { name: 'Parse' }));

    await waitFor(() => {
      expect(parsed).toHaveLength(1);
    });
    expect(await parsed[0]?.json()).toEqual({ documentIds: ['doc1', 'doc2'] });
    await userEvent.click(screen.getByRole('checkbox', { name: 'Select travel.txt' }));
    await userEvent.click(screen.getByRole('button', { name: 'Disable' }));
    await waitFor(() => {
      expect(batched).toHaveLength(1);
    });
    expect(await batched[0]?.json()).toEqual({ action: 'disable', documentIds: ['doc2'] });
  });

  it('shows each uploaded file with its progress, and the error of one that failed', async () => {
    standardAnswers([]);
    progressStream('ds1');
    let calls = 0;
    const uploaded = answer('post', '/api/v1/datasets/ds1/documents', () => {
      calls += 1;
      return calls === 2
        ? problem(415, 'upload.type_not_allowed', 'Files of the type exe are not accepted.')
        : new Response(JSON.stringify([document({ name: 'good.txt' })]), {
            status: 201,
            headers: { 'Content-Type': 'application/json' },
          });
    });

    renderPage();
    expect(await screen.findByText('This dataset has no documents yet. Upload some above.')).toBeInTheDocument();
    await userEvent.upload(screen.getByLabelText('Choose files'), [
      new File(['hello'], 'good.txt', { type: 'text/plain' }),
      new File(['MZ'], 'bad.exe', { type: 'application/octet-stream' }),
    ]);

    const uploads = await screen.findByRole('list', { name: 'Uploads' });
    expect(within(uploads).getByText('good.txt')).toBeInTheDocument();
    await waitFor(() => {
      expect(uploads.textContent).toContain('Files of the type exe are not accepted.');
    });
    expect(within(uploads).getByRole('progressbar', { name: 'Upload of good.txt' })).toHaveAttribute(
      'aria-valuenow',
      '1',
    );
    expect(new URL(uploaded[0]?.url ?? origin).searchParams.get('autoParse')).toBe('true');
    expect(uploaded[0]?.headers.get('Content-Type')).toMatch(/^multipart\/form-data; boundary=/);
  });

  it('asks before cancelling, and cancels only when confirmed', async () => {
    standardAnswers([document({ status: 'running' })]);
    progressStream('ds1');
    const cancelled = answer('post', '/api/v1/datasets/ds1/documents\\:cancel', {
      cancelled: ['doc1'],
      notRunning: [],
    });

    renderPage();
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Select leave.txt' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel parsing' }));
    const { dialog, button } = await findDialog();

    expect(within(dialog).getByText(/The parsing of the 1 selected documents stops/)).toBeInTheDocument();
    expect(cancelled).toHaveLength(0);
    await userEvent.click(button('Cancel parsing'));
    await waitFor(() => {
      expect(cancelled).toHaveLength(1);
    });
    expect(await cancelled[0]?.json()).toEqual({ documentIds: ['doc1'] });
  });
});
