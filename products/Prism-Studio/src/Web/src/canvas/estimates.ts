// Estimates on nodes (STU-CNV-8; design 12, section 6.4): a node whose settings name a model shows that model's price for a typical call;
// the design's sum is held against the ceiling of its limits; a team's tree is held against its limits of agents and depth. The fields that
// name a model are found by their schema's annotation, never by a type's name.
import type { ModelEntry } from '@/api/pending';
import type { Catalogue } from './catalogue';
import type { CanvasEdgeDocument, CanvasNodeDocument } from './document';

export interface Estimate {
  cost: number;
  currency: string;
}

function modelFields(schema: Record<string, unknown>): string[] {
  const properties = (schema.properties ?? {}) as Record<string, Record<string, unknown>>;
  return Object.entries(properties).filter(([, p]) => typeof p['x-accepts'] === 'string' && (p['x-accepts'] as string).startsWith('model:')).map(([k]) => k);
}

export function estimateNodes(nodes: readonly CanvasNodeDocument[], catalogue: Catalogue, models: readonly ModelEntry[]): Record<string, Estimate> {
  const prices = new Map(models.filter((m) => m.typicalCall).map((m) => [m.id, m.typicalCall!]));
  const out: Record<string, Estimate> = {};
  for (const n of nodes) {
    const descriptor = catalogue.get(n.type);
    if (!descriptor) continue;
    for (const field of modelFields(descriptor.configSchema)) {
      const value = n.config?.[field];
      const price = typeof value === 'string' ? prices.get(value) : undefined;
      if (price) out[n.id] = { cost: (out[n.id]?.cost ?? 0) + price.cost, currency: price.currency };
    }
  }
  return out;
}

export interface Budget {
  /** What one run is likely to cost, and the ceiling of the design's limits. */
  cost?: { estimate: number; ceiling?: number; currency: string };
  agents?: { used: number; ceiling: number };
  depth?: { used: number; ceiling: number };
}

const limit = (limits: Record<string, unknown> | undefined, name: string): number | undefined => {
  const v = limits?.[name];
  return typeof v === 'number' && Number.isFinite(v) && v > 0 ? v : undefined;
};

/** The longest chain of connections, in nodes: the depth of a team's tree. */
export function depthOf(nodes: readonly CanvasNodeDocument[], edges: readonly CanvasEdgeDocument[]): number {
  const next = new Map<string, string[]>();
  for (const e of edges) next.set(e.from, [...(next.get(e.from) ?? []), e.to]);
  const memo = new Map<string, number>();
  const visit = (id: string, path: Set<string>): number => {
    if (memo.has(id)) return memo.get(id)!;
    if (path.has(id)) return 0;
    path.add(id);
    const d = 1 + Math.max(0, ...(next.get(id) ?? []).map((n) => visit(n, path)));
    path.delete(id);
    memo.set(id, d);
    return d;
  };
  return Math.max(0, ...nodes.map((n) => visit(n.id, new Set())));
}

export function budgetOf(kind: string, nodes: readonly CanvasNodeDocument[], edges: readonly CanvasEdgeDocument[], settings: Record<string, unknown> | undefined,
  estimates: Readonly<Record<string, Estimate>>): Budget {
  const limits = settings?.limits as Record<string, unknown> | undefined;
  const out: Budget = {};
  const priced = Object.values(estimates);
  const ceiling = limit(limits, 'cost');
  if (priced.length > 0 || ceiling !== undefined) {
    out.cost = { estimate: priced.reduce((a, e) => a + e.cost, 0), currency: priced[0]?.currency ?? String(limits?.currency ?? 'GBP'), ...(ceiling !== undefined ? { ceiling } : {}) };
  }
  if (kind === 'team') {
    const agents = limit(limits, 'agents');
    const depth = limit(limits, 'depth');
    if (agents !== undefined) out.agents = { used: nodes.length, ceiling: agents };
    if (depth !== undefined) out.depth = { used: depthOf(nodes, edges), ceiling: depth };
  }
  return out;
}
