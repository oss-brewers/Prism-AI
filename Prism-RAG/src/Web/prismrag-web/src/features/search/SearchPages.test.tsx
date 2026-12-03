import type { ServerEvent } from '@prismrag/client';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import {
  highlightParts,
  type SearchApp,
  type SearchEvent,
  type SearchQuery,
  type SearchStreamer,
} from '@/api/searchApps';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { findDialog, renderRoutes } from '@/test/render';

import {
  PublicSearchPage,
  SearchAppListPage,
  SearchPage,
  applySearchEvent,
  draftOf,
  emptySearch,
  requestOf,
} from './SearchPages';

function app(change: Partial<SearchApp> = {}): SearchApp {
  return {
    id: 's1',
    name: 'Handbook',
    description: 'The staff handbook.',
    datasets: ['ds1'],
    retrieval: {
      similarityThreshold: 0.2,
      keywordWeight: 0.7,
      rerankCandidates: 64,
      topN: 8,
      fusion: 'weighted-sum',
      highlight: true,
    },
    chatModel: 'gpt@main@openai',
    temperature: 0.2,
    features: { summary: true, related: true, mindMap: true },
    sharingScope: 'workspace',
    public: false,
    ownerUserId: 'usr_01',
    createdAt: '2026-12-03T09:00:00Z',
    updatedAt: '2026-12-03T09:00:00Z',
    ...change,
  };
}

const hit = (
  chunkId: string,
  text: string,
  highlighted: string | null,
  document = 'd1',
  name = 'Leave policy.pdf',
) => ({
  chunkId,
  document,
  documentName: name,
  dataset: 'ds1',
  text,
  highlighted,
  pages: [3],
  positions: null,
  score: 0.9,
});

const results: ServerEvent<SearchEvent> = {
  id: '1',
  event: 'results',
  data: {
    documents: [
      {
        document: 'd1',
        name: 'Leave policy.pdf',
        dataset: 'ds1',
        hits: 1,
        bestScore: 0.9,
        results: [hit('a1', 'Annual leave is 25 days.', '<em>Annual</em> leave is 25 days.')],
      },
      {
        document: 'd2',
        name: 'Sickness.pdf',
        dataset: 'ds1',
        hits: 1,
        bestScore: 0.8,
        results: [hit('s1', 'Sick leave needs a note.', null, 'd2', 'Sickness.pdf')],
      },
    ],
    allDocuments: [
      { document: 'd1', name: 'Leave policy.pdf', dataset: 'ds1', hits: 1, bestScore: 0.9, results: [] },
      { document: 'd2', name: 'Sickness.pdf', dataset: 'ds1', hits: 1, bestScore: 0.8, results: [] },
    ],
    total: 2,
    page: 1,
  },
};

function event(name: string, data: Record<string, unknown>): ServerEvent<SearchEvent> {
  return { id: name, event: name, data: data };
}

/** A streamer that answers with the events given, after the gate when one is given, and records what it was asked. */
function scripted(events: readonly ServerEvent<SearchEvent>[], gate?: Promise<void>) {
  const asked: SearchQuery[] = [];
  const streamer: SearchStreamer = async function* stream(_app, query) {
    asked.push(query);
    yield results;
    if (gate) await gate;
    for (const next of events) yield next;
  };
  return { streamer, asked };
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('SearchPageTests', () => {
  it('renders the sections progressively: the results first, then the summary, the related searches and the mind map', async () => {
    signedIn();
    answer('get', '/api/v1/search-apps/s1', app());
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    const { streamer } = scripted(
      [
        event('summary.delta', { text: 'Annual leave is 25 days ' }),
        event('summary.completed', {
          text: 'Annual leave is 25 days [1].',
          sources: [{ id: 1, kind: 'corpus', chunkId: 'a1', documentName: 'Leave policy.pdf' }],
        }),
        event('related', { queries: ['sick leave', 'carry over'] }),
        event('mindmap', { mindMap: { label: 'leave', children: [{ label: 'Annual leave', children: [] }] } }),
        event('done', {}),
      ],
      gate,
    );
    const { container } = renderRoutes(
      [{ path: '/search-apps/:searchAppId', element: <SearchPage streamer={streamer} /> }],
      '/search-apps/s1',
    );

    await userEvent.type(await screen.findByRole('textbox', { name: 'Search' }), 'leave');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    const found = await screen.findByRole('region', { name: 'Results' });
    expect(within(found).getByText('Leave policy.pdf')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Summary' })).not.toBeInTheDocument();
    release();

    const summary = await screen.findByRole('region', { name: 'Summary' });
    expect(within(summary).getByText('Annual leave is 25 days [1].')).toBeInTheDocument();
    expect(within(summary).getByRole('list', { name: 'Sources' })).toHaveTextContent('Leave policy.pdf');
    expect(await screen.findByRole('button', { name: 'carry over' })).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Mind map' })).getByText('Annual leave')).toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('filters by a selected document, searches a related search, and opens a preview at the match', async () => {
    signedIn();
    answer('get', '/api/v1/search-apps/s1', app());
    const { streamer, asked } = scripted([event('related', { queries: ['sick leave'] }), event('done', {})]);
    renderRoutes(
      [{ path: '/search-apps/:searchAppId', element: <SearchPage streamer={streamer} /> }],
      '/search-apps/s1',
    );

    await userEvent.type(await screen.findByRole('textbox', { name: 'Search' }), 'leave');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    await userEvent.click(await screen.findByRole('checkbox', { name: /Sickness\.pdf/ }));
    await waitFor(() => {
      expect(asked).toHaveLength(2);
    });
    expect(asked[1]).toEqual({ query: 'leave', documents: ['d2'], page: 1 });

    const results = await screen.findByRole('region', { name: 'Results' });
    await userEvent.click(
      defined(within(results).getByText('Annual', { selector: 'mark' }).closest('button'), 'result button'),
    );
    const preview = screen.getByRole('region', { name: 'Preview' });
    expect(within(preview).getByText('Annual', { selector: 'mark' })).toBeInTheDocument();
    expect(within(preview).getByText('Pages 3')).toBeInTheDocument();
    expect(within(preview).getByRole('link', { name: "Open the document's chunks" })).toHaveAttribute(
      'href',
      '/datasets/ds1/documents/d1/chunks',
    );
    await userEvent.click(within(preview).getByRole('button', { name: 'Close the preview' }));
    expect(screen.queryByRole('region', { name: 'Preview' })).not.toBeInTheDocument();

    await userEvent.click(await screen.findByRole('button', { name: 'sick leave' }));
    await waitFor(() => {
      expect(asked.at(-1)).toEqual({ query: 'sick leave', documents: [], page: 1 });
    });
  });

  it('says which section failed, and when nothing matches', async () => {
    signedIn();
    answer('get', '/api/v1/search-apps/s1', app());
    const streamer: SearchStreamer = async function* stream() {
      await Promise.resolve();
      yield event('results', { documents: [], allDocuments: [], total: 0, page: 1 });
      yield event('section.failed', { section: 'summary', code: 'x' });
      yield event('done', {});
    };
    renderRoutes(
      [{ path: '/search-apps/:searchAppId', element: <SearchPage streamer={streamer} /> }],
      '/search-apps/s1',
    );

    await userEvent.type(await screen.findByRole('textbox', { name: 'Search' }), 'nothing');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('The summary could not be written.');
    expect(screen.getByText('Nothing matches.')).toBeInTheDocument();
  });
});

describe('SearchAppListPageTests', () => {
  it('lists the apps, creates one with its datasets, retrieval and features, and deletes one after asking', async () => {
    signedIn();
    answer('get', '/api/v1/search-apps', [app()]);
    const created = answer('post', '/api/v1/search-apps', app());
    const deleted = answer('delete', '/api/v1/search-apps/s1', null, 204);
    renderRoutes([{ path: '/search-apps', element: <SearchAppListPage /> }], '/search-apps');

    const table = await screen.findByRole('table', { name: 'Search apps' });
    expect(within(table).getByRole('link', { name: 'Handbook' })).toHaveAttribute('href', '/search-apps/s1');
    expect(within(table).getByText('AI summary with citations, Related searches, Mind map')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'New search app' }));
    await userEvent.type(screen.getByRole('textbox', { name: /^Name/ }), 'Policies');
    await userEvent.type(screen.getByRole('textbox', { name: /^Datasets/ }), 'ds1\nds2');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Related searches' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Chat model/ }), 'gpt@main@openai');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(created).toHaveLength(1);
    });
    expect(await created[0]?.json()).toMatchObject({
      name: 'Policies',
      datasets: ['ds1', 'ds2'],
      chatModel: 'gpt@main@openai',
      features: { summary: false, related: true, mindMap: false },
      retrieval: { topN: 8, similarityThreshold: 0.2 },
      sharingScope: 'private',
    });

    await userEvent.click(await screen.findByRole('button', { name: 'Delete Handbook' }));
    const dialog = await findDialog();
    await userEvent.click(dialog.button('Delete'));
    await waitFor(() => {
      expect(deleted).toHaveLength(1);
    });
  });
});

describe('PublicSearchPageTests', () => {
  it('opens the app the token names, and says so when it is not open', async () => {
    answer('get', '/api/v1/public/search-apps/s1', {
      id: 's1',
      name: 'Handbook',
      description: null,
      features: { summary: false, related: false, mindMap: false },
    });
    answer('get', '/api/v1/public/search-apps/gone', { title: 'Not found', status: 404 }, 404);
    const { streamer } = scripted([event('done', {})]);

    renderRoutes(
      [{ path: '/public/search-apps/:searchAppId', element: <PublicSearchPage streamer={streamer} /> }],
      '/public/search-apps/s1?token=t',
    );
    expect(await screen.findByRole('heading', { name: 'Handbook' })).toBeInTheDocument();

    renderRoutes(
      [{ path: '/public/search-apps/:searchAppId', element: <PublicSearchPage /> }],
      '/public/search-apps/gone?token=t',
    );
    expect(await screen.findByText('This search is not open, or its link has expired.')).toBeInTheDocument();
  });
});

describe('SearchStateTests', () => {
  it('builds the search from its events, and parts a highlight', () => {
    let state = applySearchEvent(emptySearch, results);
    state = applySearchEvent(state, event('summary.delta', { text: 'a ' }));
    state = applySearchEvent(state, event('summary.delta', { text: 'b' }));
    state = applySearchEvent(state, event('unknown', {}));
    state = applySearchEvent(state, event('done', {}));

    expect(state.documents).toHaveLength(2);
    expect(state.summary).toBe('a b');
    expect(state.status).toBe('done');
    expect(highlightParts('<em>a&amp;b</em> &lt;c&gt;')).toEqual([
      { text: 'a&b', match: true },
      { text: ' <c>', match: false },
    ]);
    expect(requestOf(draftOf(app()), app()).datasets).toEqual(['ds1']);
    expect(draftOf().features).toEqual({ summary: false, related: false, mindMap: false });
  });
});
