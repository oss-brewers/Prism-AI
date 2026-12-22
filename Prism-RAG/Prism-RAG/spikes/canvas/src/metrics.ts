/**
 * Counts how often each node and each edge renders. The measurement harness resets the counters, performs
 * one interaction and reads them back, which shows exactly what that interaction made the canvas render.
 */
export interface RenderCounters {
  nodes: Record<string, number>;
  edges: Record<string, number>;
}

declare global {
  interface Window {
    __renders: RenderCounters;
    __canvasReady?: number;
    __canvas?: unknown;
  }
}

window.__renders = { nodes: {}, edges: {} };

export function countNodeRender(id: string): void {
  window.__renders.nodes[id] = (window.__renders.nodes[id] ?? 0) + 1;
}

export function countEdgeRender(id: string): void {
  window.__renders.edges[id] = (window.__renders.edges[id] ?? 0) + 1;
}
