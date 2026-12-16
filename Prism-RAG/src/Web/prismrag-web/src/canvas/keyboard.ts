import type { KeyboardEvent } from 'react';

import { cardSize } from './canvasSerializer';
import type { CanvasStore } from './canvasStore';
import type { StepNode } from './document';

/** How far Alt and an arrow key move a node; with Shift, four times as far. */
const step = 16;

/** The centre of a node in canvas coordinates; a child's position is relative to its container. */
function centre(node: StepNode, byId: ReadonlyMap<string, StepNode>): { x: number; y: number } {
  let x = node.position.x + (node.measured?.width ?? cardSize.width) / 2;
  let y = node.position.y + (node.measured?.height ?? cardSize.height) / 2;
  let parent = node.parentId === undefined ? undefined : byId.get(node.parentId);
  while (parent) {
    x += parent.position.x;
    y += parent.position.y;
    parent = parent.parentId === undefined ? undefined : byId.get(parent.parentId);
  }

  return { x, y };
}

/**
 * The nearest node in the direction of an arrow key: one that lies mainly in that direction, the closest of them, with
 * a penalty for being off the axis. Without a node in focus, the first node.
 */
export function nearest(
  nodes: readonly StepNode[],
  fromId: string | null,
  dx: number,
  dy: number,
): StepNode | undefined {
  const byId = new Map(nodes.map((node) => [node.id, node]));
  const from = fromId === null ? undefined : byId.get(fromId);
  if (!from) {
    return nodes[0];
  }

  const origin = centre(from, byId);
  let best: StepNode | undefined;
  let bestCost = Number.POSITIVE_INFINITY;
  for (const node of nodes) {
    if (node.id === from.id) {
      continue;
    }

    const target = centre(node, byId);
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

/** The remaining node closest to one that was removed, in any direction. */
export function closest(
  before: readonly StepNode[],
  removedId: string,
  remaining: readonly StepNode[],
): StepNode | undefined {
  const byId = new Map(before.map((node) => [node.id, node]));
  const removed = byId.get(removedId);
  if (!removed) {
    return undefined;
  }

  const origin = centre(removed, byId);
  const distance = (node: StepNode) => {
    const { x, y } = centre(node, byId);
    return Math.hypot(x - origin.x, y - origin.y);
  };
  return remaining.reduce<StepNode | undefined>(
    (best, node) => (best === undefined || distance(node) < distance(best) ? node : best),
    undefined,
  );
}

const arrows: Readonly<Record<string, readonly [number, number]>> = {
  ArrowLeft: [-1, 0],
  ArrowRight: [1, 0],
  ArrowUp: [0, -1],
  ArrowDown: [0, 1],
};

/**
 * Everything the canvas does without a pointer (design 08, section 4.3): the arrow keys move the focus from node to
 * node; Alt and an arrow key move the focused node (with Shift, four times as far); C starts a connection, the arrow
 * keys choose its target, Enter makes it and Escape cancels it; Enter opens the focused node's configuration; Delete
 * removes the selection; Control with D duplicates, with C and V copies and pastes, with Z and Shift+Z undoes and
 * redoes. It answers whether it handled the key.
 */
export function handleCanvasKey(store: CanvasStore, event: KeyboardEvent): boolean {
  const state = store.getState();
  const arrow = arrows[event.key];
  const command = event.ctrlKey || event.metaKey;
  const key = event.key.toLowerCase();
  const handled = (): true => {
    event.preventDefault();
    return true;
  };

  if (arrow) {
    const [dx, dy] = arrow;
    if (event.altKey && state.connectingFrom === null) {
      if (state.focusedId !== null) {
        const distance = event.shiftKey ? step * 4 : step;
        state.moveBy(state.focusedId, dx * distance, dy * distance);
      }
    } else {
      const target = nearest(state.nodes, state.focusedId, dx, dy);
      if (target) {
        state.focus(target.id);
      }
    }

    return handled();
  }

  if (state.connectingFrom !== null) {
    if (event.key === 'Enter' && state.focusedId !== null) {
      state.completeConnecting(state.focusedId);
      return handled();
    }

    if (event.key === 'Escape') {
      state.cancelConnecting();
      return handled();
    }

    return false;
  }

  if (command && key === 'z') {
    if (event.shiftKey) {
      state.redo();
    } else {
      state.undo();
    }

    return handled();
  }

  if (command && key === 'y') {
    state.redo();
    return handled();
  }

  if (command && key === 'd') {
    state.duplicate();
    return handled();
  }

  if (command && key === 'c') {
    state.copy();
    return handled();
  }

  if (command && key === 'v') {
    state.paste();
    return handled();
  }

  if (event.key === 'Delete' || event.key === 'Backspace') {
    // The focus moves on to the next node, which a key held down must not delete as well.
    if (!event.repeat) {
      state.deleteSelection();
    }

    return handled();
  }

  if (event.key === 'Enter' && state.focusedId !== null) {
    state.openConfig(state.focusedId);
    return handled();
  }

  if (event.key === 'Escape') {
    state.focus(null);
    return handled();
  }

  if (key === 'c' && !command && !event.altKey) {
    state.startConnecting();
    return handled();
  }

  return false;
}
