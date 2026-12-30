// The objects the command palette finds (L10, section 8): those of the lists already in the cache for the workspace, which show at once
// (what the person has seen is what they can jump to at once), and those the workspace's search finds (`GET /search`), each at its address
// in the client. An older server has no search: the cached lists are then all there is.
import type { QueryClient } from '@tanstack/react-query';
import type { Area } from '@/api/keys';
import type { components } from '@/api/schema.gen';

/** An object the workspace's search found. */
export type SearchHit = components['schemas']['SearchHit'];

export interface FoundObject {
  id: string;
  title: string;
  subtitle?: string;
  href: string;
  kind: Area;
}

const searchable: Partial<Record<Area, (workspace: string, row: Record<string, unknown>) => string>> = {
  solutions: (ws, r) => `/w/${ws}/solutions/${String(r.slug ?? r.id)}`,
  apps: (ws, r) => `/w/${ws}/apps/${String(r.slug ?? r.id)}`,
  runs: (ws, r) => `/w/${ws}/runs/${String(r.id)}`,
  models: (ws, r) => `/w/${ws}/catalogue/models/${String(r.id)}`,
  tools: (ws, r) => `/w/${ws}/catalogue/tools/${String(r.slug ?? r.id)}`,
};

function rowsOf(data: unknown): Record<string, unknown>[] {
  if (Array.isArray(data)) return data.filter((r): r is Record<string, unknown> => typeof r === 'object' && r !== null);
  if (typeof data !== 'object' || data === null) return [];
  const d = data as { items?: unknown; pages?: unknown };
  if (Array.isArray(d.items)) return rowsOf(d.items);
  if (Array.isArray(d.pages)) return d.pages.flatMap(rowsOf);
  return [];
}

export function cachedObjects(client: QueryClient, workspace: string): FoundObject[] {
  const found = new Map<string, FoundObject>();
  for (const [area, href] of Object.entries(searchable) as [Area, (ws: string, r: Record<string, unknown>) => string][]) {
    for (const [, data] of client.getQueriesData({ queryKey: [workspace, area] })) {
      for (const row of rowsOf(data)) {
        const id = row.id;
        if (typeof id !== 'string') continue;
        const title = [row.name, row.title, row.displayName, row.slug, id].find((v): v is string => typeof v === 'string' && v !== '')!;
        const subtitle = typeof row.description === 'string' ? row.description : undefined;
        found.set(`${area}:${id}`, { id: `${area}:${id}`, title, href: href(workspace, row), kind: area, ...(subtitle ? { subtitle } : {}) });
      }
    }
  }
  return [...found.values()];
}

const part = encodeURIComponent;

/** Where a found object is in the client, by its kind: by slug where it has one. A prompt opens the prompts, which have no page for one. */
const addressOf: Record<string, { area: Area; href: (workspace: string, hit: SearchHit) => string | null }> = {
  solution: { area: 'solutions', href: (ws, h) => `/w/${ws}/solutions/${part(h.slug ?? h.id)}` },
  design: { area: 'designs', href: (ws, h) => (h.solution?.slug ? `/w/${ws}/solutions/${part(h.solution.slug)}/designs/${part(h.slug ?? h.id)}` : null) },
  app: { area: 'apps', href: (ws, h) => `/w/${ws}/apps/${part(h.slug ?? h.id)}` },
  tool: { area: 'tools', href: (ws, h) => `/w/${ws}/catalogue/tools/${part(h.slug ?? h.id)}` },
  mcp_server: { area: 'mcp-servers', href: (ws, h) => `/w/${ws}/catalogue/mcp/${part(h.slug ?? h.id)}` },
  skill: { area: 'skills', href: (ws, h) => `/w/${ws}/catalogue/skills/${part(h.slug ?? h.id)}` },
  prompt: { area: 'prompts', href: (ws) => `/w/${ws}/catalogue/prompts` },
  run: { area: 'runs', href: (ws, h) => `/w/${ws}/runs/${part(h.id)}` },
};

/** A found object as the palette lists it; null for a kind this client has no address for (a newer server's), or a design whose solution
 *  the search did not give. Its identifier is the cached lists' (`area:id`), so that the same object is one recent item however it was found. */
export function foundObject(workspace: string, hit: SearchHit): FoundObject | null {
  const address = addressOf[hit.kind];
  const href = address?.href(workspace, hit) ?? null;
  return address && href !== null ? { id: `${address.area}:${hit.id}`, title: hit.name, href, kind: address.area } : null;
}
