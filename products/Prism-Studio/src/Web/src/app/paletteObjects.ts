// The objects the command palette finds (L10, section 8). Until `GET /search` exists, it searches the lists already in the cache for the
// workspace: what the person has seen is what they can jump to.
import type { QueryClient } from '@tanstack/react-query';
import type { Area } from '@/api/keys';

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
