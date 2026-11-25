import dagre from '@dagrejs/dagre';
import type { Edge } from '@xyflow/react';

import { CARD_HEIGHT, CARD_WIDTH, type CanvasNode } from './graph';

/**
 * Lays the top-level nodes out from left to right. The children of a container keep their place inside
 * it: a container is one box to the layout, sized by its style.
 */
export function layout(nodes: CanvasNode[], edges: Edge[]): CanvasNode[] {
  const graph = new dagre.graphlib.Graph();
  graph.setGraph({ rankdir: 'LR', nodesep: 32, ranksep: 72 });
  graph.setDefaultEdgeLabel(() => ({}));

  const topLevel = new Set<string>();
  for (const node of nodes) {
    if (node.parentId === undefined) {
      topLevel.add(node.id);
      graph.setNode(node.id, {
        width: typeof node.style?.width === 'number' ? node.style.width : CARD_WIDTH,
        height: typeof node.style?.height === 'number' ? node.style.height : CARD_HEIGHT,
      });
    }
  }
  for (const edge of edges) {
    if (topLevel.has(edge.source) && topLevel.has(edge.target)) {
      graph.setEdge(edge.source, edge.target);
    }
  }

  dagre.layout(graph);

  return nodes.map((node) => {
    if (!topLevel.has(node.id)) {
      return node;
    }
    const placed = graph.node(node.id);
    // The layout places centres; the canvas places top-left corners.
    return { ...node, position: { x: placed.x - placed.width / 2, y: placed.y - placed.height / 2 } };
  });
}
