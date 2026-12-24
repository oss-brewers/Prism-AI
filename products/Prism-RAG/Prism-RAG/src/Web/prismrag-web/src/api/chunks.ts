import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { datasetKeys } from './datasets';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type ChunkView = Schemas['ChunkView'];
export type ParsedDocumentView = Schemas['ParsedDocumentView'];
export type ParsedBlock = Schemas['ParsedBlockView'];
export type ManualEdits = Schemas['ManualEditSummary'];
export type MetadataSummary = Schemas['MetadataSummary'];
export type MetadataField = Schemas['MetadataFieldSummary'];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the chunk editor's and the metadata page's server state. */
export const chunkKeys = {
  list: (workspace: string | undefined, dataset: string, document: string, available: boolean | undefined) =>
    [
      ...datasetKeys.documents(workspace, dataset),
      document,
      'chunks',
      'viewer',
      available === undefined ? 'all' : String(available),
    ] as const,
  edits: (workspace: string | undefined, dataset: string, document: string) =>
    [...datasetKeys.documents(workspace, dataset), document, 'edits'] as const,
  datasetEdits: (workspace: string | undefined, dataset: string) =>
    [...datasetKeys.one(workspace, dataset), 'edits'] as const,
  parsed: (workspace: string | undefined, dataset: string, document: string) =>
    [...datasetKeys.documents(workspace, dataset), document, 'parsed'] as const,
  metadata: (workspace: string | undefined, dataset: string) =>
    [...datasetKeys.one(workspace, dataset), 'metadata'] as const,
};

/** Every chunk of a document in reading order, of those retrieval uses or does not when asked (FR-CHK-001). */
export function useAllChunks(dataset: string, document: string, available: boolean | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<ChunkView[]>(chunkKeys.list(workspace, dataset, document, available), async () => {
    const all: ChunkView[] = [];
    let cursor: string | undefined;
    do {
      const { data } = await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/chunks', {
        params: {
          path: { datasetId: dataset, documentId: document },
          query: { limit: 200, ...(cursor ? { cursor } : {}), ...(available === undefined ? {} : { available }) },
        },
      });
      all.push(...(data?.items ?? []));
      cursor = data?.nextCursor ?? undefined;
    } while (cursor && all.length < 5000);
    return all;
  });
}

/** The manual changes to a document's chunks, which a re-parse drops (FR-CHK-006). */
export function useManualEdits(dataset: string, document: string) {
  const workspace = useWorkspace();
  return useApiQuery<ManualEdits | undefined>(
    chunkKeys.edits(workspace, dataset, document),
    async () =>
      (
        await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/edits', {
          params: { path: { datasetId: dataset, documentId: document } },
        })
      ).data,
  );
}

/** The manual changes to the chunks of every document of a dataset (FR-DS-007). */
export function useDatasetEdits(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<ManualEdits | undefined>(
    chunkKeys.datasetEdits(workspace, dataset),
    async () =>
      (await api.GET('/api/v1/datasets/{datasetId}/edits', { params: { path: { datasetId: dataset } } })).data,
  );
}

/** The parsed output of a document's active generation (FR-CHK-007). */
export function useParsedDocument(dataset: string, document: string, enabled: boolean) {
  const workspace = useWorkspace();
  return useApiQuery<ParsedDocumentView | undefined>(
    chunkKeys.parsed(workspace, dataset, document),
    async () =>
      (
        await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/parsed', {
          params: { path: { datasetId: dataset, documentId: document } },
        })
      ).data,
    enabled,
  );
}

function useChunkInvalidation(dataset: string, document: string) {
  const workspace = useWorkspace();
  return [datasetKeys.documents(workspace, dataset), chunkKeys.edits(workspace, dataset, document)] as const;
}

/** Changes a chunk's text, keywords, questions, tags or availability (FR-CHK-003, 005). */
export function useUpdateChunk(dataset: string, document: string) {
  return useApiMutation(
    async ({ chunk, change }: { chunk: string; change: Schemas['UpdateChunkRequest'] }) =>
      (
        await api.PATCH('/api/v1/datasets/{datasetId}/documents/{documentId}/chunks/{chunkId}', {
          params: { path: { datasetId: dataset, documentId: document, chunkId: chunk } },
          body: change,
        })
      ).data,
    useChunkInvalidation(dataset, document),
  );
}

/** Adds a chunk by hand (FR-CHK-004). */
export function useAddChunk(dataset: string, document: string) {
  return useApiMutation(
    async (request: Schemas['AddChunkRequest']) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/documents/{documentId}/chunks', {
          params: { path: { datasetId: dataset, documentId: document } },
          body: request,
        })
      ).data,
    useChunkInvalidation(dataset, document),
  );
}

/** Deletes, enables or disables chunks (FR-CHK-004, 005). */
export function useChunkBatch(dataset: string, document: string) {
  return useApiMutation(
    async ({ action, chunkIds }: { action: 'enable' | 'disable' | 'delete'; chunkIds: string[] }) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/documents/{documentId}/chunks:batch', {
          params: { path: { datasetId: dataset, documentId: document } },
          body: { action, chunkIds },
        })
      ).data,
    useChunkInvalidation(dataset, document),
  );
}

/** The metadata fields of a dataset with their counts (FR-DS-011). */
export function useMetadata(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<MetadataSummary | undefined>(
    chunkKeys.metadata(workspace, dataset),
    async () =>
      (await api.GET('/api/v1/datasets/{datasetId}/metadata', { params: { path: { datasetId: dataset } } })).data,
  );
}

/** Sets or removes metadata of documents (FR-DS-011). */
export function useUpdateMetadata(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: Schemas['MetadataUpdateRequest']) =>
      (
        await api.PATCH('/api/v1/datasets/{datasetId}/metadata', {
          params: { path: { datasetId: dataset } },
          body: request,
        })
      ).data,
    [chunkKeys.metadata(workspace, dataset), datasetKeys.documents(workspace, dataset)],
  );
}

/** Adds, changes or deletes a metadata field (FR-DS-011, 012). */
export function useMetadataField(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (
      change:
        | { kind: 'add'; field: Schemas['MetadataFieldDefinition'] }
        | { kind: 'update'; name: string; update: Schemas['MetadataFieldUpdate'] }
        | { kind: 'delete'; name: string },
    ) => {
      const path = { datasetId: dataset };
      switch (change.kind) {
        case 'add':
          return (
            await api.POST('/api/v1/datasets/{datasetId}/metadata/fields', { params: { path }, body: change.field })
          ).data;
        case 'update':
          return (
            await api.PATCH('/api/v1/datasets/{datasetId}/metadata/fields/{name}', {
              params: { path: { ...path, name: change.name } },
              body: change.update,
            })
          ).data;
        default:
          await api.DELETE('/api/v1/datasets/{datasetId}/metadata/fields/{name}', {
            params: { path: { ...path, name: change.name } },
          });
          return undefined;
      }
    },
    [chunkKeys.metadata(workspace, dataset), datasetKeys.one(workspace, dataset)],
  );
}
