import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { renderRoutes } from '@/test/render';

import { DatasetDataSourcesSection } from './DatasetDataSourcesSection';

const source = {
  id: 'src-1',
  name: 'Handbook',
  connectorId: 'sharepoint',
  settings: { site: 'contoso.sharepoint.com:/sites/Team' },
  status: 'active',
  authMethod: 'oauth',
  hasCredential: true,
  account: 'dana@contoso.example',
  credentialExpiresAt: '2026-12-04T11:00:00Z',
  createdAt: '2026-12-04T09:00:00Z',
  updatedAt: '2026-12-04T09:00:00Z',
};

const sampleLink = {
  id: 'link-1',
  dataSource: 'src-1',
  dataset: 'ds-1',
  schedule: '30m',
  pruneSchedule: '1d',
  autoParse: true,
  allowLargeDeletions: false,
  status: 'active',
  createdAt: '2026-12-04T09:00:00Z',
  items: 12,
  timeZone: null,
  nextSyncAt: '2026-12-04T10:30:00Z',
  lastSyncAt: '2026-12-04T10:00:00Z',
  scope: null,
  dataSourceName: 'Handbook',
};

/** The dataset's side (WP-8.5): its data sources listed, and an existing source linked to it. */
describe('DatasetDataSourcesSection', () => {
  it('lists the sources linked to the dataset and links another', async () => {
    signedIn();
    answer('get', '/api/v1/datasets/ds-1/data-sources', [sampleLink]);
    answer('get', '/api/v1/data-sources', [source]);
    const linked = answer('post', '/api/v1/datasets/ds-1/data-sources', sampleLink, 201);
    renderRoutes([{ path: '/', element: <DatasetDataSourcesSection datasetId="ds-1" /> }]);

    expect(await screen.findByRole('link', { name: 'Handbook' })).toHaveAttribute('href', '/data-sources/src-1');
    await userEvent.click(screen.getByRole('combobox', { name: 'Data source' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Handbook' }));
    await userEvent.click(screen.getByRole('button', { name: 'Link' }));
    await waitFor(() => {
      expect(linked).toHaveLength(1);
    });
    expect(await defined(linked[0]).json()).toEqual({ dataSource: 'src-1' });
  });
});
