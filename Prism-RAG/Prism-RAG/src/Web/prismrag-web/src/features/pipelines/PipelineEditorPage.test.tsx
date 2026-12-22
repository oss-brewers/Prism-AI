import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type * as Flow from '@xyflow/react';
import { beforeAll, describe, expect, it, vi } from 'vitest';

import { pipelineTypes, tokenPipeline } from '@/canvas/canvasFixtures';
import { answer, problem, signedIn } from '@/test/api';
import { defined, stubLayoutForTheGraphLibrary } from '@/test/canvas';
import { findDialog, renderRoutes } from '@/test/render';

import { PipelineEditorPage } from './PipelineEditorPage';

// jsdom lays nothing out, so the minimap's scale is not a number and it renders without end.
vi.mock('@xyflow/react', async (importOriginal) => ({
  ...(await importOriginal<typeof Flow>()),
  MiniMap: () => null,
}));

beforeAll(() => {
  stubLayoutForTheGraphLibrary();
});

const pipeline = {
  id: 'pl_1',
  kind: 'custom',
  name: 'Handbooks',
  description: null,
  sharingScope: 'workspace',
  ownerUserId: 'usr_01',
  latestVersion: 1,
  createdAt: '2026-12-02T09:00:00Z',
  updatedAt: '2026-12-02T09:00:00Z',
};

/** The canvas of a custom ingestion pipeline. */
describe('PipelineEditorPage', () => {
  it('loads the pipeline with its palette and test panel, and restores a version by saving its canvas', async () => {
    signedIn();
    answer('get', '/api/v1/pipelines/pl_1', pipeline);
    answer('get', '/api/v1/catalog/nodes', pipelineTypes);
    answer('get', '/api/v1/pipelines/pl_1/draft', {
      canvas: tokenPipeline,
      hash: 'p1',
      checklist: { items: [], hasErrors: false },
    });
    answer('get', '/api/v1/pipelines/pl_1/versions', [
      {
        id: '00000000-0000-0000-0000-000000000001',
        pipelineId: 'pl_1',
        number: 1,
        notes: null,
        definitionHash: 'p0',
        publishedBy: 'usr_01',
        publishedAt: '2026-12-01T09:00:00Z',
      },
    ]);
    answer('get', '/api/v1/pipelines/pl_1/versions/1', { version: {}, canvas: tokenPipeline });
    const saved = answer('put', '/api/v1/pipelines/pl_1/draft', {
      canvas: tokenPipeline,
      hash: 'p0',
      checklist: { items: [], hasErrors: false },
    });
    renderRoutes([{ path: '/pipelines/:pipelineId', element: <PipelineEditorPage /> }], '/pipelines/pl_1');

    expect(await screen.findByRole('heading', { name: 'Handbooks', level: 1 })).toBeInTheDocument();
    const palette = screen.getByRole('region', { name: 'Add a node' });
    expect(
      within(palette)
        .getAllByRole('button')
        .map((button) => button.textContent),
    ).toEqual(['Transformer']);
    await userEvent.click(screen.getByRole('tab', { name: 'Test' }));
    expect(screen.getByRole('region', { name: 'Test run' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('tab', { name: 'Versions' }));
    const first = defined((await screen.findByText('Version 1')).closest('li'));
    await userEvent.click(within(first).getByRole('button', { name: 'Restore' }));
    const { button } = await findDialog();
    await userEvent.click(button('Restore'));
    await waitFor(
      () => {
        expect(saved).toHaveLength(1);
      },
      { timeout: 5000 },
    );
  });

  it('says so when the pipeline cannot be read', async () => {
    signedIn();
    answer('get', '/api/v1/pipelines/pl_9', () => problem(404, 'pipelines.not_found', 'There is no pipeline.'));
    renderRoutes([{ path: '/pipelines/:pipelineId', element: <PipelineEditorPage /> }], '/pipelines/pl_9');

    expect(await screen.findByText('There is no such canvas, or you cannot see it.')).toBeInTheDocument();
  });
});
