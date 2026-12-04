import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { answer, signedIn } from '@/test/api';
import { defined } from '@/test/canvas';
import { renderRoutes } from '@/test/render';

import { DataSourceCatalogPage, DataSourceDetailPage } from './DataSourcePages';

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

const run = {
  id: 'run-1',
  link: 'link-1',
  kind: 'sync',
  status: 'failed',
  counters: { added: 3, updated: 1, removed: 0, skipped: 8, failed: 1 },
  startedAt: '2026-12-04T10:00:00Z',
  finishedAt: '2026-12-04T10:01:00Z',
  error: 'The source refused the credential.',
};

const pruneRequested = { link: 'link-1', kind: 'prune', queued: true };
const syncRequested = { link: 'link-1', kind: 'sync', queued: true };

function detail(overrides: { source?: object; links?: object[]; runs?: object[] } = {}) {
  signedIn();
  answer('get', '/api/v1/data-sources/src-1', { ...source, ...overrides.source });
  answer('get', '/api/v1/data-sources/src-1/links', overrides.links ?? [sampleLink]);
  answer('get', '/api/v1/data-sources/src-1/runs', overrides.runs ?? [run]);
  answer('get', '/api/v1/datasets', { items: [{ id: 'ds-1', name: 'Policies' }] });
  renderRoutes([{ path: '/data-sources/:dataSourceId', element: <DataSourceDetailPage /> }], '/data-sources/src-1');
}

/** DataSourceDetailPageTests (WP-8.5): a data source's page. */
describe('DataSourceDetailPage', () => {
  it('shows who the source is signed in as, and when it needs signing in again', async () => {
    detail();
    expect(await screen.findByText('Signed in with OAuth as dana@contoso.example')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
  });

  it('asks to sign in again when the source refused it, and opens the consent page in a pop-up', async () => {
    detail({ source: { status: 'needs_authorization' } });
    const started = answer('post', '/api/v1/data-sources/src-1/oauth/start', {
      authorizationUrl: 'https://login.example/authorize?state=x',
    });
    const open = vi.spyOn(window, 'open').mockReturnValue(null);

    expect(await screen.findByText('Needs sign-in')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('sign in again');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in with OAuth' }));

    await waitFor(() => {
      expect(open).toHaveBeenCalledWith(
        'https://login.example/authorize?state=x',
        'prismrag-sign-in',
        expect.any(String),
      );
    });
    expect(await defined(started[0]).json()).toEqual({ returnUrl: '/data-sources/src-1' });
    open.mockRestore();
  });

  it("shows the sync log with each run's counters and error", async () => {
    detail();
    const log = await screen.findByRole('table', { name: 'Sync log' });
    const rows = within(log).getAllByRole('row');
    expect(rows).toHaveLength(2);
    expect(rows[1]).toHaveTextContent('Sync');
    expect(rows[1]).toHaveTextContent('3 added, 1 updated, 0 removed, 8 skipped, 1 failed');
    expect(rows[1]).toHaveTextContent('The source refused the credential.');
  });

  it('confirms a prune that waits, through a dialog', async () => {
    detail({ links: [{ ...sampleLink, status: 'awaiting_confirmation' }] });
    const confirmed = answer('post', '/api/v1/data-sources/src-1/links/link-1\\:confirm-prune', pruneRequested, 202);

    const item = await screen.findByRole('listitem', { name: 'Policies' });
    expect(within(item).getByText('Prune waits for confirmation')).toBeInTheDocument();
    await userEvent.click(within(item).getByRole('button', { name: 'Confirm the prune' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('more than 30 %');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Confirm the prune' }));

    await waitFor(() => {
      expect(confirmed).toHaveLength(1);
    });
  });

  it('asks for a sync, and links a dataset with a schedule', async () => {
    detail({ links: [sampleLink] });
    const synced = answer('post', '/api/v1/data-sources/src-1/links/link-1\\:sync', syncRequested, 202);
    const linked = answer('post', '/api/v1/data-sources/src-1/links', sampleLink, 201);

    const item = await screen.findByRole('listitem', { name: 'Policies' });
    await userEvent.click(within(item).getByRole('button', { name: 'Sync now' }));
    await waitFor(() => {
      expect(synced).toHaveLength(1);
    });

    const group = screen.getByRole('group', { name: 'Link a dataset' });
    await userEvent.click(within(group).getByRole('combobox', { name: 'Dataset' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Policies' }));
    const scheduleField = within(group).getByRole('textbox', { name: 'Schedule' });
    await userEvent.clear(scheduleField);
    await userEvent.type(scheduleField, '2h');
    await userEvent.click(within(group).getByRole('button', { name: 'Link' }));
    await waitFor(() => {
      expect(linked).toHaveLength(1);
    });
    expect(await defined(linked[0]).json()).toEqual({ dataset: 'ds-1', schedule: '2h', autoParse: true });
  });

  it('reports a test that failed with its problems', async () => {
    detail();
    answer('post', '/api/v1/data-sources/src-1\\:test', {
      valid: false,
      problems: ['The source refused the credential: 401'],
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Test' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The source refused the credential: 401');
  });
});

/** The catalogue (WP-8.5): the connectors' forms drawn from their schemas, tested before a source is created. */
describe('DataSourceCatalogPage', () => {
  it("draws the connector's settings form, tests the settings, then creates the source", async () => {
    signedIn();
    answer('get', '/api/v1/data-sources', []);
    answer('get', '/api/v1/connectors', [
      {
        id: 'rss',
        displayName: 'RSS or Atom feed',
        authMethods: ['none'],
        capabilities: [],
        configSchema: {
          type: 'object',
          required: ['url'],
          properties: { url: { type: 'string', title: 'Feed address' } },
        },
      },
    ]);
    const tested = answer('post', '/api/v1/data-sources\\:test', { valid: true, problems: [] });
    const created = answer('post', '/api/v1/data-sources', { ...source, id: 'src-2', connectorId: 'rss' }, 201);
    renderRoutes([
      { path: '/', element: <DataSourceCatalogPage /> },
      { path: '/data-sources/:dataSourceId', element: <p>Created page</p> },
    ]);

    expect(await screen.findByText('The workspace has no data source yet.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('combobox', { name: 'Connector' }));
    await userEvent.click(await screen.findByRole('option', { name: 'RSS or Atom feed' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Name/ }), 'News');
    await userEvent.type(screen.getByRole('textbox', { name: /Feed address/ }), 'https://news.example/feed.xml');
    expect(screen.getByRole('button', { name: 'Create' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Test' }));
    expect(await screen.findByRole('status')).toHaveTextContent('The source answered with these settings.');
    expect(await defined(tested[0]).json()).toEqual({
      name: 'News',
      connectorId: 'rss',
      settings: { url: 'https://news.example/feed.xml' },
    });

    await userEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByText('Created page')).toBeInTheDocument();
    expect(created).toHaveLength(1);
  });
});
