// The person and the workspace they are in (L10, section 9): GET /me gives the user, their workspaces and roles; the workspace comes from the
// route (/w/:workspace/...), never from storage; the capabilities are read once per workspace.
import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { Capabilities, Me } from '@/api/pending';

export function useMe() {
  return useQuery({
    queryKey: key(outsideWorkspace, 'me'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/me', { signal })).data as Me,
    staleTime: 5 * 60_000,
  });
}

/** The person's workspaces with their states, for the switcher. */
export function useWorkspaces() {
  return useQuery({
    queryKey: key(outsideWorkspace, 'workspaces'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces', { signal, params: { query: { limit: 200 } } })).data?.items ?? [],
    staleTime: 60_000,
  });
}

export function useCapabilities(workspace: string, enabled = true) {
  return useQuery({
    enabled,
    queryKey: key(workspace, 'catalog', 'capabilities'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/catalog/capabilities', { signal, params: { path: { workspace } } })).data as Capabilities,
    staleTime: 10 * 60_000,
  });
}

export { atLeast, MeContext, useSignedIn, useWorkspace, WorkspaceContext, type CurrentWorkspace, type Role } from '@/lib/session';
