import {
  addEdge,
  type Connection,
  type Edge,
  type EdgeChangeset,
  type NodeChangeset,
  type XYPosition,
} from '@xyflow/react';
import { create } from 'zustand';

import type { CanvasNode } from './graph';

/**
 * One undoable step on the canvas document. A step is stored as what changed, not as a copy of the
 * document, so the history of a long editing session stays small.
 */
export type Patch =
  | { kind: 'move'; moves: { id: string; from: XYPosition; to: XYPosition }[] }
  | { kind: 'add'; nodes: CanvasNode[]; edges: Edge[] }
  | { kind: 'remove'; nodes: CanvasNode[]; edges: Edge[] };

export interface CanvasState {
  nodes: CanvasNode[];
  edges: Edge[];
  /** The node the keyboard acts on. It is also the selected node. */
  focusedId: string | null;
  /** When set, the keyboard is choosing the target of a connection that starts at this node. */
  connectingFrom: string | null;
  /** What a screen reader is told after a keyboard action. */
  announcement: string;
  undoStack: Patch[];
  redoStack: Patch[];

  load: (nodes: CanvasNode[], edges: Edge[]) => void;
  onNodesChange: (changes: NodeChangeset<CanvasNode>) => void;
  onEdgesChange: (changes: EdgeChangeset<Edge>) => void;
  connect: (connection: Connection) => void;
  focus: (id: string | null) => void;
  moveFocused: (dx: number, dy: number) => void;
  startConnecting: () => void;
  completeConnecting: (targetId: string) => void;
  cancelConnecting: () => void;
  removeFocused: () => void;
  duplicateFocused: () => void;
  undo: () => void;
  redo: () => void;
}

/** Where each dragged node stood when its drag began, so that one drag becomes one undo step. */
const dragStarts = new Map<string, XYPosition>();

function invert(patch: Patch): Patch {
  switch (patch.kind) {
    case 'move':
      return { kind: 'move', moves: patch.moves.map((move) => ({ id: move.id, from: move.to, to: move.from })) };
    case 'add':
      return { kind: 'remove', nodes: patch.nodes, edges: patch.edges };
    case 'remove':
      return { kind: 'add', nodes: patch.nodes, edges: patch.edges };
  }
}

/**
 * Applies a patch. Nodes and edges that the patch does not touch keep their identity, which is what lets
 * the graph library skip them when it renders.
 */
function apply(state: Pick<CanvasState, 'nodes' | 'edges'>, patch: Patch): Pick<CanvasState, 'nodes' | 'edges'> {
  switch (patch.kind) {
    case 'move': {
      const targets = new Map(patch.moves.map((move) => [move.id, move.to]));
      return {
        nodes: state.nodes.map((node) => (targets.has(node.id) ? { ...node, position: targets.get(node.id)! } : node)),
        edges: state.edges,
      };
    }
    case 'add':
      return { nodes: [...state.nodes, ...patch.nodes], edges: [...state.edges, ...patch.edges] };
    case 'remove': {
      const nodeIds = new Set(patch.nodes.map((node) => node.id));
      const edgeIds = new Set(patch.edges.map((edge) => edge.id));
      return {
        nodes: state.nodes.filter((node) => !nodeIds.has(node.id)),
        edges: state.edges.filter((edge) => !edgeIds.has(edge.id)),
      };
    }
  }
}

function select(nodes: CanvasNode[], id: string | null): CanvasNode[] {
  return nodes.map((node) =>
    Boolean(node.selected) === (node.id === id) ? node : { ...node, selected: node.id === id },
  );
}

export const useCanvas = create<CanvasState>((set, get) => {
  /** Applies a patch as a new step: it goes on the undo stack, and what could be redone is forgotten. */
  const commit = (patch: Patch, announcement: string): void => {
    set((state) => ({ ...apply(state, patch), undoStack: [...state.undoStack, patch], redoStack: [], announcement }));
  };

  return {
    nodes: [],
    edges: [],
    focusedId: null,
    connectingFrom: null,
    announcement: '',
    undoStack: [],
    redoStack: [],

    load: (nodes, edges) => {
      dragStarts.clear();
      set({ nodes, edges, focusedId: null, connectingFrom: null, announcement: '', undoStack: [], redoStack: [] });
    },

    onNodesChange: (changes) => {
      const before = get().nodes;
      const finished: { id: string; from: XYPosition; to: XYPosition }[] = [];

      for (const change of changes) {
        if (change.type !== 'position') {
          continue;
        }
        const node = before.find((candidate) => candidate.id === change.id);
        if (node === undefined) {
          continue;
        }
        if (change.dragging === true && !dragStarts.has(change.id)) {
          dragStarts.set(change.id, node.position);
        }
        if (change.dragging === false && dragStarts.has(change.id)) {
          finished.push({ id: change.id, from: dragStarts.get(change.id)!, to: change.position ?? node.position });
          dragStarts.delete(change.id);
        }
      }

      // While a node is dragged its position changes on every pointer move; only the end of the drag is a step.
      const moved = finished.filter((move) => move.from.x !== move.to.x || move.from.y !== move.to.y);
      set((state) => ({
        nodes: changes.applyTo(state.nodes),
        ...(moved.length > 0
          ? { undoStack: [...state.undoStack, { kind: 'move', moves: moved } satisfies Patch], redoStack: [] }
          : {}),
      }));
    },

    onEdgesChange: (changes) => {
      set((state) => ({ edges: changes.applyTo(state.edges) }));
    },

    connect: (connection) => {
      const { edges } = get();
      const next = addEdge({ ...connection, type: 'counting' }, edges);
      const added = next.filter((edge) => !edges.includes(edge));
      if (added.length > 0) {
        commit({ kind: 'add', nodes: [], edges: added }, `Connected ${connection.source} to ${connection.target}.`);
      } else {
        set({ announcement: `${connection.source} and ${connection.target} are already connected.` });
      }
    },

    focus: (id) => {
      set((state) => ({ focusedId: id, nodes: select(state.nodes, id) }));
    },

    moveFocused: (dx, dy) => {
      const { focusedId, nodes } = get();
      const node = nodes.find((candidate) => candidate.id === focusedId);
      if (node !== undefined) {
        const to = { x: node.position.x + dx, y: node.position.y + dy };
        commit({ kind: 'move', moves: [{ id: node.id, from: node.position, to }] }, `Moved ${node.data.title}.`);
      }
    },

    startConnecting: () => {
      const { focusedId, nodes } = get();
      const node = nodes.find((candidate) => candidate.id === focusedId);
      if (node !== undefined) {
        set({
          connectingFrom: node.id,
          announcement: `Connecting from ${node.data.title}. Choose a target with the arrow keys and press Enter, or Escape to cancel.`,
        });
      }
    },

    completeConnecting: (targetId) => {
      const { connectingFrom } = get();
      if (connectingFrom !== null && connectingFrom !== targetId) {
        get().connect({ source: connectingFrom, target: targetId, sourceHandle: null, targetHandle: null });
      }
      set({ connectingFrom: null });
    },

    cancelConnecting: () => {
      set({ connectingFrom: null, announcement: 'Connecting cancelled.' });
    },

    removeFocused: () => {
      const { focusedId, nodes, edges } = get();
      const node = nodes.find((candidate) => candidate.id === focusedId);
      if (node === undefined) {
        return;
      }
      // A container goes with its children, and every node with the edges that touch it.
      const removed = nodes.filter((candidate) => candidate.id === node.id || candidate.parentId === node.id);
      const ids = new Set(removed.map((candidate) => candidate.id));
      commit(
        { kind: 'remove', nodes: removed, edges: edges.filter((edge) => ids.has(edge.source) || ids.has(edge.target)) },
        `Deleted ${node.data.title}.`,
      );
      set({ focusedId: null });
    },

    duplicateFocused: () => {
      const { focusedId, nodes } = get();
      const node = nodes.find((candidate) => candidate.id === focusedId);
      if (node === undefined || node.type === 'container') {
        return;
      }
      const copy: CanvasNode = {
        ...node,
        id: `${node.id}-copy-${get().undoStack.length}`,
        position: { x: node.position.x + 32, y: node.position.y + 32 },
        selected: false,
        data: { ...node.data, title: `${node.data.title} (copy)` },
      };
      commit({ kind: 'add', nodes: [copy], edges: [] }, `Duplicated ${node.data.title}.`);
      get().focus(copy.id);
    },

    undo: () => {
      const { undoStack } = get();
      const patch = undoStack.at(-1);
      if (patch !== undefined) {
        set((state) => ({
          ...apply(state, invert(patch)),
          undoStack: state.undoStack.slice(0, -1),
          redoStack: [...state.redoStack, patch],
          announcement: 'Undone.',
        }));
      }
    },

    redo: () => {
      const { redoStack } = get();
      const patch = redoStack.at(-1);
      if (patch !== undefined) {
        set((state) => ({
          ...apply(state, patch),
          redoStack: state.redoStack.slice(0, -1),
          undoStack: [...state.undoStack, patch],
          announcement: 'Redone.',
        }));
      }
    },
  };
});
