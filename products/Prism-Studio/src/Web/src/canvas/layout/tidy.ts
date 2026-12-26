// "Tidy" (L10, section 6.5): dagre lays a graph out left to right. Run in a worker where there is one, so that a large canvas does not stall
// the page; the same function runs in the page otherwise. One undoable command applies the result.
import type { LayoutEntry } from '../document';

export interface TidyInput {
  nodes: { id: string; width: number; height: number }[];
  edges: { source: string; target: string }[];
}

export async function layoutGraph(input: TidyInput): Promise<Record<string, LayoutEntry>> {
  const { default: dagre } = await import('@dagrejs/dagre');
  const g = new dagre.graphlib.Graph();
  g.setGraph({ rankdir: 'LR', nodesep: 40, ranksep: 80 });
  g.setDefaultEdgeLabel(() => ({}));
  for (const n of input.nodes) g.setNode(n.id, { width: n.width, height: n.height });
  for (const e of input.edges) if (g.hasNode(e.source) && g.hasNode(e.target)) g.setEdge(e.source, e.target);
  dagre.layout(g);
  const out: Record<string, LayoutEntry> = {};
  for (const n of input.nodes) {
    const p = g.node(n.id) as { x: number; y: number } | undefined;
    // dagre gives centres; the canvas keeps corners, on the 8 px grid.
    if (p) out[n.id] = { x: Math.round((p.x - n.width / 2) / 8) * 8, y: Math.round((p.y - n.height / 2) / 8) * 8 };
  }
  return out;
}

export function tidy(input: TidyInput): Promise<Record<string, LayoutEntry>> {
  if (typeof Worker === 'undefined') return layoutGraph(input);
  return new Promise((resolve) => {
    const worker = new Worker(new URL('./tidy.worker.ts', import.meta.url), { type: 'module' });
    const done = (result: Record<string, LayoutEntry>) => { worker.terminate(); resolve(result); };
    worker.onmessage = (event: MessageEvent<Record<string, LayoutEntry>>) => done(event.data);
    worker.onerror = () => { worker.terminate(); void layoutGraph(input).then(resolve); };
    worker.postMessage(input);
  });
}
