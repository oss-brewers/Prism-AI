import type { EdgeChangeset, NodeChangeset, XYPosition } from '@xyflow/react';
import { createContext, useContext } from 'react';
import { useStore } from 'zustand';
import { createStore, type StoreApi } from 'zustand/vanilla';

import { defaultConfig, exhaustedTypes, isContainer } from './catalogue';
import { canvasToDocument, cardSize, containerSize, dragHandleClass, type CanvasContent } from './canvasSerializer';
import { closest } from './keyboard';
import { checkConnection, type ConnectionRequest, type ConnectionVerdict } from './connection';
import {
  defaultPort,
  edgeId,
  reservedIds,
  type CanvasDocument,
  type CanvasKind,
  type CanvasVariables,
  type ChecklistItem,
  type LinkEdge,
  type NodeRunState,
  type NodeType,
  type StepNode,
} from './document';

/** One change of a node or an edge: what it was and what it is, absent before it was added or after it was removed. */
interface Change<T> {
  readonly before?: T | undefined;
  readonly after?: T | undefined;
  /** Where a removed item stood, so that undoing the removal puts it back there and the document is as it was. */
  readonly index?: number | undefined;
}

/**
 * One undoable step: what changed, not a copy of the document, so that a long session's history stays small. A patch is
 * inverted to undo it.
 */
export interface Patch {
  readonly nodes: readonly Change<StepNode>[];
  readonly edges: readonly Change<LinkEdge>[];
}

/** What a screen reader is told after an action, as a key of the canvas's resources and its values. */
export interface Announcement {
  readonly key: string;
  readonly values?: Readonly<Record<string, string>>;
  /** Counts up, so that the same message twice is announced twice. */
  readonly sequence: number;
}

/** What was copied: nodes with their children and the edges among them. */
interface Clipboard {
  readonly nodes: readonly StepNode[];
  readonly edges: readonly LinkEdge[];
}

export interface CanvasState extends CanvasContent {
  readonly catalogue: ReadonlyMap<string, NodeType>;
  /** The node the keyboard acts on; the selected node when one is selected alone. */
  readonly focusedId: string | null;
  /** When set, the keyboard is choosing the target of a connection that starts at this node. */
  readonly connectingFrom: string | null;
  /** The node whose configuration panel is open. */
  readonly configuringId: string | null;
  /** Counts the requests to open a configuration, so that the panel is shown again for the node already in it. */
  readonly configureRequests: number;
  readonly clipboard: Clipboard | null;
  readonly announcement: Announcement | null;
  readonly undoStack: readonly Patch[];
  readonly redoStack: readonly Patch[];
  /** Counts the changes of the document; the draft is dirty while it differs from the revision last saved. */
  readonly revision: number;
  readonly savedRevision: number;
  /** The server's checklist, shown as a list and as markers on the nodes. */
  readonly issues: readonly ChecklistItem[];
  /** Where each node of the run being watched stands, which the cards show (the run overlay). */
  readonly runStates: Readonly<Record<string, NodeRunState>>;

  load: (content: CanvasContent, catalogue?: ReadonlyMap<string, NodeType>) => void;
  setCatalogue: (catalogue: ReadonlyMap<string, NodeType>) => void;
  onNodesChange: (changes: NodeChangeset<StepNode>) => void;
  onEdgesChange: (changes: EdgeChangeset<LinkEdge>) => void;
  connect: (request: ConnectionRequest) => ConnectionVerdict;
  addNode: (typeId: string, options?: AddOptions) => string | undefined;
  removeNodes: (ids?: readonly string[]) => void;
  removeEdges: (ids: readonly string[]) => void;
  deleteSelection: () => void;
  duplicate: (ids?: readonly string[]) => void;
  copy: (ids?: readonly string[]) => void;
  paste: () => void;
  updateConfig: (id: string, config: Record<string, unknown>) => void;
  rename: (id: string, name: string) => void;
  moveBy: (id: string, dx: number, dy: number) => void;
  setPositions: (positions: ReadonlyMap<string, XYPosition>) => void;
  focus: (id: string | null) => void;
  startConnecting: () => void;
  completeConnecting: (targetId: string) => void;
  cancelConnecting: () => void;
  openConfig: (id: string | null) => void;
  undo: () => void;
  redo: () => void;
  markSaved: (revision: number) => void;
  /** Marks the canvas as changed, so that it is saved: after a version is loaded in place of the draft. */
  markDirty: () => void;
  setIssues: (issues: readonly ChecklistItem[]) => void;
  setRunStates: (states: Readonly<Record<string, NodeRunState>>) => void;
  announce: (key: string, values?: Readonly<Record<string, string>>) => void;
  /** The canvas as the server's document. */
  document: () => CanvasDocument;
}

/** Where a new node goes and what it is connected from. */
export interface AddOptions {
  readonly position?: XYPosition;
  /** The container whose body it joins. */
  readonly parentId?: string;
  /** The output port it is connected from, when it is added from a handle's menu. */
  readonly from?: { readonly source: string; readonly port?: string };
}

export type CanvasStore = StoreApi<CanvasState>;

/** How far a pasted or duplicated node lands from its original. */
const pasteOffset = 32;

function invert(patch: Patch): Patch {
  return {
    nodes: patch.nodes.map(({ before, after, index }) => ({ before: after, after: before, index })),
    edges: patch.edges.map(({ before, after, index }) => ({ before: after, after: before, index })),
  };
}

function depthOf(node: StepNode, byId: ReadonlyMap<string, StepNode>): number {
  let depth = 0;
  let current = node.parentId === undefined ? undefined : byId.get(node.parentId);
  while (current) {
    depth += 1;
    current = current.parentId === undefined ? undefined : byId.get(current.parentId);
  }

  return depth;
}

/**
 * Applies the changes of a patch. Nodes and edges it does not touch keep their identity, which is what lets the graph
 * library skip them when it renders; a changed node keeps what the library and the selection gave it.
 */
function applyChanges<T extends { readonly id: string; readonly selected?: boolean }>(
  items: readonly T[],
  changes: readonly Change<T>[],
): T[] {
  if (changes.length === 0) {
    return items as T[];
  }

  const replaced = new Map<string, T | undefined>();
  const added: T[] = [];
  const restored: { item: T; index: number }[] = [];
  for (const { before, after, index } of changes) {
    if (before) {
      replaced.set(before.id, after);
    } else if (after && index !== undefined) {
      restored.push({ item: after, index });
    } else if (after) {
      added.push(after);
    }
  }

  const next: T[] = [];
  for (const item of items) {
    if (!replaced.has(item.id)) {
      next.push(item);
      continue;
    }

    const after = replaced.get(item.id);
    if (after) {
      next.push({ ...item, ...after, selected: item.selected });
    }
  }

  // What a removal took out goes back where it stood, the lowest place first so that each lands at its own.
  for (const { item, index } of restored.sort((left, right) => left.index - right.index)) {
    next.splice(Math.min(index, next.length), 0, item);
  }

  return [...next, ...added];
}

function applyPatch(state: Pick<CanvasState, 'nodes' | 'edges'>, patch: Patch): Pick<CanvasState, 'nodes' | 'edges'> {
  let nodes = applyChanges(state.nodes, patch.nodes);
  // A container comes before its children: the graph library requires it. The sort is stable, and needed only when an
  // added child stands before its container.
  const places = new Map(nodes.map((node, index) => [node.id, index]));
  if (nodes.some((node, index) => node.parentId !== undefined && (places.get(node.parentId) ?? -1) > index)) {
    const byId = new Map(nodes.map((node) => [node.id, node]));
    nodes = [...nodes].sort((left, right) => depthOf(left, byId) - depthOf(right, byId));
  }

  return { nodes, edges: applyChanges(state.edges, patch.edges) };
}

/** A node id that no node has: readable, from the type, because references name it (`{{retrieval.content}}`). */
export function newNodeId(typeId: string, taken: ReadonlySet<string>): string {
  let base = typeId.replace(/[^A-Za-z0-9_]/g, '_').replace(/^(?=\d)/, 'n_') || 'node';
  if (reservedIds.has(base)) {
    base = `${base}_node`;
  }

  if (!taken.has(base)) {
    return base;
  }

  let counter = 2;
  while (taken.has(`${base}_${counter}`)) {
    counter += 1;
  }

  return `${base}_${counter}`;
}

/** A child stays below its container's header, which it must not cover. */
function clampChild(position: XYPosition): XYPosition {
  return { x: Math.max(0, position.x), y: Math.max(containerSize.header, position.y) };
}

/** The ids and every node inside them, at any depth. */
function withDescendants(nodes: readonly StepNode[], ids: ReadonlySet<string>): Set<string> {
  const all = new Set(ids);
  let grew = true;
  while (grew) {
    grew = false;
    for (const node of nodes) {
      if (node.parentId !== undefined && all.has(node.parentId) && !all.has(node.id)) {
        all.add(node.id);
        grew = true;
      }
    }
  }

  return all;
}

/** Rewrites the references `{{old.…}}` of a configuration to a copied node's new id. */
function remapReferences(config: Record<string, unknown>, ids: ReadonlyMap<string, string>): Record<string, unknown> {
  let text = JSON.stringify(config);
  for (const [from, to] of ids) {
    const escaped = from.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    text = text.replace(new RegExp(`(\\{\\{\\s*)${escaped}(?=[.\\s}])`, 'g'), `$1${to}`);
  }

  return JSON.parse(text) as Record<string, unknown>;
}

function selectOnly<T extends { readonly id: string; readonly selected?: boolean }>(
  items: readonly T[],
  ids: ReadonlySet<string>,
): T[] {
  const next = items.map((item) => {
    const selected = ids.has(item.id);
    return Boolean(item.selected) === selected ? item : { ...item, selected };
  });
  // Unchanged, the same array, so that nothing renders again.
  return next.every((item, index) => item === items[index]) ? (items as T[]) : next;
}

const emptyContent: CanvasContent = {
  kind: 'agent',
  schemaVersion: '1.0',
  variables: undefined,
  extra: {},
  nodes: [],
  edges: [],
};

/** Creates the store of one editor: the canvas document is its single source of truth. */
export function createCanvasStore(
  content: CanvasContent = emptyContent,
  catalogue: ReadonlyMap<string, NodeType> = new Map(),
): CanvasStore {
  /** Where each dragged node stood when its drag began, so that one drag becomes one undo step. */
  const dragStarts = new Map<string, StepNode>();

  return createStore<CanvasState>((set, get) => {
    let sequence = 0;
    const announcement = (key: string, values?: Readonly<Record<string, string>>): Announcement => {
      sequence += 1;
      return { key, ...(values ? { values } : {}), sequence };
    };

    const nameOf = (id: string): string => {
      const node = get().nodes.find((candidate) => candidate.id === id);
      return (
        node?.data.name ?? (node ? (get().catalogue.get(node.data.nodeType)?.displayName ?? node.data.nodeType) : id)
      );
    };

    /** Applies a patch as a new step: it goes on the undo stack, and what could be redone is forgotten. */
    const commit = (patch: Patch, key: string, values?: Readonly<Record<string, string>>): void => {
      if (patch.nodes.length === 0 && patch.edges.length === 0) {
        return;
      }

      set((state) => ({
        ...applyPatch(state, patch),
        undoStack: [...state.undoStack, patch],
        redoStack: [],
        revision: state.revision + 1,
        announcement: announcement(key, values),
      }));
    };

    const targetsOf = (ids: readonly string[] | undefined): string[] => {
      if (ids) {
        return [...ids];
      }

      const { nodes, focusedId } = get();
      const selected = nodes.filter((node) => node.selected).map((node) => node.id);
      return selected.length > 0 ? selected : focusedId ? [focusedId] : [];
    };

    /** The nodes copied with their children and the edges among them. */
    const clipOf = (ids: readonly string[]): Clipboard => {
      const { nodes, edges } = get();
      const all = withDescendants(nodes, new Set(ids));
      return {
        nodes: nodes.filter((node) => all.has(node.id)),
        edges: edges.filter((edge) => all.has(edge.source) && all.has(edge.target)),
      };
    };

    /** Adds copies of nodes under new ids, a little away from the originals, and selects them. */
    const insertCopies = (clip: Clipboard): void => {
      const { nodes } = get();
      const taken = new Set(nodes.map((node) => node.id));
      const ids = new Map<string, string>();
      for (const node of clip.nodes) {
        const id = newNodeId(node.data.nodeType, taken);
        taken.add(id);
        ids.set(node.id, id);
      }

      const idOf = (id: string): string => ids.get(id) ?? id;

      const existing = new Set(nodes.map((node) => node.id));
      const copies = clip.nodes.map((node): StepNode => {
        const copiedParent = node.parentId === undefined ? undefined : ids.get(node.parentId);
        const parentId =
          copiedParent ?? (node.parentId !== undefined && existing.has(node.parentId) ? node.parentId : undefined);
        const moved = copiedParent === undefined;
        // A copy is placed afresh: it takes neither the original's container, nor its selection, nor its measured size.
        const rest: Partial<StepNode> = { ...node };
        delete rest.parentId;
        delete rest.extent;
        delete rest.selected;
        delete rest.measured;
        return {
          ...rest,
          id: idOf(node.id),
          type: node.type,
          position: moved ? { x: node.position.x + pasteOffset, y: node.position.y + pasteOffset } : node.position,
          data: { ...node.data, config: remapReferences(node.data.config, ids) },
          ...(parentId === undefined ? {} : { parentId, extent: 'parent' as const }),
        };
      });
      const links = clip.edges.map((edge): LinkEdge => {
        const source = idOf(edge.source);
        const target = idOf(edge.target);
        return {
          ...edge,
          id: edgeId(source, edge.sourceHandle ?? defaultPort, target),
          source,
          target,
          selected: false,
        };
      });
      commit({ nodes: copies.map((after) => ({ after })), edges: links.map((after) => ({ after })) }, 'pasted', {
        count: String(copies.length),
      });
      const pasted = new Set(copies.map((node) => node.id));
      set((state) => ({
        nodes: selectOnly(state.nodes, pasted),
        focusedId: copies[0]?.id ?? state.focusedId,
      }));
    };

    return {
      ...content,
      catalogue,
      focusedId: null,
      connectingFrom: null,
      configuringId: null,
      configureRequests: 0,
      clipboard: null,
      announcement: null,
      undoStack: [],
      redoStack: [],
      revision: 0,
      savedRevision: 0,
      issues: [],
      runStates: {},

      load: (next, nextCatalogue) => {
        dragStarts.clear();
        set((state) => ({
          ...next,
          catalogue: nextCatalogue ?? state.catalogue,
          focusedId: null,
          connectingFrom: null,
          configuringId: null,
          announcement: null,
          undoStack: [],
          redoStack: [],
          revision: 0,
          savedRevision: 0,
        }));
      },

      setCatalogue: (next) => {
        set({ catalogue: next });
      },

      onNodesChange: (changes) => {
        // The editor deletes through its own commands, as one undoable step with the edges.
        for (const removal of changes.getByType('remove')) {
          changes.remove(removal);
        }

        const before = new Map(get().nodes.map((node) => [node.id, node]));
        const finished: Change<StepNode>[] = [];
        for (const change of changes.getByType('position')) {
          const node = before.get(change.id);
          if (!node) {
            continue;
          }

          if (node.parentId !== undefined && change.position) {
            change.position = clampChild(change.position);
          }

          if (change.dragging === true && !dragStarts.has(change.id)) {
            dragStarts.set(change.id, node);
          }

          const start = dragStarts.get(change.id);
          if (change.dragging === false && start) {
            dragStarts.delete(change.id);
            const to = change.position ?? node.position;
            if (to.x !== start.position.x || to.y !== start.position.y) {
              finished.push({ before: { ...node, position: start.position }, after: { ...node, position: to } });
            }
          }
        }

        const selected = changes.getByType('select');
        set((state) => {
          const nodes = changes.applyTo(state.nodes);
          const chosen = nodes.filter((node) => node.selected);
          return {
            nodes,
            ...(selected.length > 0
              ? { focusedId: chosen.length === 1 ? (chosen[0]?.id ?? null) : state.focusedId }
              : {}),
            ...(finished.length > 0
              ? {
                  undoStack: [...state.undoStack, { nodes: finished, edges: [] }],
                  redoStack: [],
                  revision: state.revision + 1,
                }
              : {}),
          };
        });
      },

      onEdgesChange: (changes) => {
        for (const removal of changes.getByType('remove')) {
          changes.remove(removal);
        }

        set((state) => ({ edges: changes.applyTo(state.edges) }));
      },

      connect: (request) => {
        const { nodes, edges, catalogue: types } = get();
        const verdict = checkConnection(nodes, edges, types, request);
        if (!verdict.ok) {
          set({
            announcement: announcement(`refused.${verdict.reason}`, {
              source: nameOf(request.source),
              target: nameOf(request.target),
            }),
          });
          return verdict;
        }

        const port = request.sourceHandle ?? defaultPort;
        const edge: LinkEdge = {
          id: edgeId(request.source, port, request.target),
          source: request.source,
          target: request.target,
          sourceHandle: port,
          targetHandle: null,
          data: {},
        };
        commit({ nodes: [], edges: [{ after: edge }] }, 'connected', {
          source: nameOf(request.source),
          target: nameOf(request.target),
        });
        return verdict;
      },

      addNode: (typeId, options = {}) => {
        const { nodes, kind, catalogue: types } = get();
        const type = types.get(typeId);
        if (
          exhaustedTypes(
            kind,
            nodes.map((node) => node.data.nodeType),
          )(typeId)
        ) {
          set({ announcement: announcement('refused.exhausted', { type: type?.displayName ?? typeId }) });
          return undefined;
        }

        const id = newNodeId(typeId, new Set(nodes.map((node) => node.id)));
        const from = options.from;
        const source = from ? nodes.find((node) => node.id === from.source) : undefined;
        const parentId = options.parentId ?? source?.parentId;
        const fallback = source
          ? { x: source.position.x + cardSize.width + 80, y: source.position.y }
          : { x: 0, y: nodes.filter((node) => node.parentId === parentId).length * (cardSize.height + 32) };
        const position = options.position ?? fallback;
        const container = isContainer(type);
        const node: StepNode = {
          id,
          type: container ? 'container' : 'step',
          position: parentId === undefined ? position : clampChild(position),
          data: { nodeType: typeId, config: defaultConfig(type), ...(container ? { hasBody: true } : {}) },
          ...(parentId === undefined ? {} : { parentId, extent: 'parent' as const }),
          ...(container
            ? { dragHandle: `.${dragHandleClass}`, style: { width: containerSize.width, height: containerSize.height } }
            : {}),
        };

        const edges: Change<LinkEdge>[] = [];
        if (source) {
          const port = from?.port ?? defaultPort;
          const verdict = checkConnection([...nodes, node], get().edges, types, {
            source: source.id,
            target: id,
            sourceHandle: port,
          });
          if (verdict.ok) {
            edges.push({
              after: {
                id: edgeId(source.id, port, id),
                source: source.id,
                target: id,
                sourceHandle: port,
                targetHandle: null,
                data: {},
              },
            });
          }
        }

        commit({ nodes: [{ after: node }], edges }, 'added', { name: type?.displayName ?? typeId });
        set((state) => ({ nodes: selectOnly(state.nodes, new Set([id])), focusedId: id }));
        return id;
      },

      removeNodes: (ids) => {
        const targets = targetsOf(ids);
        if (targets.length === 0) {
          return;
        }

        const { nodes, edges } = get();
        const all = withDescendants(nodes, new Set(targets));
        const label = targets.length === 1 ? nameOf(targets[0] ?? '') : String(targets.length);
        commit(
          {
            nodes: nodes.flatMap((before, index) => (all.has(before.id) ? [{ before, index }] : [])),
            edges: edges.flatMap((before, index) =>
              all.has(before.source) || all.has(before.target) ? [{ before, index }] : [],
            ),
          },
          targets.length === 1 ? 'removed' : 'removedMany',
          { name: label },
        );
        set((state) => ({
          focusedId: state.focusedId !== null && all.has(state.focusedId) ? null : state.focusedId,
          configuringId: state.configuringId !== null && all.has(state.configuringId) ? null : state.configuringId,
        }));
      },

      removeEdges: (ids) => {
        const chosen = new Set(ids);
        commit(
          {
            nodes: [],
            edges: get().edges.flatMap((before, index) => (chosen.has(before.id) ? [{ before, index }] : [])),
          },
          'disconnected',
        );
      },

      deleteSelection: () => {
        const { nodes, edges, focusedId } = get();
        const selectedNodes = nodes.filter((node) => node.selected).map((node) => node.id);
        const selectedEdges = edges.filter((edge) => edge.selected).map((edge) => edge.id);
        if (selectedNodes.length > 0 || focusedId !== null) {
          get().removeNodes(selectedNodes.length > 0 ? selectedNodes : undefined);

          // The keyboard goes on from the node closest to the one that had the focus, and the view follows it: it would
          // otherwise stay on an empty place (D-R1-92). What was announced stays the removal.
          if (focusedId !== null && get().focusedId === null) {
            const next = closest(nodes, focusedId, get().nodes)?.id ?? null;
            set((state) => ({
              focusedId: next,
              nodes: selectOnly(state.nodes, new Set(next === null ? [] : [next])),
            }));
          }
        } else if (selectedEdges.length > 0) {
          get().removeEdges(selectedEdges);
        }
      },

      duplicate: (ids) => {
        const targets = targetsOf(ids);
        if (targets.length > 0) {
          insertCopies(clipOf(targets));
        }
      },

      copy: (ids) => {
        const targets = targetsOf(ids);
        if (targets.length > 0) {
          const clip = clipOf(targets);
          set({ clipboard: clip, announcement: announcement('copied', { count: String(clip.nodes.length) }) });
        }
      },

      paste: () => {
        const { clipboard } = get();
        if (clipboard) {
          insertCopies(clipboard);
        }
      },

      updateConfig: (id, config) => {
        const node = get().nodes.find((candidate) => candidate.id === id);
        if (node) {
          commit(
            { nodes: [{ before: node, after: { ...node, data: { ...node.data, config } } }], edges: [] },
            'configured',
            {
              name: nameOf(id),
            },
          );
        }
      },

      rename: (id, name) => {
        const node = get().nodes.find((candidate) => candidate.id === id);
        if (node && node.data.name !== name) {
          commit(
            { nodes: [{ before: node, after: { ...node, data: { ...node.data, name } } }], edges: [] },
            'renamed',
            { name },
          );
        }
      },

      moveBy: (id, dx, dy) => {
        const node = get().nodes.find((candidate) => candidate.id === id);
        if (node) {
          const to = { x: node.position.x + dx, y: node.position.y + dy };
          const position = node.parentId === undefined ? to : clampChild(to);
          commit({ nodes: [{ before: node, after: { ...node, position } }], edges: [] }, 'moved', { name: nameOf(id) });
        }
      },

      setPositions: (positions) => {
        const changes = get().nodes.flatMap((node) => {
          const to = positions.get(node.id);
          return to !== undefined && (to.x !== node.position.x || to.y !== node.position.y)
            ? [{ before: node, after: { ...node, position: to } }]
            : [];
        });
        commit({ nodes: changes, edges: [] }, 'arranged');
      },

      focus: (id) => {
        set((state) => ({
          focusedId: id,
          nodes: selectOnly(state.nodes, new Set(id === null ? [] : [id])),
          ...(id === null ? {} : { announcement: announcement('focused', { name: nameOf(id) }) }),
        }));
      },

      startConnecting: () => {
        const { focusedId } = get();
        if (focusedId !== null) {
          set({ connectingFrom: focusedId, announcement: announcement('connecting', { name: nameOf(focusedId) }) });
        }
      },

      completeConnecting: (targetId) => {
        const { connectingFrom } = get();
        set({ connectingFrom: null });
        if (connectingFrom !== null) {
          get().connect({ source: connectingFrom, target: targetId, sourceHandle: defaultPort });
        }
      },

      cancelConnecting: () => {
        set({ connectingFrom: null, announcement: announcement('connectCancelled') });
      },

      openConfig: (id) => {
        set((state) => ({ configuringId: id, configureRequests: state.configureRequests + 1 }));
      },

      undo: () => {
        const patch = get().undoStack.at(-1);
        if (patch) {
          set((state) => ({
            ...applyPatch(state, invert(patch)),
            undoStack: state.undoStack.slice(0, -1),
            redoStack: [...state.redoStack, patch],
            revision: state.revision + 1,
            announcement: announcement('undone'),
          }));
        }
      },

      redo: () => {
        const patch = get().redoStack.at(-1);
        if (patch) {
          set((state) => ({
            ...applyPatch(state, patch),
            redoStack: state.redoStack.slice(0, -1),
            undoStack: [...state.undoStack, patch],
            revision: state.revision + 1,
            announcement: announcement('redone'),
          }));
        }
      },

      markSaved: (revision) => {
        set({ savedRevision: revision });
      },

      markDirty: () => {
        set((state) => ({ revision: state.revision + 1 }));
      },

      setIssues: (issues) => {
        set({ issues });
      },

      setRunStates: (runStates) => {
        set({ runStates });
      },

      announce: (key, values) => {
        set({ announcement: announcement(key, values) });
      },

      document: () => canvasToDocument(get()),
    };
  });
}

const CanvasStoreContext = createContext<CanvasStore | null>(null);

/** Gives the components of one editor its store. */
export const CanvasStoreProvider = CanvasStoreContext.Provider;

/** The editor's store itself, for commands that read it when they run rather than when they render. */
export function useCanvasStoreApi(): CanvasStore {
  const store = useContext(CanvasStoreContext);
  if (!store) {
    throw new Error('A canvas component is used outside its editor.');
  }

  return store;
}

/** Reads the editor's store through a narrow selector: a component renders again only when its own answer changes. */
export function useCanvas<T>(selector: (state: CanvasState) => T): T {
  return useStore(useCanvasStoreApi(), selector);
}

/** The kinds of canvas, for the components that differ by kind. */
export type { CanvasKind, CanvasVariables };
