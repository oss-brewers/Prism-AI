// The person and the workspace they are in, as the shell provides them (L10, sections 3.4 and 9). The workspace comes from the route
// (/w/:workspace/...), never from storage. Here in lib/ so that a feature reads them without importing the application.
import { createContext, useContext } from 'react';
import type { Me, Workspace } from '@/api/pending';

/** The refusal of a workspace's routes to a session opened without a second factor, where the policy in force asks one. */
export const secondFactorRequired = 'studio.workspace.second_factor_required';

export type Role = 'viewer' | 'builder' | 'admin' | 'owner';

const rank: Readonly<Record<Role, number>> = { viewer: 0, builder: 1, admin: 2, owner: 3 };

export function atLeast(role: string | undefined, minimum: Role): boolean {
  if (role === undefined || !(role in rank)) return false;
  return rank[role as Role] >= rank[minimum];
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

/** The workspace of a page that lives inside one: its guard has made sure there is one. */
export function useRequiredWorkspace(): CurrentWorkspace {
  const workspace = useWorkspace();
  if (workspace === null) throw new Error('useRequiredWorkspace is used outside a workspace.');
  return workspace;
}
