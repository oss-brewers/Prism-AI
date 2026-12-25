// Query keys (L10, section 3.4): every key starts with the workspace, so that switching workspace clears exactly the previous one's cache,
// and then the area, so that a mutation invalidates an area with one call.
import type { QueryClient } from '@tanstack/react-query';

export type Area =
  | 'me' | 'workspaces' | 'members' | 'groups' | 'grants' | 'keys' | 'embed-tokens' | 'secrets' | 'policy' | 'provisioning'
  | 'solutions' | 'designs' | 'drafts' | 'versions' | 'catalog' | 'models' | 'tools' | 'mcp-servers' | 'skills' | 'prompts'
  | 'guardrails' | 'sandboxes' | 'context' | 'apps' | 'sessions' | 'runs' | 'inbox' | 'usage' | 'audit' | 'evaluation'
  | 'system' | 'operations' | 'gallery';

/** The key of a workspace-independent query (the current user, the system's health). */
export const outsideWorkspace = '-';

export type QueryKey = readonly [workspace: string, area: Area, ...parts: readonly unknown[]];

export function key(workspace: string, area: Area, ...parts: readonly unknown[]): QueryKey {
  return [workspace, area, ...parts] as const;
}

/** The key that matches every query of an area in a workspace, for invalidation. */
export function areaKey(workspace: string, area: Area): readonly [string, Area] {
  return [workspace, area] as const;
}

/** Drops every cached query of the workspace being left (L10, section 3.4). */
export function leaveWorkspace(client: QueryClient, previous: string | undefined, next: string): void {
  if (previous === undefined || previous === next) return;
  client.removeQueries({ queryKey: [previous] });
}
