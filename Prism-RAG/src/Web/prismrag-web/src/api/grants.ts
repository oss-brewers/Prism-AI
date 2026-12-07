import type { components } from '@prismrag/client';

import { api, useSessionStore } from './client';
import { useApiMutation, useApiQuery } from './hooks';

type Schemas = components['schemas'];
export type ResourceGrant = Schemas['ResourceGrantDto'];
export type ResourceGrantRequest = Schemas['ResourceGrantRequest'];
export type GrantableGroup = Schemas['GrantableGroupDto'];

/** The kinds of resource that take explicit grants (FR-ID-024), with the path of their routes. */
export type GrantableKind = 'datasets' | 'agents' | 'pipelines' | 'memories' | 'search-apps';

/** The roles a grant may hold. */
export const grantRoles = ['viewer', 'editor', 'admin'] as const;

function grantsPath(kind: GrantableKind, id: string) {
  return `/api/v1/${kind}/${encodeURIComponent(id)}/grants`;
}

/** The keys of the grants' server state. */
export const grantKeys = {
  of: (workspace: string | undefined, kind: GrantableKind, id: string) =>
    ['grants', workspace ?? 'personal', kind, id] as const,
  groups: (workspace: string | undefined, search: string) => ['groups', workspace ?? 'personal', search] as const,
};

/** The explicit grants of one resource (FR-ID-024): who holds which role on it. */
export function useGrants(kind: GrantableKind, id: string, enabled = true) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<ResourceGrant[]>(
    grantKeys.of(workspace, kind, id),
    async () =>
      // The path is one of five of the same shape, which the typed client lists one by one.
      ((
        await api.GET(grantsPath(kind, id) as '/api/v1/datasets/{datasetId}/grants', {
          params: { path: { datasetId: id } },
        })
      ).data as ResourceGrant[] | undefined) ?? [],
    enabled,
  );
}

/** Grants a role on the resource to a member or a group; granting again changes the role. */
export function useGrant(kind: GrantableKind, id: string) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiMutation(
    async (request: ResourceGrantRequest) =>
      (
        await api.POST(grantsPath(kind, id) as '/api/v1/datasets/{datasetId}/grants', {
          params: { path: { datasetId: id } },
          body: request,
        })
      ).data,
    [grantKeys.of(workspace, kind, id)],
  );
}

/** Revokes a grant. */
export function useRevokeGrant(kind: GrantableKind, id: string) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiMutation(
    async (grantId: string) => {
      await api.DELETE(`${grantsPath(kind, id)}/{grantId}` as '/api/v1/datasets/{datasetId}/grants/{grantId}', {
        params: { path: { datasetId: id, grantId } },
      });
    },
    [grantKeys.of(workspace, kind, id)],
  );
}

/** The platform's groups a grant can name (FR-ID-007), whose name starts with the text given. */
export function useGrantableGroups(search: string, enabled = true) {
  const workspace = useSessionStore((state) => state.workspace);
  return useApiQuery<GrantableGroup[]>(
    grantKeys.groups(workspace, search),
    async () => (await api.GET('/api/v1/groups', { params: { query: { search } } })).data ?? [],
    enabled,
  );
}
