import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, origin, problem, signedIn } from '@/test/api';
import { present } from '@/test/present';
import { findDialog, renderRoutes } from '@/test/render';
import { server } from '@/test/server';

import { IngestionLogPage } from './DatasetPages';
import { DatasetSettingsPage } from './DatasetSettingsPage';
import { dataset, document, run } from './datasetFixtures';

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
  answer('get', '/api/v1/catalog/templates', [
    {
      id: 'general',
      displayName: 'General',
      description: 'Splits text by tokens and delimiters.',
      formats: ['pdf', 'docx'],
      example: 'A policy handbook',
    },
    {
      id: 'table',
      displayName: 'Table',
      description: 'One chunk per row, with column roles.',
      formats: ['xlsx', 'csv'],
      example: 'A price list',
    },
  ]);
  answer('get', '/api/v1/datasets/ds1/edits', { edited: 2, added: 1, disabled: 0, deleted: 0, total: 3, documents: 1 });
  answer('get', '/api/v1/datasets/ds1/documents', {
    items: [document(), document({ id: 'doc2', name: 'pay.txt' })],
    nextCursor: null,
    total: null,
  });
}

function renderSettings() {
  renderRoutes([{ path: '/datasets/:datasetId/settings', element: <DatasetSettingsPage /> }], '/datasets/ds1/settings');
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
    await userEvent.click(await screen.findByRole('tab', { name: 'Chunker' }));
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

  it('shows the help of the template chosen, and the column roles editor for the Table template alone', async () => {
    settingsAnswers();
    const saved = answer('patch', '/api/v1/datasets/ds1', dataset());
    renderSettings();

    // The help of a built-in template is the client's own, in the user's language, not the server's English.
    expect(
      await screen.findByText(
        'Splits any document into chunks of about the chosen size, at the delimiters, keeping tables and figures whole.',
      ),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Chunker' }));
    expect(screen.queryByRole('region', { name: 'Column roles' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'General' }));
    await userEvent.click(screen.getByRole('combobox', { name: 'Template' }));
    await userEvent.click(screen.getByRole('option', { name: 'Table' }));
    expect(await screen.findByText(/^One chunk per row, its columns as "column: value" lines/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Chunker' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a column' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Column' }), 'Region');
    await userEvent.click(screen.getByRole('combobox', { name: 'Role' }));
    await userEvent.click(screen.getByRole('option', { name: 'Filter only' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toMatchObject({
      template: 'table',
      chunker: { columnRoles: { Region: 'metadata' } },
    });
  });

  it('refuses OCR off without vision enhancement, and keeps the extractor switches independent', async () => {
    settingsAnswers();
    const saved = answer('patch', '/api/v1/datasets/ds1', dataset());
    renderSettings();

    await userEvent.click(await screen.findByRole('tab', { name: 'Parser' }));
    await userEvent.click(screen.getByRole('switch', { name: 'Recognise the text of scanned pages and images (OCR)' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(
      await screen.findByText('With OCR off, turn vision enhancement on, or scanned pages have no text.'),
    ).toBeInTheDocument();
    expect(saved).toHaveLength(0);

    await userEvent.click(screen.getByRole('switch', { name: 'Describe figures with a vision model' }));
    await userEvent.click(screen.getByRole('tab', { name: 'Extractor' }));
    await userEvent.click(screen.getByRole('switch', { name: 'Summarise each chunk in context' }));
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Questions a chunk' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Questions a chunk' }), '3');
    await userEvent.click(screen.getByRole('checkbox', { name: 'File name' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Field name' }), 'department');
    await userEvent.click(screen.getByRole('tab', { name: 'Indexer' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Questions' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toMatchObject({
      parser: { ocr: false, vision: { enabled: true } },
      enrichment: {
        keywords: 0,
        questions: 3,
        summary: true,
        builtInMetadata: ['file_name'],
        metadataFields: [{ name: 'department', type: 'text' }],
      },
      indexer: { embeddedFields: ['text', 'questions'] },
    });
  });

  it('sends the vision, parser and indexer settings, and checks the page ranges, the weight and the embedded fields', async () => {
    settingsAnswers();
    const saved = answer('patch', '/api/v1/datasets/ds1', dataset());
    renderSettings();

    await userEvent.click(await screen.findByRole('tab', { name: 'Parser' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Pages to read' }), '9-2x');
    await userEvent.click(screen.getByRole('switch', { name: 'Describe figures with a vision model' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Vision model' }), 'vision@main@scripted');
    await userEvent.click(screen.getByRole('switch', { name: 'Describe tables too' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Parser' }), 'pdf.text');
    await userEvent.click(screen.getByRole('tab', { name: 'Indexer' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Text' }));
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Weight of the file name' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Weight of the file name' }), '2');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Embed at least one field.')).toBeInTheDocument();
    expect(screen.getByText('The weight is from 0 to 1.')).toBeInTheDocument();
    expect(screen.getByText('Some settings are not valid; look through the tabs.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('tab', { name: 'Parser' }));
    expect(screen.getByText('Write the pages as ranges such as 1-10,15.')).toBeInTheDocument();
    await userEvent.clear(screen.getByRole('textbox', { name: 'Pages to read' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Pages to read' }), '1-3, 7');
    await userEvent.click(screen.getByRole('tab', { name: 'Indexer' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Summary' }));
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Weight of the file name' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Weight of the file name' }), '0.3');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toMatchObject({
      parser: {
        pageRanges: '1-3, 7',
        vision: { enabled: true, model: 'vision@main@scripted', tables: true },
        parserId: 'pdf.text',
      },
      indexer: { filenameWeight: 0.3, embeddedFields: ['summary'] },
    });
  });

  it('edits and removes generated fields and column roles, and checks the field names and counts', async () => {
    settingsAnswers({
      parsingMode: {
        template: 'table',
        pipelineVersionId: null,
        parser: { pageRanges: null },
        chunker: {
          chunkSize: 512,
          overlapPercent: 0,
          delimiters: ['\n'],
          columnRoles: { Region: 'metadata', Price: 'both' },
        },
        indexer: { filenameWeight: 0.1, embeddedFields: ['text'] },
        enrichment: {
          keywords: 2,
          questions: 0,
          summary: false,
          required: false,
          metadataFields: [{ name: 'team', type: 'text', description: 'The team' }],
          builtInMetadata: ['file_name'],
        },
      },
    });
    const saved = answer('patch', '/api/v1/datasets/ds1', dataset());
    renderSettings();

    await userEvent.click(await screen.findByRole('tab', { name: 'Chunker' }));
    await userEvent.click(present(screen.getAllByRole('button', { name: 'Remove' })[0]));
    await userEvent.click(screen.getByRole('tab', { name: 'Extractor' }));
    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Keywords a chunk' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Keywords a chunk' }), '99');
    await userEvent.click(screen.getByRole('switch', { name: 'Fail a document whose enrichment fails' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'File name' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Update time' }));
    await userEvent.clear(screen.getByRole('textbox', { name: 'Field name' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Field name' }), 'bad name');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Ask for 0 to 30 keywords a chunk.')).toBeInTheDocument();
    expect(screen.getByText('Name each field with letters, digits and underscores.')).toBeInTheDocument();

    await userEvent.clear(screen.getByRole('spinbutton', { name: 'Keywords a chunk' }));
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Keywords a chunk' }), '5');
    await userEvent.clear(screen.getByRole('textbox', { name: 'Field name' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Field name' }), 'unit');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' and unit');
    await userEvent.click(screen.getByRole('combobox', { name: 'Type' }));
    await userEvent.click(screen.getByRole('option', { name: 'List' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    await userEvent.click(present(screen.getAllByRole('button', { name: 'Remove' })[1]));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(saved).toHaveLength(1);
    });
    expect(await saved[0]?.json()).toMatchObject({
      chunker: { columnRoles: { Price: 'both' } },
      enrichment: {
        keywords: 5,
        required: true,
        builtInMetadata: ['update_time'],
        metadataFields: [{ name: 'unit', type: 'list', description: 'The team and unit' }],
      },
    });
  });

  it('applies the settings to every document, after saying how many manual changes that drops', async () => {
    settingsAnswers();
    const parsed = answer('post', '/api/v1/datasets/ds1/documents:parse', [], 202);
    renderSettings();

    await userEvent.click(await screen.findByRole('button', { name: 'Apply to existing documents' }));
    const { dialog, button } = await findDialog();
    expect(
      within(dialog).getByText(
        'The 2 documents are parsed again with these settings, which drops the manual changes to 3 chunks in 1 documents.',
      ),
    ).toBeInTheDocument();
    await userEvent.click(button('Apply to existing documents'));

    await waitFor(() => {
      expect(parsed).toHaveLength(1);
    });
    expect(await parsed[0]?.json()).toEqual({ documentIds: ['doc1', 'doc2'] });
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
