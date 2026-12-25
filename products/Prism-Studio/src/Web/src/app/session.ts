// The person and the workspace they are in (L10, section 9): GET /me gives the user, their workspaces and roles; the workspace comes from the
// route (/w/:workspace/...), never from storage; the capabilities are read once per workspace.
import { useQuery } from '@tanstack/react-query';
import { createContext, useContext } from 'react';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import type { Capabilities, Me, Workspace } from '@/api/pending';

export type Role = 'viewer' | 'builder' | 'admin' | 'owner';

const rank: Readonly<Record<Role, number>> = { viewer: 0, builder: 1, admin: 2, owner: 3 };

export function atLeast(role: string | undefined, minimum: Role): boolean {
  if (role === undefined || !(role in rank)) return false;
  return rank[role as Role] >= rank[minimum];
}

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

export interface CurrentWorkspace {
  slug: string;
  name: string;
  role: string;
  state?: Workspace['state'];
}

export const MeContext = createContext<Me | null>(null);
export const WorkspaceContext = createContext<CurrentWorkspace | null>(null);

export function useSignedIn(): Me {
  const me = useContext(MeContext);
  if (me === null) throw new Error('useSignedIn is used outside RequireSession.');
  return me;
}

/** The workspace of the route, or of the last visit for pages outside one (Account, Admin). Null before the person has any. */
export function useWorkspace(): CurrentWorkspace | null {
  return useContext(WorkspaceContext);
}
