import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type Artifact = Schemas['ArtifactDto'];
export type ArtifactDetail = Schemas['ArtifactDetailDto'];
export type ArtifactGraph = Schemas['ArtifactGraphDto'];
export type NavigationNode = Schemas['NavigationNodeDto'];
export type CompilationStatus = Schemas['CompilationStatusDto'];
export type TemplateGroup = Schemas['TemplateGroupDto'];
export type TemplateGroupRequest = Schemas['TemplateGroupRequest'];
export type BuiltinTemplate = Schemas['BuiltinTemplateDto'];

/** The kinds of artifact, in the order the design lists them (FR-KC-002). */
export const artifactKinds = ['tree', 'page_index', 'mind_map', 'graph', 'timeline', 'wiki', 'skills'] as const;
export type ArtifactKind = (typeof artifactKinds)[number];

function useWorkspace() {
  return useSessionStore((state) => state.workspace);
}

/** The keys of the compilation's server state, by the workspace it acts in. */
export const compilationKeys = {
  artifacts: (workspace: string | undefined, dataset: string) =>
    ['artifacts', workspace ?? 'personal', dataset] as const,
  kind: (workspace: string | undefined, dataset: string, kind: string) =>
    [...compilationKeys.artifacts(workspace, dataset), 'kind', kind] as const,
  one: (workspace: string | undefined, dataset: string, artifact: string) =>
    [...compilationKeys.artifacts(workspace, dataset), 'one', artifact] as const,
  graph: (workspace: string | undefined, dataset: string) =>
    [...compilationKeys.artifacts(workspace, dataset), 'graph'] as const,
  skills: (workspace: string | undefined, dataset: string) =>
    [...compilationKeys.artifacts(workspace, dataset), 'skills'] as const,
  status: (workspace: string | undefined, dataset: string) =>
    [...compilationKeys.artifacts(workspace, dataset), 'status'] as const,
  groups: (workspace: string | undefined) => ['compilation-template-groups', workspace ?? 'personal'] as const,
  builtins: (workspace: string | undefined) => ['compilation-templates', workspace ?? 'personal'] as const,
};

/** A dataset's artifacts of a kind, every page of them up to a thousand (FR-KC-022). */
export function useArtifacts(dataset: string, kind: ArtifactKind) {
  const workspace = useWorkspace();
  return useApiQuery<Artifact[]>(compilationKeys.kind(workspace, dataset, kind), async () => {
    const all: Artifact[] = [];
    let cursor: string | undefined;
    do {
      const { data } = await api.GET('/api/v1/datasets/{datasetId}/artifacts', {
        params: { path: { datasetId: dataset }, query: { kind, limit: 200, ...(cursor ? { cursor } : {}) } },
      });
      all.push(...(data?.items ?? []));
      cursor = data?.nextCursor ?? undefined;
    } while (cursor && all.length < 1000);
    return all;
  });
}

/** An artifact with its content. */
export function useArtifact(dataset: string, artifact: string | undefined) {
  const workspace = useWorkspace();
  return useApiQuery<ArtifactDetail>(
    compilationKeys.one(workspace, dataset, artifact ?? ''),
    async () => {
      const { data } = await api.GET('/api/v1/datasets/{datasetId}/artifacts/{artifactId}', {
        params: { path: { datasetId: dataset, artifactId: artifact ?? '' } },
      });
      if (!data) throw new Error('The artifact was not found.');
      return data;
    },
    artifact !== undefined,
  );
}

/** A person's edit of an artifact, which compilations keep until a regeneration (FR-KC-023). */
export function useUpdateArtifact(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ artifact, title, body }: { artifact: string; title?: string; body?: string }) => {
      const { data } = await api.PUT('/api/v1/datasets/{datasetId}/artifacts/{artifactId}', {
        params: { path: { datasetId: dataset, artifactId: artifact } },
        body: { title: title ?? null, body: body ?? null },
      });
      return data;
    },
    [compilationKeys.artifacts(workspace, dataset)],
  );
}

/** The dataset's compiled graph (FR-KC-013). */
export function useArtifactGraph(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<ArtifactGraph>(compilationKeys.graph(workspace, dataset), async () => {
    const { data } = await api.GET('/api/v1/datasets/{datasetId}/artifacts/graph', {
      params: { path: { datasetId: dataset } },
    });
    return data ?? { nodes: [], edges: [] };
  });
}

/** The dataset's skills directory, every node of it (FR-KC-016). */
export function useSkills(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<NavigationNode[]>(compilationKeys.skills(workspace, dataset), async () => {
    const { data } = await api.GET('/api/v1/datasets/{datasetId}/skills', { params: { path: { datasetId: dataset } } });
    return data ?? [];
  });
}

/** Where the compilation of each kind of the dataset stands (FR-KC-021). */
export function useCompilationStatus(dataset: string) {
  const workspace = useWorkspace();
  return useApiQuery<CompilationStatus>(compilationKeys.status(workspace, dataset), async () => {
    const { data } = await api.GET('/api/v1/datasets/{datasetId}/compilation/status', {
      params: { path: { datasetId: dataset } },
    });
    if (!data) throw new Error('The status was not found.');
    return data;
  });
}

/** Compiles a kind, or every kind, of the dataset again (FR-KC-023). */
export function useRegenerate(dataset: string) {
  const workspace = useWorkspace();
  return useApiMutation(
    async (kind: ArtifactKind | undefined) => {
      const { data } = await api.POST('/api/v1/datasets/{datasetId}/artifacts:regenerate', {
        params: { path: { datasetId: dataset } },
        body: { kind: kind ?? null },
      });
      return data;
    },
    [compilationKeys.status(workspace, dataset)],
  );
}

/** The workspace's template groups (FR-KC-001). */
export function useTemplateGroups() {
  const workspace = useWorkspace();
  return useApiQuery<TemplateGroup[]>(compilationKeys.groups(workspace), async () => {
    const { data } = await api.GET('/api/v1/compilation-template-groups');
    return data ?? [];
  });
}

/** The compilers the platform has, with the schema of their settings (FR-KC-002). */
export function useBuiltinTemplates() {
  const workspace = useWorkspace();
  return useApiQuery<BuiltinTemplate[]>(compilationKeys.builtins(workspace), async () => {
    const { data } = await api.GET('/api/v1/compilation-templates/builtins');
    return data ?? [];
  });
}

/** Creates a template group, or replaces one whole. */
export function useSaveTemplateGroup() {
  const workspace = useWorkspace();
  return useApiMutation(
    async ({ group, request }: { group?: string; request: TemplateGroupRequest }) => {
      const { data } = group
        ? await api.PUT('/api/v1/compilation-template-groups/{groupId}', {
            params: { path: { groupId: group } },
            body: request,
          })
        : await api.POST('/api/v1/compilation-template-groups', { body: request });
      return data;
    },
    [compilationKeys.groups(workspace)],
  );
}

/** Deletes a template group. */
export function useDeleteTemplateGroup() {
  const workspace = useWorkspace();
  return useApiMutation(
    async (group: string) => {
      await api.DELETE('/api/v1/compilation-template-groups/{groupId}', { params: { path: { groupId: group } } });
    },
    [compilationKeys.groups(workspace)],
  );
}
