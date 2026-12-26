// Reach (L03, section 2.3): a reference from N to M is in reach when M has completed on every path to N, which is dominance. Dominators by
// Cooper, Harvey and Kennedy's iterative algorithm over the graph from its entry.
import type { CanvasGraphDocument } from './document';

export interface Graph {
  nodes: string[];
  successors: Map<string, string[]>;
  predecessors: Map<string, string[]>;
}

export function graphOf(document: CanvasGraphDocument): Graph {
  const nodes = document.nodes.map((n) => n.id);
  const known = new Set(nodes);
  const successors = new Map(nodes.map((n) => [n, [] as string[]]));
  const predecessors = new Map(nodes.map((n) => [n, [] as string[]]));
  for (const e of document.edges) {
    if (!known.has(e.from) || !known.has(e.to)) continue;
    successors.get(e.from)!.push(e.to);
    predecessors.get(e.to)!.push(e.from);
  }
  return { nodes, successors, predecessors };
}

export function reachableFrom(graph: Graph, start: string): Set<string> {
  const seen = new Set<string>();
  const stack = [start];
  while (stack.length > 0) {
    const n = stack.pop()!;
    if (seen.has(n) || !graph.successors.has(n)) continue;
    seen.add(n);
    stack.push(...graph.successors.get(n)!);
  }
  return seen;
}

/** The immediate dominator of each node reachable from the entry. */
export function dominators(graph: Graph, entry: string): Map<string, string> {
  const order: string[] = [];
  const seen = new Set<string>();
  const visit = (n: string) => {
    seen.add(n);
    for (const s of graph.successors.get(n) ?? []) if (!seen.has(s)) visit(s);
    order.push(n);
  };
  if (graph.successors.has(entry)) visit(entry);
  const postIndex = new Map(order.map((n, i) => [n, i]));
  const reverse = [...order].reverse();
  const idom = new Map<string, string>([[entry, entry]]);
  const intersect = (a: string, b: string) => {
    let x = a;
    let y = b;
    while (x !== y) {
      while (postIndex.get(x)! < postIndex.get(y)!) x = idom.get(x)!;
      while (postIndex.get(y)! < postIndex.get(x)!) y = idom.get(y)!;
    }
    return x;
  };
  let changed = true;
  while (changed) {
    changed = false;
    for (const n of reverse) {
      if (n === entry) continue;
      const preds = (graph.predecessors.get(n) ?? []).filter((p) => idom.has(p));
      if (preds.length === 0) continue;
      let candidate = preds[0]!;
      for (const p of preds.slice(1)) candidate = intersect(p, candidate);
      if (idom.get(n) !== candidate) {
        idom.set(n, candidate);
        changed = true;
      }
    }
  }
  return idom;
}

/** Whether M dominates N. */
export function dominates(idom: Map<string, string>, m: string, n: string): boolean {
  if (!idom.has(n)) return false;
  let at = n;
  for (;;) {
    if (at === m) return true;
    const up = idom.get(at)!;
    if (up === at) return false;
    at = up;
  }
}

export type Reach = 'always' | 'sometimes' | 'never';

/** How a reference from `to` to `from` stands: always there, there on some paths, or never. */
export function reachOf(graph: Graph, idom: Map<string, string>, from: string, to: string): Reach {
  if (dominates(idom, from, to) && from !== to) return 'always';
  return reachableFrom(graph, from).has(to) && from !== to ? 'sometimes' : 'never';
}
