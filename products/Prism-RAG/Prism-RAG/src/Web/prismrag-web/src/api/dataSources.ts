import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Connector = Schemas['ConnectorDto'];
export type DataSource = Schemas['DataSourceDto'];
export type DataSourceRequest = Schemas['DataSourceRequest'];
export type DataSourceTest = Schemas['DataSourceTestResponse'];
export type Link = Schemas['LinkDto'];
export type LinkRequest = Schemas['LinkRequest'];
export type SyncRun = Schemas['SyncRunDto'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the data sources' server state, by the workspace they belong to. */
export const dataSourceKeys = {
  all: (workspace: string | undefined) => ['data-sources', workspace ?? 'personal'] as const,
  connectors: (workspace: string | undefined) => ['connectors', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, id: string) => ['data-sources', workspace ?? 'personal', id] as const,
  links: (workspace: string | undefined, id: string) => ['data-sources', workspace ?? 'personal', id, 'links'] as const,
  runs: (workspace: string | undefined, id: string) => ['data-sources', workspace ?? 'personal', id, 'runs'] as const,
  ofDataset: (workspace: string | undefined, dataset: string) =>
    ['data-sources', workspace ?? 'personal', 'dataset', dataset] as const,
};

/** The connectors the plugins bring, with their settings schemas (FR-CON-001). */
export function useConnectors() {
  const workspace = useWorkspace();
  return useApiQuery<Connector[]>(
    dataSourceKeys.connectors(workspace),
    async () => (await api.GET('/api/v1/connectors')).data ?? [],
  );
}

export function useDataSources() {
  const workspace = useWorkspace();
  return useApiQuery<DataSource[]>(
    dataSourceKeys.all(workspace),
    async () => (await api.GET('/api/v1/data-sources')).data ?? [],
  );
}

export function useDataSource(id: string) {
  const workspace = useWorkspace();
  return useApiQuery<DataSource | undefined>(
    dataSourceKeys.one(workspace, id),
    async () => (await api.GET('/api/v1/data-sources/{dataSourceId}', { params: { path: { dataSourceId: id } } })).data,
  );
}

export function useLinks(id: string) {
  const workspace = useWorkspace();
  return useApiQuery<Link[]>(
    dataSourceKeys.links(workspace, id),
    async () =>
      (await api.GET('/api/v1/data-sources/{dataSourceId}/links', { params: { path: { dataSourceId: id } } })).data ??
      [],
  );
}

/** The sync log of a data source (FR-CON-007): the runs of its links, newest first. */
export function useSyncRuns(id: string) {
  const workspace = useWorkspace();
  return useApiQuery<SyncRun[]>(
    dataSourceKeys.runs(workspace, id),
    async () =>
      (await api.GET('/api/v1/data-sources/{dataSourceId}/runs', { params: { path: { dataSourceId: id } } })).data ??
      [],
  );
}

/** The links of a dataset, with their sources' names (FR-DS-015). */
export function useDatasetLinks(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<Link[]>(
    dataSourceKeys.ofDataset(workspace, dataset),
    async () =>
      (await api.GET('/api/v1/datasets/{datasetId}/data-sources', { params: { path: { datasetId: dataset } } })).data ??
      [],
  );
}

const source = (id: string) => ({ params: { path: { dataSourceId: id } } });
const link = (id: string, linkId: string) => ({ params: { path: { dataSourceId: id, linkId } } });

/** The actions of a link: a sync, a resumed sync, a rebuild, a prune, and the confirmation of a large prune. */
export type LinkAction = 'sync' | 'resume' | 'rebuild' | 'prune' | 'confirm-prune';

export const dataSourceCommands = {
  create: async (request: DataSourceRequest) => (await api.POST('/api/v1/data-sources', { body: request })).data,
  update: async (id: string, request: DataSourceRequest) =>
    (await api.PUT('/api/v1/data-sources/{dataSourceId}', { ...source(id), body: request })).data,
  remove: async (id: string) => {
    await api.DELETE('/api/v1/data-sources/{dataSourceId}', source(id));
  },
  test: async (id: string): Promise<DataSourceTest | undefined> =>
    (await api.POST('/api/v1/data-sources/{dataSourceId}:test', source(id))).data,
  testDraft: async (request: DataSourceRequest): Promise<DataSourceTest | undefined> =>
    (await api.POST('/api/v1/data-sources:test', { body: request })).data,
  pause: async (id: string, paused: boolean) =>
    (paused
      ? await api.POST('/api/v1/data-sources/{dataSourceId}:pause', source(id))
      : await api.POST('/api/v1/data-sources/{dataSourceId}:resume', source(id))
    ).data,
  /** The consent page of an OAuth source; the browser comes back to the path given. */
  startSignIn: async (id: string, returnUrl: string) =>
    (await api.POST('/api/v1/data-sources/{dataSourceId}/oauth/start', { ...source(id), body: { returnUrl } })).data
      ?.authorizationUrl,
  createLink: async (id: string, request: LinkRequest) =>
    (await api.POST('/api/v1/data-sources/{dataSourceId}/links', { ...source(id), body: request })).data,
  removeLink: async (id: string, linkId: string) => {
    await api.DELETE('/api/v1/data-sources/{dataSourceId}/links/{linkId}', link(id, linkId));
  },
  act: async (id: string, linkId: string, action: LinkAction) => {
    switch (action) {
      case 'sync':
        await api.POST('/api/v1/data-sources/{dataSourceId}/links/{linkId}:sync', link(id, linkId));
        break;
      case 'resume':
        await api.POST('/api/v1/data-sources/{dataSourceId}/links/{linkId}:resume', link(id, linkId));
        break;
      case 'rebuild':
        await api.POST('/api/v1/data-sources/{dataSourceId}/links/{linkId}:rebuild', link(id, linkId));
        break;
      case 'prune':
        await api.POST('/api/v1/data-sources/{dataSourceId}/links/{linkId}:prune', link(id, linkId));
        break;
      case 'confirm-prune':
        await api.POST('/api/v1/data-sources/{dataSourceId}/links/{linkId}:confirm-prune', link(id, linkId));
        break;
    }
  },
  linkDataset: async (dataset: string, dataSource: string, schedule: string | undefined) =>
    (
      await api.POST('/api/v1/datasets/{datasetId}/data-sources', {
        params: { path: { datasetId: dataset } },
        body: { dataSource, ...(schedule ? { schedule } : {}) },
      })
    ).data,
};
