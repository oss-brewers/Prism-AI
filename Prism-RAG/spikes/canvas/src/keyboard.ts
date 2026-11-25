import type { KeyboardEvent } from 'react';

import type { CanvasNode } from './graph';
import { useCanvas } from './store';

const STEP = 16;

/** The centre of a node in canvas coordinates. A child's position is relative to its parent. */
function centre(node: CanvasNode, nodes: CanvasNode[]): { x: number; y: number } {
  const parent = node.parentId === undefined ? undefined : nodes.find((candidate) => candidate.id === node.parentId);
  const width = node.measured?.width ?? 220;
  const height = node.measured?.height ?? 112;
  return {
    x: node.position.x + (parent?.position.x ?? 0) + width / 2,
    y: node.position.y + (parent?.position.y ?? 0) + height / 2,
  };
}

/**
 * The nearest node in the direction of an arrow key. A node counts when it lies mainly in that direction;
 * among those, the closest wins, with a penalty for being off the axis.
 */
export function nearest(nodes: CanvasNode[], fromId: string | null, dx: number, dy: number): CanvasNode | undefined {
  const from = nodes.find((node) => node.id === fromId);
  if (from === undefined) {
    return nodes[0];
  }

  const origin = centre(from, nodes);
  let best: CanvasNode | undefined;
  let bestCost = Number.POSITIVE_INFINITY;

  for (const node of nodes) {
    if (node.id === from.id) {
      continue;
    }
    const target = centre(node, nodes);
    const along = (target.x - origin.x) * dx + (target.y - origin.y) * dy;
    const across = Math.abs((target.x - origin.x) * dy) + Math.abs((target.y - origin.y) * dx);
    if (along <= 0 || across > along * 2) {
      continue;
    }
    const cost = along + across * 2;
    if (cost < bestCost) {
      best = node;
      bestCost = cost;
    }
  }

  return best;
}

const arrows: Record<string, [number, number]> = {
  ArrowLeft: [-1, 0],
  ArrowRight: [1, 0],
  ArrowUp: [0, -1],
  ArrowDown: [0, 1],
};

/**
 * Everything the canvas can do without a pointer:
 * arrow keys move the focus from node to node; Alt and an arrow key move the focused node (with Shift, four
 * times as far); C starts a connection, the arrow keys choose its target, Enter makes it and Escape cancels;
 * Delete removes the node; Control+D duplicates it; Control+Z and Control+Shift+Z undo and redo.
 */
export function handleCanvasKey(event: KeyboardEvent): void {
  const state = useCanvas.getState();
  const arrow = arrows[event.key];
  const command = event.ctrlKey || event.metaKey;

  if (arrow !== undefined) {
    event.preventDefault();
    const [dx, dy] = arrow;
    if (event.altKey && state.connectingFrom === null) {
      const distance = event.shiftKey ? STEP * 4 : STEP;
      state.moveFocused(dx * distance, dy * distance);
    } else {
      const target = nearest(state.nodes, state.focusedId, dx, dy);
      if (target !== undefined) {
        state.focus(target.id);
      }
    }
    return;
  }

  if (state.connectingFrom !== null) {
    if (event.key === 'Enter' && state.focusedId !== null) {
      event.preventDefault();
      state.completeConnecting(state.focusedId);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      state.cancelConnecting();
    }
    return;
  }

  if (command && event.key.toLowerCase() === 'z') {
    event.preventDefault();
    if (event.shiftKey) {
      state.redo();
    } else {
      state.undo();
    }
  } else if (command && event.key.toLowerCase() === 'd') {
    event.preventDefault();
    state.duplicateFocused();
  } else if (event.key === 'Delete' || event.key === 'Backspace') {
    event.preventDefault();
    state.removeFocused();
  } else if (event.key.toLowerCase() === 'c' && !command) {
    event.preventDefault();
    state.startConnecting();
  }
}
