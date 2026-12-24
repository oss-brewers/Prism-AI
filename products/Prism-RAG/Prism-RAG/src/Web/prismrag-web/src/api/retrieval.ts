import { type components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type RetrievalRequest = Schemas['RetrievalRequest'];
export type RetrievalSettings = Schemas['RetrievalSettings'];
export type RetrievalResponse = Schemas['RetrievalResponse'];
export type RankedChunk = Schemas['RankedChunk'];
export type RetrievalTraceStep = Schemas['RetrievalTraceStep'];

/** The keys of retrievals, by the workspace they act in and the request. */
export const retrievalKeys = {
  one: (workspace: string | undefined, request: RetrievalRequest) =>
    ['retrieval', workspace ?? 'personal', JSON.stringify(request)] as const,
};

/**
 * A retrieval (FR-RET-020). It is a read, so it is a query of its request: a request that changes is retrieved again,
 * and one asked for again within the cache's lifetime is answered from the cache. Nothing is sent without a question.
 */
export function useRetrieval(request: RetrievalRequest | undefined) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<RetrievalResponse>(
    retrievalKeys.one(workspace, request ?? { question: '', datasets: [] }),
    async () => {
      if (!request) {
        throw new Error('A retrieval needs a request.');
      }

      const { data } = await api.POST('/api/v1/retrieval', { body: request });
      if (!data) {
        throw new Error('The retrieval answered nothing.');
      }

      return data;
    },
    request !== undefined && request.question.trim().length > 0,
  );
}

export type EvaluationSet = Schemas['EvaluationSetDto'];
export type EvaluationCase = Schemas['EvaluationCase'];
export type EvaluationRun = Schemas['EvaluationRunDto'];
export type EvaluationComparison = Schemas['EvaluationComparisonDto'];
export type SavedQuery = Schemas['SavedQueryDto'];

/** The keys of a dataset's evaluation sets and saved queries. */
export const evaluationKeys = {
  sets: (workspace: string | undefined, dataset: string) =>
    ['evaluation-sets', workspace ?? 'personal', dataset] as const,
  runs: (workspace: string | undefined, dataset: string, set: string) =>
    ['evaluation-sets', workspace ?? 'personal', dataset, set, 'runs'] as const,
  comparison: (workspace: string | undefined, dataset: string, set: string, first: string, other: string) =>
    ['evaluation-sets', workspace ?? 'personal', dataset, set, 'comparison', first, other] as const,
  queries: (workspace: string | undefined, dataset: string) =>
    ['saved-queries', workspace ?? 'personal', dataset] as const,
};

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** A dataset's evaluation sets (FR-RET-022). */
export function useEvaluationSets(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<EvaluationSet[]>(
    evaluationKeys.sets(workspace, dataset),
    async () =>
      (await api.GET('/api/v1/datasets/{datasetId}/evaluation-sets', { params: { path: { datasetId: dataset } } }))
        .data ?? [],
  );
}

export function useCreateEvaluationSet(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: Schemas['EvaluationSetRequest']) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/evaluation-sets', {
          params: { path: { datasetId: dataset } },
          body: request,
        })
      ).data,
    [evaluationKeys.sets(workspace, dataset)],
  );
}

/** The runs of a set, the latest first: its history. */
export function useEvaluationRuns(dataset: string, set: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<EvaluationRun[]>(
    evaluationKeys.runs(workspace, dataset, set ?? ''),
    async () =>
      (
        await api.GET('/api/v1/datasets/{datasetId}/evaluation-sets/{setId}/runs', {
          params: { path: { datasetId: dataset, setId: set ?? '' } },
        })
      ).data ?? [],
    set !== undefined,
  );
}

/** Runs a set with the settings given; the run joins its history. */
export function useRunEvaluation(dataset: string, set: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (settings: RetrievalSettings) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/evaluation-sets/{setId}/runs', {
          params: { path: { datasetId: dataset, setId: set } },
          body: { settings },
        })
      ).data,
    [evaluationKeys.runs(workspace, dataset, set), evaluationKeys.sets(workspace, dataset)],
  );
}

/** Two runs of a set side by side, each case with its rank delta. */
export function useEvaluationComparison(
  dataset: string,
  set: string,
  first: string | undefined,
  other: string | undefined,
) {
  const workspace = useWorkspace();
  return useApiQuery<EvaluationComparison>(
    evaluationKeys.comparison(workspace, dataset, set, first ?? '', other ?? ''),
    async () => {
      const { data } = await api.GET('/api/v1/datasets/{datasetId}/evaluation-sets/{setId}/comparison', {
        params: { path: { datasetId: dataset, setId: set }, query: { first: first ?? '', other: other ?? '' } },
      });
      if (!data) {
        throw new Error('The runs were not found.');
      }

      return data;
    },
    first !== undefined && other !== undefined && first !== other,
  );
}

/** A dataset's saved test queries (FR-RET-021). */
export function useSavedQueries(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<SavedQuery[]>(
    evaluationKeys.queries(workspace, dataset),
    async () =>
      (await api.GET('/api/v1/datasets/{datasetId}/saved-queries', { params: { path: { datasetId: dataset } } }))
        .data ?? [],
  );
}

export function useSaveQuery(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (request: Schemas['SavedQueryRequest']) =>
      (
        await api.POST('/api/v1/datasets/{datasetId}/saved-queries', {
          params: { path: { datasetId: dataset } },
          body: request,
        })
      ).data,
    [evaluationKeys.queries(workspace, dataset)],
  );
}

export function useDeleteSavedQuery(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (query: string) => {
      await api.DELETE('/api/v1/datasets/{datasetId}/saved-queries/{queryId}', {
        params: { path: { datasetId: dataset, queryId: query } },
      });
    },
    [evaluationKeys.queries(workspace, dataset)],
  );
}
