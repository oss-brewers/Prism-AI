import { type components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiQuery } from './hooks';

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
