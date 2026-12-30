// Whether the product is well (L10, section 3.3; design 09, section 2.5): the health of the deployment's components and Studio's own checks,
// and the components' names for people. Studio serves both inside a workspace, to any member of it, which is how Operate reads them; and to
// the deployment's operator outside any workspace, with the checks of the deployment alone, which is how Admin reads them. A server from
// before the operator's routes answers them 404: Admin then reads through a workspace the operator belongs to, when there is one.
import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import { isApiError } from '@/api/problems';

export function useSystemHealth(workspace: string) {
  return useQuery({
    queryKey: key(workspace, 'system', 'health'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/system/health', { signal, params: { path: { workspace } } })).data!,
  });
}

export function useSystemComponents(workspace: string) {
  return useQuery({
    queryKey: key(workspace, 'system', 'components'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/system/components', { signal, params: { path: { workspace } } })).data!.items,
  });
}

/** True for the answer of a server that has no such route: 404, whatever its body. */
export function isMissingRoute(error: unknown): boolean {
  return isApiError(error) && error.status === 404;
}

/**
 * The deployment's health for its operator. `through` names the workspace the answer was read through, on a server without the operator's
 * route; it is absent for the operator's own answer. Without a workspace to fall back to, the 404 is the query's error.
 */
export function useOperatorHealth(fallback: string | undefined) {
  return useQuery({
    queryKey: key(outsideWorkspace, 'system', 'health', fallback ?? null),
    queryFn: async ({ signal }) => {
      try {
        return { health: (await api.GET('/api/v1/admin/health', { signal })).data!, through: undefined };
      } catch (error) {
        if (fallback === undefined || !isMissingRoute(error)) throw error;
        return { health: (await api.GET('/api/v1/workspaces/{workspace}/system/health', { signal, params: { path: { workspace: fallback } } })).data!, through: fallback };
      }
    },
  });
}

/** The deployment's components for its operator, read as `useOperatorHealth` reads health. */
export function useOperatorComponents(fallback: string | undefined) {
  return useQuery({
    queryKey: key(outsideWorkspace, 'system', 'components', fallback ?? null),
    queryFn: async ({ signal }) => {
      try {
        return (await api.GET('/api/v1/admin/components', { signal })).data!.items;
      } catch (error) {
        if (fallback === undefined || !isMissingRoute(error)) throw error;
        return (await api.GET('/api/v1/workspaces/{workspace}/system/components', { signal, params: { path: { workspace: fallback } } })).data!.items;
      }
    },
  });
}
