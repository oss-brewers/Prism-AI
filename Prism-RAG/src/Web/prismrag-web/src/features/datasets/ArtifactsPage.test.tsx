import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';

import { useSessionStore } from '@/api/client';
import type { Artifact } from '@/api/compilation';
import { findAccessibilityViolations } from '@/test/a11y';
import { answer, HttpResponse, signedIn } from '@/test/api';
import { renderRoutes } from '@/test/render';

import { ArtifactsPage, treeOf } from './ArtifactsPage';

function artifact(change: Partial<Artifact> = {}): Artifact {
  return {
    id: 'a1',
    kind: 'wiki',
    key: 'wiki/warranty',
    title: 'Warranty',
    document: 'doc1',
    summary: null,
    manual: false,
    updatedAt: '2026-12-03T09:00:00Z',
    updatedReason: 'changed',
    parent: null,
    ...change,
  };
}

function page(items: Artifact[]) {
  return { items, nextCursor: null, total: null };
}

function artifactAnswers() {
  signedIn();
  answer('get', '/api/v1/datasets/ds1/compilation/status', {
    dataset: 'ds1',
    kinds: [
      { kind: 'page_index', state: 'idle', backlog: 0, lastSuccessAt: '2026-12-03T09:00:00Z', lastError: null },
      { kind: 'wiki', state: 'failed', backlog: 0, lastSuccessAt: null, lastError: 'The model timed out.' },
    ],
  });
  answer('get', '/api/v1/datasets/ds1/artifacts', (request: Request) => {
    const kind = new URL(request.url).searchParams.get('kind');
    const items: Record<string, Artifact[]> = {
      wiki: [
        artifact(),
        artifact({ id: 'a2', key: 'wiki/parts', title: 'Parts', parent: 'wiki/warranty' }),
        artifact({ id: 'a3', key: 'wiki-blueprint', title: 'Wiki blueprint' }),
      ],
      page_index: [artifact({ id: 'p1', kind: 'page_index', key: 'section/', title: 'Document' })],
      graph: [artifact({ id: 'g1', kind: 'graph', key: 'entity/a', title: 'Acme' })],
      timeline: [
        artifact({ id: 't2', kind: 'timeline', key: 'event/2', title: '2021-03-12: The plant opened.' }),
        artifact({ id: 't1', kind: 'timeline', key: 'event/1', title: '2019: The site was bought.' }),
      ],
      mind_map: [artifact({ id: 'm1', kind: 'mind_map', key: 'mind_map', title: 'Energy' })],
    };
    return HttpResponse.json(page(items[kind ?? ''] ?? []));
  });
  answer('get', '/api/v1/datasets/ds1/artifacts/graph', {
    nodes: [
      { id: 'n1', name: 'Acme', type: 'organisation', description: 'A supplier.', sources: 1 },
      { id: 'n2', name: 'Globex', type: 'organisation', description: 'A buyer.', sources: 1 },
    ],
    edges: [{ from: 'n1', to: 'n2', relation: 'supplies', weight: 2 }],
  });
  answer('get', '/api/v1/datasets/ds1/artifacts/a1', {
    artifact: artifact(),
    body: 'The warranty lasts two years [1].',
    fields: {},
    sources: ['c1'],
  });
  answer('get', '/api/v1/datasets/ds1/artifacts/m1', {
    artifact: artifact({ id: 'm1', kind: 'mind_map', key: 'mind_map', title: 'Energy' }),
    body: JSON.stringify({
      label: 'Energy',
      children: [{ label: 'Solar', children: [{ label: 'Panels' }] }, { label: 'Wind' }],
    }),
    fields: {},
    sources: ['c1'],
  });
}

function renderPage() {
  return renderRoutes(
    [{ path: '/datasets/:datasetId/artifacts', element: <ArtifactsPage /> }],
    '/datasets/ds1/artifacts',
  );
}

beforeEach(() => {
  useSessionStore.getState().setWorkspace(undefined);
  useSessionStore.getState().setAntiforgery(undefined);
});

describe('ArtifactsPageTests', () => {
  it('shows the status of each kind, regenerates one or all, and is accessible', async () => {
    artifactAnswers();
    const regenerations = answer('post', '/api/v1/datasets/ds1/artifacts:regenerate', { enqueued: 1 });
    const { container } = renderPage();

    const status = await screen.findByRole('table', { name: 'Compilation status' });
    expect(within(status).getByText('Up to date')).toBeInTheDocument();
    expect(within(status).getByText('Failed — The model timed out.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Regenerate Wiki' }));
    await screen.findByText('The compilation was queued.');
    await userEvent.click(screen.getByRole('button', { name: 'Regenerate all' }));

    await waitFor(() => {
      expect(regenerations).toHaveLength(2);
    });
    expect(await regenerations[0]?.json()).toEqual({ kind: 'wiki' });
    expect(await regenerations[1]?.json()).toEqual({ kind: null });
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });

  it('reads a wiki page from its tree, and saves an edit of it', async () => {
    artifactAnswers();
    const edits = answer('put', '/api/v1/datasets/ds1/artifacts/a1', {
      artifact: artifact({ manual: true }),
      body: 'Edited.',
      fields: {},
      sources: [],
    });
    renderPage();

    const tree = await screen.findByRole('tree', { name: 'Wiki' });
    expect(within(tree).queryByText('Wiki blueprint')).not.toBeInTheDocument();
    await userEvent.click(within(tree).getByText('Warranty'));
    expect(await screen.findByText('The warranty lasts two years [1].')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Edit' }));
    const text = screen.getByRole('textbox', { name: 'Text' });
    await userEvent.clear(text);
    await userEvent.type(text, 'Edited.');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(edits).toHaveLength(1);
    });
    expect(await edits[0]?.json()).toEqual({ title: null, body: 'Edited.' });
  });

  it('renders the graph, the timeline in order and the mind map from their fixtures', async () => {
    artifactAnswers();
    renderPage();

    await userEvent.click(await screen.findByRole('tab', { name: 'Graph' }));
    const relations = await screen.findByRole('table', { name: 'Relations' });
    expect(within(relations).getByText('supplies')).toBeInTheDocument();
    expect(within(relations).getByText('Globex')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
    const events = await screen.findByRole('list', { name: 'Timeline' });
    expect(
      within(events)
        .getAllByRole('listitem')
        .map((item) => item.textContent),
    ).toEqual(['2019: The site was bought.', '2021-03-12: The plant opened.']);

    await userEvent.click(screen.getByRole('tab', { name: 'Mind map' }));
    const map = await screen.findByRole('tree', { name: 'Mind map' });
    expect(within(map).getByText('Energy')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('tab', { name: 'Skills' }));
    expect(await screen.findByText('No artifacts of this kind.')).toBeInTheDocument();
  });

  it('builds a tree by parent keys, an orphan at the top', () => {
    const tree = treeOf([
      artifact({ id: '1', key: 'r' }),
      artifact({ id: '2', key: 'c', parent: 'r' }),
      artifact({ id: '3', key: 'o', parent: 'missing' }),
    ]);

    expect(tree.map((node) => node.artifact.key)).toEqual(['r', 'o']);
    expect(tree[0]?.children.map((node) => node.artifact.key)).toEqual(['c']);
  });
});
