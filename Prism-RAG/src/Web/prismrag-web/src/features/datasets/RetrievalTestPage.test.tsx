import type { components } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import { answer, signedIn } from '@/test/api';
import { renderRoutes } from '@/test/render';

import { highlightParts, RetrievalTestPage } from './RetrievalTestPage';

type Schemas = components['schemas'];

function chunk(change: Partial<Schemas['RankedChunk']> = {}): Schemas['RankedChunk'] {
  return {
    id: 'c1',
    kind: 'text',
    text: 'Annual leave is twenty-five days.',
    highlightedText: '<em>Annual</em> <em>leave</em> is twenty-five days.',
    document: 'doc_1',
    documentName: 'leave.txt',
    dataset: 'ds1',
    pages: [2],
    positions: null,
    imageRef: null,
    headingPath: ['Leave'],
    metadata: null,
    sourceUrl: null,
    relevance: 0.8125,
    keywordSimilarity: 0.5,
    semanticSimilarity: 0.9,
    featureBoost: 0,
    ...change,
  };
}

function response(change: Partial<Schemas['RetrievalResponse']> = {}): Schemas['RetrievalResponse'] {
  return { chunks: [chunk()], documents: [], total: 1, trace: null, ...change };
}

async function bodies(requests: Request[]): Promise<Schemas['RetrievalRequest'][]> {
  return Promise.all(requests.map(async (request) => (await request.clone().json()) as Schemas['RetrievalRequest']));
}

function renderPage() {
  renderRoutes([{ path: '/datasets/:datasetId/test', element: <RetrievalTestPage /> }], '/datasets/ds1/test');
}

async function search(question: string) {
  await userEvent.type(await screen.findByRole('textbox', { name: 'Question' }), question);
  await userEvent.click(screen.getByRole('button', { name: 'Search' }));
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
  signedIn();
});

describe('RetrievalTestPageTests', () => {
  it('retrieves the question with the default settings, and shows each result with its three scores and its document', async () => {
    const requests = answer('post', '/api/v1/retrieval', response());
    renderPage();

    await search('annual leave');

    const result = await screen.findByLabelText('Result 1');
    expect(within(result).getByText('Relevance 0.813')).toBeInTheDocument();
    expect(within(result).getByText('Keyword 0.500')).toBeInTheDocument();
    expect(within(result).getByText('Vector 0.900')).toBeInTheDocument();
    expect(within(result).getByRole('link', { name: 'leave.txt' })).toHaveAttribute(
      'href',
      '/datasets/ds1/documents/doc_1/chunks',
    );
    expect(within(result).getByText('Pages 2')).toBeInTheDocument();
    const [body] = await bodies(requests);
    expect(body).toMatchObject({
      question: 'annual leave',
      datasets: ['ds1'],
      settings: { similarityThreshold: 0.2, keywordWeight: 0.7, rerankCandidates: 64, topN: 8, fusion: 'weighted-sum' },
      includeTrace: false,
    });
  });

  it('sends the settings beyond the numbers: the rerank model, the query steps, the metadata filter and expansion', async () => {
    const requests = answer('post', '/api/v1/retrieval', response());
    renderPage();

    await userEvent.type(await screen.findByRole('textbox', { name: 'Rerank model' }), 'rerank@main@cohere');
    await userEvent.click(screen.getByRole('switch', { name: 'Rewrite follow-up questions' }));
    await userEvent.click(screen.getByRole('switch', { name: 'Return the parents of child chunks' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Also search in these languages' }), 'de');
    await userEvent.click(screen.getByRole('combobox', { name: 'Metadata filter' }));
    await userEvent.click(screen.getByRole('option', { name: 'Automatic' }));
    await search('annual leave');

    await waitFor(() => {
      expect(requests.length).toBeGreaterThan(0);
    });
    const sent = await bodies(requests);
    expect(sent[sent.length - 1]?.settings).toMatchObject({
      rerankModel: 'rerank@main@cohere',
      multiTurn: true,
      expandParents: false,
      crossLanguages: ['de'],
      metadataFilter: { mode: 'auto', logic: 'and', conditions: null, fields: null },
    });
  });

  it('retrieves again once a changed control has settled, and only then', async () => {
    const requests = answer('post', '/api/v1/retrieval', response());
    renderPage();
    await search('annual leave');
    await waitFor(() => {
      expect(requests).toHaveLength(1);
    });

    const topN = screen.getByRole('spinbutton', { name: 'Top N' });
    await userEvent.clear(topN);
    await userEvent.type(topN, '3');

    await waitFor(() => {
      expect(requests).toHaveLength(2);
    });
    const sent = await bodies(requests);
    expect(sent[1]?.settings?.topN).toBe(3);
  });

  it('renders the highlights as text, so that markup in a chunk is shown and never run', async () => {
    answer(
      'post',
      '/api/v1/retrieval',
      response({
        chunks: [
          chunk({
            text: '<script>alert(1)</script> leave',
            highlightedText: '&lt;script&gt;alert(1)&lt;/script&gt; <em>leave</em>',
          }),
        ],
      }),
    );
    renderPage();

    await search('leave');

    expect(await screen.findByText('<script>alert(1)</script>', { exact: false })).toBeInTheDocument();
    expect(document.querySelector('script')).toBeNull();
    expect(screen.getByText('leave', { selector: 'mark' })).toBeInTheDocument();
    expect(highlightParts('a &amp; <em>b</em>')).toEqual([
      { text: 'a & ', marked: false },
      { text: 'b', marked: true },
    ]);
  });

  it('says when no chunk passes the threshold', async () => {
    answer('post', '/api/v1/retrieval', response({ chunks: [], total: 0 }));
    renderPage();

    await search('zebra');

    expect(await screen.findByText('No chunk passed the threshold.')).toBeInTheDocument();
  });

  it('shows the trace when it is switched on, with the analysed query and every step', async () => {
    const requests = answer(
      'post',
      '/api/v1/retrieval',
      response({
        trace: {
          query: 'annual leave',
          steps: [
            { id: 'retrieval.scope', order: 100, durationMs: 1.25, candidates: 0, notes: [] },
            {
              id: 'retrieval.recall',
              order: 600,
              durationMs: 4,
              candidates: 12,
              notes: ['Only the keyword leg searched.'],
            },
          ],
        },
      }),
    );
    renderPage();
    await search('annual leave');
    expect(screen.queryByRole('region', { name: 'Trace' })).toBeNull();

    await userEvent.click(screen.getByRole('switch', { name: 'Show the trace' }));

    const trace = await screen.findByRole('region', { name: 'Trace' });
    expect(within(trace).getByText('Analysed query: annual leave')).toBeInTheDocument();
    expect(within(trace).getByText(/600 retrieval\.recall: 4\.0 ms, 12 candidates/)).toBeInTheDocument();
    expect(within(trace).getByText(/Only the keyword leg searched\./)).toBeInTheDocument();
    const sent = await bodies(requests);
    expect(sent.at(-1)?.includeTrace).toBe(true);
  });

  it('refuses a top N above the rerank candidates without asking the server', async () => {
    const requests = answer('post', '/api/v1/retrieval', response());
    renderPage();
    await search('annual leave');
    await waitFor(() => {
      expect(requests).toHaveLength(1);
    });

    const candidates = screen.getByRole('spinbutton', { name: 'Rerank candidates' });
    await userEvent.clear(candidates);
    await userEvent.type(candidates, '4');

    expect(await screen.findByText('Enter a whole number from 1 to the rerank candidates.')).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(requests).toHaveLength(1);
  });
});
