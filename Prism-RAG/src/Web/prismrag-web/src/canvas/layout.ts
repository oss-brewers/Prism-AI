import dagre from '@dagrejs/dagre';
import type { XYPosition } from '@xyflow/react';

import { cardSize, containerSize } from './canvasSerializer';
import type { LinkEdge, StepNode } from './document';

function sizeOf(node: StepNode): { width: number; height: number } {
  const width = typeof node.style?.width === 'number' ? node.style.width : (node.measured?.width ?? cardSize.width);
  const height =
    typeof node.style?.height === 'number' ? node.style.height : (node.measured?.height ?? cardSize.height);
  return { width, height };
}

/** Lays one graph out from left to right; the layout places centres, the canvas top-left corners. */
function layoutGraph(
  nodes: readonly StepNode[],
  edges: readonly LinkEdge[],
  origin: XYPosition,
): Map<string, XYPosition> {
  const graph = new dagre.graphlib.Graph();
  graph.setGraph({ rankdir: 'LR', nodesep: 32, ranksep: 72 });
  graph.setDefaultEdgeLabel(() => ({}));
  const ids = new Set(nodes.map((node) => node.id));
  for (const node of nodes) {
    graph.setNode(node.id, sizeOf(node));
  }

  for (const edge of edges) {
    if (ids.has(edge.source) && ids.has(edge.target)) {
      graph.setEdge(edge.source, edge.target);
    }
  }

  dagre.layout(graph);
  const positions = new Map<string, XYPosition>();
  for (const node of nodes) {
    // The layout's own type of a node is loose; what it placed is a box: its centre and its size.
    const placed = graph.node(node.id) as { x: number; y: number; width: number; height: number };
    positions.set(node.id, {
      x: Math.round(origin.x + placed.x - placed.width / 2),
      y: Math.round(origin.y + placed.y - placed.height / 2),
    });
  }

  return positions;
}

/**
 * The automatic layout (design 08, section 4.3): the canvas's nodes from left to right, a container as one box among
 * them, and each container's body laid out inside it, under its header.
 */
export function autoLayout(nodes: readonly StepNode[], edges: readonly LinkEdge[]): Map<string, XYPosition> {
  const groups = new Map<string | undefined, StepNode[]>();
  for (const node of nodes) {
    groups.set(node.parentId, [...(groups.get(node.parentId) ?? []), node]);
  }

  const positions = new Map<string, XYPosition>();
  for (const [parentId, members] of groups) {
    const origin = parentId === undefined ? { x: 0, y: 0 } : { x: 0, y: containerSize.header };
    for (const [id, position] of layoutGraph(members, edges, origin)) {
      positions.set(id, position);
    }
  }

  // Inside a container the layout starts at its padding: the smallest coordinates of its body move there.
  for (const [parentId, members] of groups) {
    if (parentId === undefined || members.length === 0) {
      continue;
    }

    const placed = members.flatMap((member) => {
      const position = positions.get(member.id);
      return position ? [{ id: member.id, position }] : [];
    });
    const left = Math.min(...placed.map((member) => member.position.x));
    const top = Math.min(...placed.map((member) => member.position.y));
    for (const { id, position } of placed) {
      positions.set(id, { x: position.x - left + 16, y: position.y - top + containerSize.header + 16 });
    }
  }

  return positions;
}
