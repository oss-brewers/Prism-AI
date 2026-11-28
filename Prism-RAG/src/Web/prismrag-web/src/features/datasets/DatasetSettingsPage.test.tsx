import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, origin, problem, signedIn } from '@/test/api';
import { renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { ChunkListPage, DatasetSettingsPage, IngestionLogPage } from './DatasetPages';
import { dataset, run } from './datasetFixtures';

function settingsAnswers(change: Parameters<typeof dataset>[0] = {}) {
  signedIn();
  server.use(
    http.get(`${origin}/api/v1/datasets/ds1`, () => HttpResponse.json(dataset(change), { headers: { ETag: '"v1"' } })),
  );
  answer('get', '/api/v1/models', [
    {
      reference: 'embed@main@scripted',
      name: 'embed',
      instanceName: 'main',
      providerId: 'scripted',
      capabilities: ['embedding'],
    },
  ]);
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('DatasetSettingsPageTests', () => {
  it('disables the embedding model, with the reason, once the dataset has chunks', async () => {
    settingsAnswers({ stats: { documents: 1, chunks: 12, tokens: 300, bytes: 10 } });

    renderRoutes(
      [{ path: '/datasets/:datasetId/settings', element: <DatasetSettingsPage /> }],
      '/datasets/ds1/settings',
    );

    expect(
      await screen.findByText('The embedding model cannot change once the dataset has chunks.'),
    ).toBeInTheDocument();
    expect(await screen.findByRole('combobox', { name: 'Embedding model' })).toBeDisabled();
  });

  it('checks the ranges of the chunk size and the overlap before saving', async () => {
    settingsAnswers();
    const saved = answer('patch', '/api/v1/datasets/ds1', dataset());

    renderRoutes(
      [{ path: '/datasets/:datasetId/settings', element: <DatasetSettingsPage /> }],
      '/datasets/ds1/settings',
    );
    const size = await screen.findByRole('spinbutton', { name: 'Chunk size (tokens)' });
    await userEvent.clear(size);
    await userEvent.type(size, '20');
    const overlap = screen.getByRole('spinbutton', { name: 'Overlap (%)' });
    await userEvent.clear(overlap);
    await userEvent.type(overlap, '75');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Enter a whole number from 64 to 8192.')).toBeInTheDocument();
    expect(screen.getByText('Enter a whole number from 0 to 50.')).toBeInTheDocument();
    expect(saved).toHaveLength(0);

    await userEvent.clear(size);
    await userEvent.type(size, '256');
    await userEvent.clear(overlap);
    await userEvent.type(overlap, '10');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(saved[0]?.headers.get('If-Match')).toBe('"v1"');
    expect(await saved[0]?.json()).toMatchObject({
      chunker: { chunkSize: 256, overlapPercent: 10, delimiters: ['\n'] },
    });
    expect(await screen.findByText('The settings are saved.')).toBeInTheDocument();
  });

  it('says so when someone else changed the dataset first', async () => {
    settingsAnswers();
    answer('patch', '/api/v1/datasets/ds1', () => problem(412, 'precondition.failed', 'The dataset changed.'));

    renderRoutes(
      [{ path: '/datasets/:datasetId/settings', element: <DatasetSettingsPage /> }],
      '/datasets/ds1/settings',
    );
    await userEvent.click(await screen.findByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Someone else changed this dataset')).toBeInTheDocument();
    expect(screen.getByText(/Reload the page and make your change again/)).toBeInTheDocument();
  });
});

describe('IngestionLogPageTests', () => {
  it('shows a failed run with its stage and error, and its detail', async () => {
    signedIn();
    answer('get', '/api/v1/datasets/ds1/ingestion-runs', {
      items: [run({ status: 'failed', stage: 'parse', error: 'The file is damaged.' })],
      nextCursor: null,
      total: null,
    });
    answer('get', '/api/v1/ingestion-runs/run1', {
      run: run({ status: 'failed', stage: 'parse', error: 'The file is damaged.' }),
      stages: [
        {
          stage: 'parse',
          status: 'failed',
          startedAt: '2026-11-28T09:00:01Z',
          finishedAt: '2026-11-28T09:00:02Z',
          durationMs: 900,
          error: 'The file is damaged.',
        },
      ],
      messages: [
        { at: '2026-11-28T09:00:02Z', level: 'error', stage: 'parse', text: 'Parse failed: The file is damaged.' },
      ],
    });

    renderRoutes([{ path: '/datasets/:datasetId/log', element: <IngestionLogPage /> }], '/datasets/ds1/log');

    expect((await screen.findAllByText('The file is damaged.')).length).toBeGreaterThan(0);
    expect(screen.getByText('Parsing')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Show' }));
    expect(await screen.findByText(/Parse failed: The file is damaged\./)).toBeInTheDocument();
    expect(screen.getByText('900 ms')).toBeInTheDocument();
  });

  it('filters the runs by status', async () => {
    signedIn();
    const runs = answer('get', '/api/v1/datasets/ds1/ingestion-runs', (request) => {
      const status = new URL(request.url).searchParams.get('status');
      return HttpResponse.json({ items: status === 'failed' ? [] : [run()], nextCursor: null, total: null });
    });

    renderRoutes([{ path: '/datasets/:datasetId/log', element: <IngestionLogPage /> }], '/datasets/ds1/log');
    expect(await screen.findByText('Running')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('combobox', { name: 'Status' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Failed' }));

    expect(await screen.findByText('No runs yet.')).toBeInTheDocument();
    expect(new URL(runs.at(-1)?.url ?? origin).searchParams.get('status')).toBe('failed');
  });
});

describe('ChunkListPageTests', () => {
  it('pages through the chunks and searches them', async () => {
    signedIn();
    const pages = answer('get', '/api/v1/datasets/ds1/documents/doc1/chunks', (request) => {
      const url = new URL(request.url);
      const cursor = url.searchParams.get('cursor');
      const search = url.searchParams.get('search');
      const chunk = (ordinal: number, text: string) => ({
        id: `c${String(ordinal)}`,
        ordinal,
        kind: 'text',
        text,
        tokenCount: 3,
        pages: [1],
        headingPath: [],
        available: true,
      });
      if (search) return HttpResponse.json({ items: [chunk(4, 'Carry-over rules')], nextCursor: null, total: null });
      return HttpResponse.json(
        cursor
          ? { items: [chunk(1, 'Second chunk')], nextCursor: null, total: null }
          : { items: [chunk(0, 'First chunk')], nextCursor: 'next', total: null },
      );
    });

    renderRoutes(
      [{ path: '/datasets/:datasetId/documents/:documentId/chunks', element: <ChunkListPage /> }],
      '/datasets/ds1/documents/doc1/chunks',
    );
    expect(await screen.findByText('First chunk')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('Second chunk')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Previous' }));
    expect(await screen.findByText('First chunk')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Search the chunks' }), 'carry');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    expect(await screen.findByText('Carry-over rules')).toBeInTheDocument();
    expect(new URL(pages.at(-1)?.url ?? origin).searchParams.get('search')).toBe('carry');
  });
});
