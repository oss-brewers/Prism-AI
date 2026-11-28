import { streamEvents, type components } from '@prismrag/client';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';

import { api, refreshAntiforgery, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Dataset = Schemas['DatasetDto'];
export type DatasetDocument = Schemas['DocumentDto'];
export type IngestionRun = Schemas['IngestionRunDto'];
export type IngestionRunDetail = Schemas['IngestionRunDetailDto'];
export type Chunk = Schemas['ChunkView'];
export type CreateDatasetRequest = Schemas['CreateDatasetRequest'];
export type UpdateDatasetRequest = Schemas['UpdateDatasetRequest'];

/** The keys of the dataset pages' server state, by the workspace they act in. */
export const datasetKeys = {
  all: (workspace: string | undefined) => ['datasets', workspace ?? 'personal'] as const,
  one: (workspace: string | undefined, dataset: string) => ['datasets', workspace ?? 'personal', dataset] as const,
  documents: (workspace: string | undefined, dataset: string) =>
    ['datasets', workspace ?? 'personal', dataset, 'documents'] as const,
  runs: (workspace: string | undefined, dataset: string, status: string | undefined) =>
    ['datasets', workspace ?? 'personal', dataset, 'runs', status ?? 'all'] as const,
  run: (workspace: string | undefined, run: string) => ['ingestion-runs', workspace ?? 'personal', run] as const,
  chunks: (
    workspace: string | undefined,
    dataset: string,
    document: string,
    search: string,
    cursor: string | undefined,
  ) => ['datasets', workspace ?? 'personal', dataset, 'documents', document, 'chunks', search, cursor ?? ''] as const,
};

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** A number the API may send as a string (a 64-bit count). */
export function count(value: number | string | null | undefined): number {
  return typeof value === 'number' ? value : Number(value ?? 0);
}

/** The datasets of the workspace (FR-DS-001). */
export function useDatasets() {
  const workspace = useWorkspace();
  return useApiQuery<Dataset[]>(
    datasetKeys.all(workspace),
    async () => (await api.GET('/api/v1/datasets')).data?.items ?? [],
  );
}

/** A dataset, with the entity tag a change of it must carry. */
export function useDataset(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<{ dataset: Dataset; etag: string }>(datasetKeys.one(workspace, dataset), async () => {
    const { data, response } = await api.GET('/api/v1/datasets/{datasetId}', {
      params: { path: { datasetId: dataset } },
    });
    if (!data) {
      throw new Error('The dataset was not found.');
    }

    return { dataset: data, etag: response.headers.get('ETag') ?? '' };
  });
}

export function useCreateDataset() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: CreateDatasetRequest) => (await api.POST('/api/v1/datasets', { body: request })).data,
    [datasetKeys.all(workspace)],
  );
}

/** Changes a dataset; a change made from a version someone else changed meanwhile fails with 412. */
export function useUpdateDataset(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ change, etag }: { change: UpdateDatasetRequest; etag: string }) =>
      (
        await api.PATCH('/api/v1/datasets/{datasetId}', {
          params: { path: { datasetId: dataset } },
          headers: { 'If-Match': etag },
          body: change,
        })
      ).data,
    [datasetKeys.one(workspace, dataset), datasetKeys.all(workspace)],
  );
}

/** The documents of a dataset (FR-ING-001). */
export function useDocuments(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<DatasetDocument[]>(
    datasetKeys.documents(workspace, dataset),
    async () =>
      (
        await api.GET('/api/v1/datasets/{datasetId}/documents', {
          params: { path: { datasetId: dataset } },
        })
      ).data?.items ?? [],
  );
}

/** Parses documents (FR-ING-002). */
export function useParseDocuments(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (documentIds: string[]) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/documents:parse', {
          params: { path: { datasetId: dataset } },
          body: { documentIds },
        })
      ).data,
    [datasetKeys.documents(workspace, dataset)],
  );
}

/** Cancels the parsing of documents (FR-ING-004). */
export function useCancelIngestion(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (documentIds: string[]) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/documents:cancel', {
          params: { path: { datasetId: dataset } },
          body: { documentIds },
        })
      ).data,
    [datasetKeys.documents(workspace, dataset)],
  );
}

/** Enables, disables or deletes documents at once (FR-ING-007, 009). */
export function useDocumentBatch(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ action, documentIds }: { action: 'enable' | 'disable' | 'delete'; documentIds: string[] }) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/documents:batch', {
          params: { path: { datasetId: dataset } },
          body: { action, documentIds },
        })
      ).data,
    [datasetKeys.documents(workspace, dataset), datasetKeys.all(workspace)],
  );
}

/** The ingestion runs of a dataset, newest first, in a state when one is given (FR-ING-010). */
export function useIngestionRuns(dataset: string, status: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<IngestionRun[]>(
    datasetKeys.runs(workspace, dataset, status),
    async () =>
      (
        await api.GET('/api/v1/datasets/{datasetId}/ingestion-runs', {
          params: { path: { datasetId: dataset }, query: { limit: 100, ...(status ? { status } : {}) } },
        })
      ).data?.items ?? [],
  );
}

/** A run with its stages and messages. */
export function useIngestionRun(run: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<IngestionRunDetail | undefined>(
    datasetKeys.run(workspace, run ?? ''),
    async () => (await api.GET('/api/v1/ingestion-runs/{runId}', { params: { path: { runId: run ?? '' } } })).data,
    run !== undefined,
  );
}

/** A page of a document's chunks in reading order (FR-CHK-001). */
export function useChunks(dataset: string, document: string, search: string, cursor: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<{ items: Chunk[]; nextCursor: string | null }>(
    datasetKeys.chunks(workspace, dataset, document, search, cursor),
    async () => {
      const { data } = await api.GET('/api/v1/datasets/{datasetId}/documents/{documentId}/chunks', {
        params: {
          path: { datasetId: dataset, documentId: document },
          query: { limit: 25, ...(search ? { search } : {}), ...(cursor ? { cursor } : {}) },
        },
      });
      return { items: data?.items ?? [], nextCursor: data?.nextCursor ?? null };
    },
  );
}

/** How far the upload of one file has come. */
export interface UploadProgress {
  readonly name: string;
  readonly loaded: number;
  readonly total: number;
  readonly error?: string;
  readonly done?: boolean;
}

/** Files at least this large are sent as a resumable upload, in parts (design document 07, section 1.5). */
export const resumableThreshold = 16 * 1024 * 1024;

async function requestHeaders(): Promise<Headers> {
  const { workspace, antiforgery } = useSessionStore.getState();
  const token = antiforgery ?? (await refreshAntiforgery());
  const headers = new Headers();
  if (workspace) headers.set('X-Workspace-Id', workspace);
  if (token) headers.set('X-CSRF-TOKEN', token);
  return headers;
}

function messageOfError(thrown: unknown): string {
  return thrown instanceof Error ? thrown.message : String(thrown);
}

/** Sends one file as a multipart body; it is done or has failed when the request ends. */
async function sendOne(dataset: string, file: File, autoParse: boolean) {
  const body = new FormData();
  body.append('files', file, file.name);
  await api.POST('/api/v1/datasets/{datasetId}/documents', {
    params: { path: { datasetId: dataset }, query: { autoParse } },
    body: body as never,
    bodySerializer: (value: unknown) => value as FormData,
  });
}

/** Sends a large file in parts through a resumable upload session, reporting each part as it is stored. */
async function sendResumable(dataset: string, file: File, autoParse: boolean, report: (loaded: number) => void) {
  const created = await api.POST('/api/v1/datasets/{datasetId}/uploads', {
    params: { path: { datasetId: dataset } },
    body: { fileName: file.name, size: file.size },
  });
  const session = created.data;
  if (!session) {
    throw new Error('The upload could not be started.');
  }

  const partSize = count(session.maxPartBytes);
  for (let start = 0, number = 1; start < file.size; start += partSize, number += 1) {
    await api.PUT('/api/v1/datasets/{datasetId}/uploads/{uploadId}/parts/{number}', {
      params: { path: { datasetId: dataset, uploadId: session.id, number } },
      body: file.slice(start, start + partSize) as never,
      bodySerializer: (value: unknown) => value as Blob,
      headers: { 'Content-Type': 'application/octet-stream' },
    });
    report(Math.min(file.size, start + partSize));
  }

  const digest = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
  const sha256 = [...new Uint8Array(digest)].map((byte) => byte.toString(16).padStart(2, '0')).join('');
  await api.POST('/api/v1/datasets/{datasetId}/uploads/{uploadId}/complete', {
    params: { path: { datasetId: dataset, uploadId: session.id } },
    body: { sha256, autoParse },
  });
}
/**
 * Uploads files one by one, each with its own progress and error (FR-ING-001); a large file goes in parts. Resolves
 * when every file has been tried; the documents of the dataset are read again afterwards.
 */
export function useUploadDocuments(dataset: string) {
  const workspace = useWorkspace();
  const queryClient = useQueryClient();
  return async (files: readonly File[], autoParse: boolean, onProgress: (progress: UploadProgress[]) => void) => {
    const state: UploadProgress[] = files.map((file) => ({ name: file.name, loaded: 0, total: file.size }));
    const publish = () => {
      onProgress([...state]);
    };
    publish();
    for (const [index, file] of files.entries()) {
      const report = (loaded: number) => {
        state[index] = { ...state[index], name: file.name, total: file.size, loaded };
        publish();
      };
      let error: string | undefined;
      try {
        await (file.size >= resumableThreshold
          ? sendResumable(dataset, file, autoParse, report)
          : sendOne(dataset, file, autoParse));
      } catch (thrown) {
        error = messageOfError(thrown);
      }

      state[index] = {
        name: file.name,
        total: file.size,
        loaded: error ? (state[index]?.loaded ?? 0) : file.size,
        done: !error,
        ...(error ? { error } : {}),
      };
      publish();
    }

    await queryClient.invalidateQueries({ queryKey: datasetKeys.documents(workspace, dataset) });
    await queryClient.invalidateQueries({ queryKey: datasetKeys.all(workspace) });
    return state;
  };
}

/** The state a run puts its document in, as the documents list names it. */
function documentStatus(run: IngestionRun): string {
  return run.status;
}

/**
 * Follows the progress stream of a dataset (FR-ING-002, `/datasets/{id}/events`) while the page is open: each event
 * updates its document's row at once, and a run that ended makes the list be read again for its counts.
 */
export function useDatasetEvents(dataset: string, onRun?: (run: IngestionRun) => void) {
  const workspace = useWorkspace();
  const queryClient = useQueryClient();
  useEffect(() => {
    const controller = new AbortController();
    const follow = async () => {
      const headers = await requestHeaders();
      const request = new Request(`${globalThis.location.origin}/api/v1/datasets/${dataset}/events`, {
        headers,
        credentials: 'include',
      });
      for await (const item of streamEvents<IngestionRun>(request, { signal: controller.signal })) {
        if (item.event !== 'progress') continue;
        const run = item.data;
        onRun?.(run);
        queryClient.setQueryData<DatasetDocument[]>(datasetKeys.documents(workspace, dataset), (documents) =>
          documents?.map((document) =>
            document.id === run.documentId ? { ...document, status: documentStatus(run) } : document,
          ),
        );
        if (['succeeded', 'failed', 'cancelled'].includes(run.status)) {
          void queryClient.invalidateQueries({ queryKey: datasetKeys.documents(workspace, dataset) });
        }
      }
    };
    follow().catch(() => {
      // A stream that fails leaves the list as it is; the page still reads it again after each action.
    });
    return () => {
      controller.abort();
    };
  }, [dataset, workspace, queryClient, onRun]);
}
