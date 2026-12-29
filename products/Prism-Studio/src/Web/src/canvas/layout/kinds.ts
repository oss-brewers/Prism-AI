// The layouts of the kinds that are not free graphs (L10, section 6.5). An agent: the hub in the centre and each attachment on the side its
// type names (tools right, context left, guardrails above, skills and sandbox below, delegates and handoffs far right). A team: by its
// pattern, a tree, a row, a fan or a ring. A context layer: two lanes, ingestion with its stages in fixed columns, and retrieval beneath.
// Each is pure and reads the sides, roles, lanes and stages from the catalogue's hints, never from type names.
import { hint, visualType, type Catalogue } from '../catalogue';
import type { CanvasEdgeDocument, CanvasKind, CanvasNodeDocument, LayoutEntry } from '../document';

export type Positions = Record<string, LayoutEntry>;

// Rounded away from the centre alike on both sides, so that a spread stays symmetric; never -0.
const grid = (v: number) => (Math.sign(v) * Math.round(Math.abs(v) / 8) * 8) || 0;
const at = (x: number, y: number): LayoutEntry => ({ x: grid(x), y: grid(y) });
const spread = (i: number, n: number, gap: number) => (i - (n - 1) / 2) * gap;

export const agentGaps = { side: 360, far: 720, vertical: 200, rowGap: 128, columnGap: 256 } as const;

export type AgentSide = 'left' | 'right' | 'top' | 'bottom' | 'far';

/** The side an attachment goes on: its type's hint, and far right for the ports that lead to another design. */
export function agentSide(catalogue: Catalogue, node: CanvasNodeDocument): AgentSide | undefined {
  const descriptor = catalogue.get(node.type);
  if (visualType(descriptor) !== 'attachment') return undefined;
  const port = hint(descriptor, 'port');
  if (port === 'delegates' || port === 'handoffs') return 'far';
  const side = hint(descriptor, 'side');
  return side === 'left' || side === 'top' || side === 'bottom' ? side : 'right';
}

/** An agent's positions around its hub, kept where it stands (or at the origin). */
export function agentLayout(nodes: readonly CanvasNodeDocument[], catalogue: Catalogue, hubAt: LayoutEntry = { x: 0, y: 0 }): Positions {
  const out: Positions = {};
  const hub = nodes.find((n) => visualType(catalogue.get(n.type)) === 'hub');
  if (!hub) return out;
  out[hub.id] = at(hubAt.x, hubAt.y);
  const groups = new Map<AgentSide, CanvasNodeDocument[]>();
  for (const n of nodes) {
    const side = agentSide(catalogue, n);
    if (side) groups.set(side, [...(groups.get(side) ?? []), n]);
  }
  for (const [side, members] of groups) {
    members.forEach((n, i) => {
      const k = members.length;
      out[n.id] = side === 'right' ? at(hubAt.x + agentGaps.side, hubAt.y + spread(i, k, agentGaps.rowGap))
        : side === 'far' ? at(hubAt.x + agentGaps.far, hubAt.y + spread(i, k, agentGaps.rowGap))
          : side === 'left' ? at(hubAt.x - agentGaps.side, hubAt.y + spread(i, k, agentGaps.rowGap))
            : side === 'top' ? at(hubAt.x + spread(i, k, agentGaps.columnGap), hubAt.y - agentGaps.vertical)
              : at(hubAt.x + spread(i, k, agentGaps.columnGap), hubAt.y + agentGaps.vertical);
    });
  }
  return out;
}

export type TeamShape = 'tree' | 'row' | 'fan' | 'ring';

export const teamShapes: Record<string, TeamShape> = { supervisor: 'tree', handoff: 'tree', sequential: 'row', concurrent: 'fan', group: 'ring' };
export const teamPatterns = ['supervisor', 'handoff', 'sequential', 'concurrent', 'group'] as const;
export const teamGaps = { level: 208, sibling: 288, row: 304, fanRow: 144, fanOut: 400, ring: 240 } as const;

const heads: Record<string, string> = { supervisor: 'lead', handoff: 'entry', concurrent: 'combine', group: 'manager' };

/** A team's positions by its pattern. */
export function teamLayout(nodes: readonly CanvasNodeDocument[], edges: readonly CanvasEdgeDocument[], catalogue: Catalogue, pattern: string | undefined): Positions {
  const out: Positions = {};
  const roleOf = (n: CanvasNodeDocument) => hint(catalogue.get(n.type), 'teamRole');
  const shape = teamShapes[pattern ?? ''] ?? 'tree';
  const head = nodes.find((n) => roleOf(n) === heads[pattern ?? '']);
  const others = nodes.filter((n) => n !== head);
  const successors = new Map<string, string[]>();
  for (const e of edges) successors.set(e.from, [...(successors.get(e.from) ?? []), e.to]);

  if (shape === 'tree') {
    // Levels by breadth from the head; what it does not reach goes on a last level.
    const level = new Map<string, number>();
    const start = head ?? nodes[0];
    if (start) {
      level.set(start.id, 0);
      const queue = [start.id];
      while (queue.length > 0) {
        const id = queue.shift()!;
        for (const next of successors.get(id) ?? []) if (!level.has(next)) { level.set(next, level.get(id)! + 1); queue.push(next); }
      }
    }
    const deepest = Math.max(0, ...level.values());
    const rows = new Map<number, string[]>();
    for (const n of nodes) {
      const l = level.get(n.id) ?? deepest + 1;
      rows.set(l, [...(rows.get(l) ?? []), n.id]);
    }
    for (const [l, ids] of rows) ids.forEach((id, i) => { out[id] = at(spread(i, ids.length, teamGaps.sibling), l * teamGaps.level); });
  } else if (shape === 'row') {
    // The chain's order from the member that nothing precedes.
    const targets = new Set(edges.map((e) => e.to));
    const order: string[] = [];
    let current = nodes.find((n) => !targets.has(n.id))?.id;
    while (current !== undefined && !order.includes(current)) {
      order.push(current);
      current = (successors.get(current) ?? [])[0];
    }
    for (const n of nodes) if (!order.includes(n.id)) order.push(n.id);
    order.forEach((id, i) => { out[id] = at(i * teamGaps.row, 0); });
  } else if (shape === 'fan') {
    others.forEach((n, i) => { out[n.id] = at(0, spread(i, others.length, teamGaps.fanRow)); });
    if (head) out[head.id] = at(teamGaps.fanOut, 0);
  } else {
    if (head) out[head.id] = at(0, 0);
    const radius = Math.max(teamGaps.ring, others.length * 50);
    others.forEach((n, i) => {
      const angle = -Math.PI / 2 + (2 * Math.PI * i) / Math.max(1, others.length);
      out[n.id] = at(radius * Math.cos(angle), radius * Math.sin(angle));
    });
  }
  return out;
}

export const laneGaps = { column: 280, row: 140, lane: 240 } as const;

/** A context layer's two lanes: datasets, routes, then each stage in its own column (a missing stage is a gap); retrieval beneath. */
export function contextLayout(nodes: readonly CanvasNodeDocument[], catalogue: Catalogue): Positions {
  const out: Positions = {};
  const d = (n: CanvasNodeDocument) => catalogue.get(n.type);
  const ingestion = nodes.filter((n) => hint(d(n), 'lane') !== 'retrieval');
  const retrieval = nodes.filter((n) => hint(d(n), 'lane') === 'retrieval');
  const columnOf = (n: CanvasNodeDocument) => {
    if (hint(d(n), 'source') === 'true') return 0;
    if (hint(d(n), 'route') === 'true') return 1;
    const stage = Number(hint(d(n), 'stage'));
    return Number.isFinite(stage) && stage > 0 ? 1 + stage : 1;
  };
  const columns = new Map<number, CanvasNodeDocument[]>();
  for (const n of ingestion) columns.set(columnOf(n), [...(columns.get(columnOf(n)) ?? []), n]);
  let tallest = 1;
  for (const [c, members] of columns) {
    tallest = Math.max(tallest, members.length);
    members.forEach((n, i) => { out[n.id] = at(c * laneGaps.column, i * laneGaps.row); });
  }
  const below = tallest * laneGaps.row + laneGaps.lane;
  retrieval.forEach((n, i) => { out[n.id] = at(i * laneGaps.column, below); });
  return out;
}

/** The computed layout of a kind, or undefined for a flow (laid out by dagre). */
export function kindLayout(kind: CanvasKind, nodes: readonly CanvasNodeDocument[], edges: readonly CanvasEdgeDocument[], catalogue: Catalogue,
  settings: Record<string, unknown> | undefined, hubAt?: LayoutEntry): Positions | undefined {
  if (kind === 'agent') return agentLayout(nodes, catalogue, hubAt);
  if (kind === 'team') return teamLayout(nodes, edges, catalogue, typeof settings?.pattern === 'string' ? settings.pattern : undefined);
  if (kind === 'context') return contextLayout(nodes, catalogue);
  return undefined;
}
