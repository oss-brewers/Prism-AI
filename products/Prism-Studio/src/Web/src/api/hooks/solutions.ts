// Solutions, designs, the gallery, apps and models (L10, section 3.3): one place for their queries and mutations, so that Home and Build ask
// for the same data under the same keys and a change invalidates both.
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '@/api/client';
import { areaKey, key } from '@/api/keys';
import { asApp } from '@/api/apps';
import { asDesign, asGalleryTemplate, asRelease, asSolution } from '@/api/designs';
import { asModelEntry } from '@/api/models';
import type { Design, DesignKind, Solution } from '@/api/pending';

export function useSolutions(workspace: string) {
  return useQuery({
    queryKey: key(workspace, 'solutions', 'list'),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/solutions', { signal, params: { path: { workspace }, query: { limit: 200 } } })).data!;
      return { ...page, items: page.items.map(asSolution) };
    },
  });
}

export function useSolution(workspace: string, solution: string) {
  return useQuery({
    queryKey: key(workspace, 'solutions', 'item', solution),
    queryFn: async ({ signal }) => asSolution((await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}', { signal, params: { path: { workspace, solution } } })).data!),
  });
}

export function useDesigns(workspace: string, solution: string) {
  return useQuery({
    queryKey: key(workspace, 'designs', 'list', solution),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs', { signal, params: { path: { workspace, solution }, query: { limit: 200 } } })).data!;
      return { ...page, items: page.items.map(asDesign) };
    },
  });
}

/** A solution's releases, newest first (T13.4): kept under the designs' area, so that a new release, which invalidates the designs, reads them
 * again. */
export function useReleases(workspace: string, solution: string, enabled = true) {
  return useQuery({
    queryKey: key(workspace, 'designs', 'releases', solution),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/releases', { signal, params: { path: { workspace, solution }, query: { limit: 50 } } })).data!;
      return { ...page, items: page.items.map(asRelease) };
    },
    enabled,
  });
}

/** Every design of the workspace, read solution by solution (there is no route across solutions). */
export function useAllDesigns(workspace: string, solutions: readonly Solution[] | undefined) {
  return useQueries({
    queries: (solutions ?? []).slice(0, 50).map((s) => ({
      queryKey: key(workspace, 'designs', 'list', s.slug),
      queryFn: async ({ signal }: { signal: AbortSignal }) => {
        const page = (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs', { signal, params: { path: { workspace, solution: s.slug }, query: { limit: 200 } } })).data!;
        return { ...page, items: page.items.map(asDesign) };
      },
    })),
    combine: (results) => ({
      designs: results.flatMap((r) => r.data?.items ?? []) as Design[],
      pending: results.some((r) => r.isPending),
    }),
  });
}

export function useGallery(workspace: string, kind?: DesignKind) {
  return useQuery({
    queryKey: key(workspace, 'gallery', kind ?? 'all'),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/gallery', { signal, params: { path: { workspace }, query: kind ? { kind } : {} } })).data!;
      return { ...page, items: page.items.map(asGalleryTemplate) };
    },
    staleTime: 10 * 60_000,
  });
}

export function useApps(workspace: string) {
  return useQuery({
    queryKey: key(workspace, 'apps', 'list'),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/apps', { signal, params: { path: { workspace }, query: { limit: 200 } } })).data!;
      return { ...page, items: page.items.map(asApp) };
    },
  });
}

export function useModels(workspace: string) {
  return useQuery({
    queryKey: key(workspace, 'models', 'catalogue'),
    queryFn: async ({ signal }) => {
      const page = (await api.GET('/api/v1/workspaces/{workspace}/models/catalogue', { signal, params: { path: { workspace } } })).data!;
      return { items: page.items.map(asModelEntry) };
    },
  });
}

/** A solution made from a template of the gallery, with the short form's mapping (T12.2); the solutions are read again. */
export function useCreateFromTemplate(workspace: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ template, name, mapping, idempotencyKey }: {
      template: string; name: string; mapping?: { models?: Record<string, string>; bindings?: Record<string, string> } | undefined; idempotencyKey?: string;
    }) =>
      asSolution((await api.POST('/api/v1/workspaces/{workspace}/solutions:from-template', {
        params: { path: { workspace } }, body: { template, name, ...(mapping ? { mapping } : {}) },
        ...(idempotencyKey ? { headers: { 'Idempotency-Key': idempotencyKey } } : {}),
      })).data!),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: areaKey(workspace, 'solutions') }),
      client.invalidateQueries({ queryKey: areaKey(workspace, 'designs') }),
    ]),
  });
}

/** Removes a template of the workspace's own from the gallery (T12.2); the deployment's are not the workspace's to remove. The gallery is read
 * again. */
export function useRemoveTemplate(workspace: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (template: string) => {
      await api.DELETE('/api/v1/workspaces/{workspace}/gallery/{template}', { params: { path: { workspace, template } } });
    },
    onSuccess: () => client.invalidateQueries({ queryKey: areaKey(workspace, 'gallery') }),
  });
}
