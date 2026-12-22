import { streamEvents, type components, type ServerEvent } from '@prismrag/client';

import type { CanvasDocument, ChecklistItem } from '@/canvas/document';
import type { DraftSource, VersionSummary } from '@/canvas/draftSource';

import { api, streamHeaders, useSessionStore } from './client';
import { useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Pipeline = Schemas['PipelineDto'];

/** The keys of the pipelines' server state, by the workspace they act in. */
export const pipelineKeys = {
  one: (workspace: string | undefined, pipeline: string) => ['pipelines', workspace ?? 'personal', pipeline] as const,
};

/** A pipeline (FR-ING-030). */
export function usePipeline(pipeline: string) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<Pipeline>(pipelineKeys.one(workspace, pipeline), async () => {
    const { data } = await api.GET('/api/v1/pipelines/{pipelineId}', { params: { path: { pipelineId: pipeline } } });
    if (!data) {
      throw new Error('The pipeline was not found.');
    }

    return data;
  });
}

function checklistOf(checklist: { readonly items: readonly ChecklistItem[] } | undefined): ChecklistItem[] {
  return [...(checklist?.items ?? [])];
}

function versionOf(version: Schemas['PipelineVersionDto']): VersionSummary {
  return {
    number: Number(version.number),
    notes: version.notes,
    publishedAt: version.publishedAt,
    publishedBy: version.publishedBy,
  };
}

/**
 * A pipeline's draft as the canvas editor reads and writes it (FR-ING-030…032). A pipeline's draft carries no entity
 * tag: the last save wins, as the record of WP-6.13 says.
 */
export function pipelineDraftSource(pipeline: string): DraftSource {
  const path = { params: { path: { pipelineId: pipeline } } };
  return {
    kind: 'pipeline',
    load: async () => {
      const { data } = await api.GET('/api/v1/pipelines/{pipelineId}/draft', path);
      return { canvas: data?.canvas as CanvasDocument, hash: data?.hash, checklist: checklistOf(data?.checklist) };
    },
    save: async (canvas) => {
      const { data } = await api.PUT('/api/v1/pipelines/{pipelineId}/draft', { ...path, body: { canvas } });
      return { hash: data?.hash, checklist: checklistOf(data?.checklist) };
    },
    validate: async () => checklistOf((await api.POST('/api/v1/pipelines/{pipelineId}:validate', path)).data),
    versions: async () => ((await api.GET('/api/v1/pipelines/{pipelineId}/versions', path)).data ?? []).map(versionOf),
    version: async (number) => {
      const { data } = await api.GET('/api/v1/pipelines/{pipelineId}/versions/{number}', {
        params: { path: { pipelineId: pipeline, number } },
      });
      return data?.canvas as CanvasDocument;
    },
    publish: async (notes) => {
      const { data } = await api.POST('/api/v1/pipelines/{pipelineId}:publish', {
        ...path,
        body: { notes: notes ?? null },
      });
      if (!data) {
        throw new Error('The pipeline was not published.');
      }

      return versionOf(data);
    },
  };
}

/** What one stage of a test run made (FR-ING-031). */
export interface PipelineTestStage {
  readonly nodeId: string;
  readonly stage: string;
  readonly output: unknown;
}

/** The result of a test run: each stage's output, or why it failed. Nothing is written to a dataset. */
export interface PipelineTestResult {
  readonly status: string;
  readonly stages: readonly PipelineTestStage[];
  readonly error?: string | null;
}

/** An event of a test run: a stage beginning or ending, with its node, or the run's result. */
export type PipelineTestEvent = Partial<PipelineTestResult> & { readonly nodeId?: string | null };

/** Follows a pipeline's test run on a sample file (FR-ING-031): the draft's, or a published version's. */
export async function* streamPipelineTest(
  pipeline: string,
  sample: File,
  signal: AbortSignal,
  version?: number,
): AsyncGenerator<ServerEvent<PipelineTestEvent>> {
  const query = new URLSearchParams({
    name: sample.name,
    ...(version === undefined ? {} : { version: String(version) }),
  });
  const post = new Request(
    `${globalThis.location.origin}/api/v1/pipelines/${encodeURIComponent(pipeline)}:test?${query.toString()}`,
    {
      method: 'POST',
      headers: await streamHeaders('application/octet-stream'),
      body: sample,
      credentials: 'include',
    },
  );
  yield* streamEvents<PipelineTestEvent>(post, { signal, retries: 0 });
}
