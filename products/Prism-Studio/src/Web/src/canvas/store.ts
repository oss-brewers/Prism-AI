// One store for each open canvas (L10, section 6.2): React Flow's nodes and edges, the document's other parts, the selection, and the commands
// with their patches. Anything that changes the document, and moves of nodes, is undoable; selection, focus and the panel are not.
// Consecutive edits of one field of one node within 800 ms are one patch, as is a drag; the history is bounded at 200; loading clears it.
// A store in a read-only mode refuses every command.
import { createContext, useContext } from 'react';
import { createStore, type StoreApi } from 'zustand/vanilla';
import { useStore } from 'zustand';
import { attachmentPort, defaultConfig, hubOf, outputPorts, visualType, type Catalogue } from './catalogue';
import { verdict, type ConnectionRequest, type Verdict } from './connect';
import { agentLayout } from './layout/kinds';
import { defaultPort, newNodeId, type CanvasDocument, type CanvasGraphDocument, type CanvasNodeDocument, type LayoutEntry } from './document';
import { edgeId, toDocument, toFlow, type DocumentBase, type LinkEdge, type StepNode } from './serializer';
import type { NodeRunState } from '@/lib/runState';
import type { Estimate } from './estimates';
import type { CanvasFinding } from './validation/validate';

export const historyBound = 200;
export const coalesceMs = 800;
export const copyFormat = 'application/x-prism-nodes+json';

interface Snapshot {
  nodes: StepNode[];
  edges: LinkEdge[];
  base: DocumentBase;
}

export interface Patch {
  label: string;
  before: Snapshot;
  after: Snapshot;
  key?: string;
  at: number;
}

export type ReadOnly = false | 'locked' | 'running' | 'narrow' | 'version';

export interface CanvasState extends Snapshot {
  catalogue: Catalogue;
  selection: ReadonlySet<string>;
  focused: string | null;
  configOpen: string | null;
  past: Patch[];
  future: Patch[];
  revision: number;
  /** Like revision, but a move leaves it: what reads the document's content (validation, estimates) follows this, not every drag step. */
  contentRevision: number;
  savedRevision: number;
  readOnly: ReadOnly;
  /** The client's findings (passes 1 to 4), and the server's last ones with the hash they are for (L10, section 6.8). */
  findings: CanvasFinding[];
  serverFindings: { forHash: string; items: CanvasFinding[] } | null;
  /** The last test run's record of each node, for the overlay (design 12, section 6.4); empty without one. */
  overlay: Readonly<Record<string, NodeRunState>>;
  /** Each node's estimated cost of a typical call (STU-CNV-8). */
  estimates: Readonly<Record<string, Estimate>>;

  document(): CanvasDocument;
  load(document: CanvasDocument): void;
  /** The whole document replaced, as one undoable change that is saved (a template applied, a device copy restored). */
  replaceDocument(document: CanvasDocument, label: string): void;
  setCatalogue(catalogue: Catalogue): void;
  addNode(typeId: string, position: LayoutEntry, options?: { name?: string }): string | null;
  insertOnEdge(typeId: string, edge: string, position: LayoutEntry): string | null;
  attach(typeId: string, position?: LayoutEntry): string | null;
  removeNodes(ids: readonly string[]): void;
  removeEdges(ids: readonly string[]): void;
  check(request: ConnectionRequest): Verdict;
  connect(request: ConnectionRequest): Verdict;
  duplicate(ids: readonly string[], offset?: LayoutEntry): string[];
  copy(ids: readonly string[]): string;
  paste(text: string, at?: LayoutEntry): string[];
  updateConfig(id: string, config: Record<string, unknown>, field?: string): void;
  rename(id: string, name: string): void;
  /** A container's body replaced as one undoable change (the body's own canvas, design 12, section 6.4). */
  updateBody(id: string, body: CanvasGraphDocument & { layout?: Record<string, LayoutEntry> }): void;
  setPositions(positions: Record<string, LayoutEntry>, coalesce?: string): void;
  moveBy(ids: readonly string[], dx: number, dy: number): void;
  updateSettings(settings: Record<string, unknown>): void;
  updateVariables(variables: CanvasDocument['variables']): void;
  undo(): void;
  redo(): void;
  select(ids: readonly string[]): void;
  focus(id: string | null): void;
  openConfig(id: string | null): void;
  /** Opens a step's panel with its name selected for typing (double-click to rename). */
  requestRename(id: string): void;
  /** Rises with each rename request; the panel selects the name when it changes. */
  renameRequest: number;
  markSaved(revision: number): void;
  setReadOnly(mode: ReadOnly): void;
  setFindings(findings: CanvasFinding[]): void;
  setServerFindings(findings: { forHash: string; items: CanvasFinding[] } | null): void;
  setOverlay(overlay: Readonly<Record<string, NodeRunState>>): void;
  setEstimates(estimates: Readonly<Record<string, Estimate>>): void;
}

export type CanvasStore = StoreApi<CanvasState>;

function snapshot(s: Snapshot): Snapshot {
  return { nodes: s.nodes, edges: s.edges, base: s.base };
}

/** Rewrites references among pasted nodes: `{{old.` becomes `{{new.` wherever a string holds one. */
function rewrite(value: unknown, ids: ReadonlyMap<string, string>): unknown {
  if (typeof value === 'string') {
    return value.replace(/\{\{\s*([A-Za-z][A-Za-z0-9_-]*)/g, (whole, id: string) => (ids.has(id) ? whole.replace(id, ids.get(id)!) : whole));
  }
  if (Array.isArray(value)) return value.map((v) => rewrite(v, ids));
  if (value !== null && typeof value === 'object') return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, rewrite(v, ids)]));
  return value;
}

export function createCanvasStore(document: CanvasDocument, catalogue: Catalogue, now: () => number = Date.now): CanvasStore {
  const initial = toFlow(document, catalogue);
  return createStore<CanvasState>()((set, get) => {
    /** Applies a change as one patch, or folds it into the last patch when its key matches within the coalescing window. */
    const change = (label: string, next: Partial<Snapshot>, key?: string): boolean => {
      const s = get();
      if (s.readOnly !== false) return false;
      const before = snapshot(s);
      const after = { ...before, ...next };
      const at = now();
      const last = s.past[s.past.length - 1];
      const fold = key !== undefined && last?.key === key && at - last.at <= coalesceMs;
      const past = fold ? [...s.past.slice(0, -1), { ...last, after, at }] : [...s.past, { label, before, after, at, ...(key ? { key } : {}) }];
      set({ ...after, past: past.slice(-historyBound), future: [], revision: s.revision + 1, contentRevision: label === 'move' ? s.contentRevision : s.contentRevision + 1 });
      return true;
    };
    const taken = () => new Set(get().nodes.map((n) => n.id));
    const makeNode = (typeId: string, position: LayoutEntry, ids: Set<string>, name?: string): StepNode | null => {
      const descriptor = get().catalogue.get(typeId);
      if (!descriptor) return null;
      const id = newNodeId(typeId, ids);
      ids.add(id);
      const node: CanvasNodeDocument = { id, type: typeId, name: name ?? descriptor.displayName, config: defaultConfig(descriptor) };
      return { id, type: visualType(descriptor), position, data: { node } };
    };
    const linkOf = (source: string, target: string, port: string): LinkEdge => {
      const edge = { from: source, to: target, ...(port === defaultPort ? {} : { port }) };
      return { id: edgeId(edge), source, target, sourceHandle: port, data: { edge } };
    };
    const contextOf = () => {
      const s = get();
      return { kind: s.base.kind, catalogue: s.catalogue, nodes: s.nodes, edges: s.edges, settings: s.base.settings };
    };

    return {
      ...initial,
      catalogue,
      selection: new Set(),
      focused: null,
      configOpen: null,
      past: [],
      future: [],
      revision: 0,
      contentRevision: 0,
      renameRequest: 0,
      savedRevision: 0,
      readOnly: false,
      findings: [],
      serverFindings: null,
      overlay: {},
      estimates: {},

      document: () => toDocument(get().base, get().nodes, get().edges),
      load: (next) => {
        const flow = toFlow(next, get().catalogue);
        set({ ...flow, past: [], future: [], revision: 0, contentRevision: get().contentRevision + 1, savedRevision: 0, selection: new Set(), focused: null, configOpen: null });
      },
      replaceDocument: (next, label) => {
        const flow = toFlow(next, get().catalogue);
        change(label, { nodes: flow.nodes, edges: flow.edges, base: flow.base });
      },
      setCatalogue: (next) => set({ catalogue: next }),

      addNode: (typeId, position, options) => {
        const node = makeNode(typeId, position, taken(), options?.name);
        if (!node) return null;
        return change(`add ${node.id}`, { nodes: [...get().nodes, node] }) ? node.id : null;
      },
      insertOnEdge: (typeId, id, position) => {
        const s = get();
        const edge = s.edges.find((e) => e.id === id);
        const node = makeNode(typeId, position, taken());
        if (!edge || !node) return null;
        const ports = outputPorts(s.catalogue.get(typeId), node.data.node.config);
        const out = ports.includes(defaultPort) || ports.length === 0 ? defaultPort : ports[0]!;
        const edges = [...s.edges.filter((e) => e.id !== id), linkOf(edge.source, node.id, edge.sourceHandle ?? defaultPort), linkOf(node.id, edge.target, out)];
        return change(`insert ${node.id}`, { nodes: [...s.nodes, node], edges }) ? node.id : null;
      },
      attach: (typeId, position) => {
        const s = get();
        const hub = hubOf(s.catalogue, s.nodes.map((n) => n.data.node));
        const descriptor = s.catalogue.get(typeId);
        if (!hub || !descriptor || attachmentPort(descriptor) === undefined) return null;
        const hubNode = s.nodes.find((n) => n.id === hub.id)!;
        const node = makeNode(typeId, position ?? { x: hubNode.position.x, y: hubNode.position.y }, taken());
        if (!node) return null;
        // Its slot on the side its type names (L10, section 6.5); the others stay where the builder put them.
        if (!position) node.position = agentLayout([...s.nodes.map((n) => n.data.node), node.data.node], s.catalogue, hubNode.position)[node.id] ?? node.position;
        const candidate = { ...s, nodes: [...s.nodes, node] };
        const v = verdict({ ...contextOf(), nodes: candidate.nodes }, { source: node.id, sourcePort: 'attach', target: hub.id });
        if (!v.ok) return null;
        return change(`attach ${node.id}`, { nodes: candidate.nodes, edges: [...s.edges, linkOf(node.id, hub.id, 'attach')] }) ? node.id : null;
      },
      removeNodes: (ids) => {
        const s = get();
        const gone = new Set(ids);
        if (![...gone].some((id) => s.nodes.some((n) => n.id === id))) return;
        // A node's connections go with it, in the same patch.
        if (change('remove', { nodes: s.nodes.filter((n) => !gone.has(n.id)), edges: s.edges.filter((e) => !gone.has(e.source) && !gone.has(e.target)) })) {
          set({ selection: new Set([...get().selection].filter((id) => !gone.has(id))), configOpen: gone.has(get().configOpen ?? '') ? null : get().configOpen });
        }
      },
      removeEdges: (ids) => {
        const gone = new Set(ids);
        if (!get().edges.some((e) => gone.has(e.id))) return;
        change('disconnect', { edges: get().edges.filter((e) => !gone.has(e.id)) });
      },
      check: (request) => verdict(contextOf(), request),
      connect: (request) => {
        const v = verdict(contextOf(), request);
        if (v.ok) change('connect', { edges: [...get().edges, linkOf(request.source, request.target, request.sourcePort ?? defaultPort)] });
        return v;
      },
      duplicate: (ids, offset = { x: 40, y: 40 }) => {
        const text = get().copy(ids);
        const first = get().nodes.find((n) => n.id === ids[0]);
        return first ? get().paste(text, { x: first.position.x + offset.x, y: first.position.y + offset.y }) : [];
      },
      copy: (ids) => {
        const s = get();
        const set_ = new Set(ids);
        const nodes = s.nodes.filter((n) => set_.has(n.id));
        const edges = s.edges.filter((e) => set_.has(e.source) && set_.has(e.target));
        const document = toDocument(s.base, nodes, edges);
        return JSON.stringify({ format: copyFormat, nodes: document.nodes, edges: document.edges, layout: document.layout });
      },
      paste: (text, at) => {
        let parsed: { nodes?: CanvasNodeDocument[]; edges?: { from: string; to: string; port?: string }[]; layout?: Record<string, LayoutEntry> };
        try {
          parsed = JSON.parse(text) as typeof parsed;
        } catch {
          return [];
        }
        const s = get();
        const nodes = (parsed.nodes ?? []).filter((n) => s.catalogue.has(n.type));
        if (nodes.length === 0) return [];
        const ids = taken();
        const renamed = new Map<string, string>();
        for (const n of nodes) {
          const id = newNodeId(n.type, ids);
          ids.add(id);
          renamed.set(n.id, id);
        }
        const layout = parsed.layout ?? {};
        const minX = Math.min(...nodes.map((n) => layout[n.id]?.x ?? 0));
        const minY = Math.min(...nodes.map((n) => layout[n.id]?.y ?? 0));
        const origin = at ?? { x: minX + 40, y: minY + 40 };
        const added: StepNode[] = nodes.map((n, i) => {
          const id = renamed.get(n.id)!;
          const node = { ...(rewrite(n, renamed) as CanvasNodeDocument), id };
          const p = layout[n.id] ?? { x: i * 40, y: i * 40 };
          return { id, type: visualType(s.catalogue.get(node.type)), position: { x: origin.x + p.x - minX, y: origin.y + p.y - minY }, data: { node } };
        });
        const links = (parsed.edges ?? []).filter((e) => renamed.has(e.from) && renamed.has(e.to)).map((e) => linkOf(renamed.get(e.from)!, renamed.get(e.to)!, e.port ?? defaultPort));
        if (!change('paste', { nodes: [...s.nodes, ...added], edges: [...s.edges, ...links] })) return [];
        const newIds = added.map((n) => n.id);
        set({ selection: new Set(newIds) });
        return newIds;
      },
      updateConfig: (id, config, field) => {
        const s = get();
        change(`configure ${id}`, { nodes: s.nodes.map((n) => (n.id === id ? { ...n, data: { node: { ...n.data.node, config } } } : n)) }, field === undefined ? undefined : `config:${id}:${field}`);
      },
      rename: (id, name) => {
        const s = get();
        change(`rename ${id}`, { nodes: s.nodes.map((n) => (n.id === id ? { ...n, data: { node: { ...n.data.node, name } } } : n)) });
      },
      updateBody: (id, body) => {
        const s = get();
        change(`body ${id}`, { nodes: s.nodes.map((n) => (n.id === id ? { ...n, data: { node: { ...n.data.node, body } } } : n)) });
      },
      setPositions: (positions, coalesce) => {
        const s = get();
        change('move', { nodes: s.nodes.map((n) => (positions[n.id] ? { ...n, position: positions[n.id]! } : n)) }, coalesce);
      },
      moveBy: (ids, dx, dy) => {
        const positions: Record<string, LayoutEntry> = {};
        for (const n of get().nodes) if (ids.includes(n.id)) positions[n.id] = { x: n.position.x + dx, y: n.position.y + dy };
        get().setPositions(positions, `move:${[...ids].sort().join(',')}`);
      },
      updateSettings: (settings) => change('settings', { base: { ...get().base, settings } }, 'settings'),
      updateVariables: (variables) => change('variables', { base: { ...get().base, ...(variables ? { variables } : {}) } }),

      undo: () => {
        const s = get();
        const last = s.past[s.past.length - 1];
        if (!last || s.readOnly !== false) return;
        set({ ...last.before, past: s.past.slice(0, -1), future: [last, ...s.future], revision: s.revision + 1, contentRevision: s.contentRevision + 1 });
      },
      redo: () => {
        const s = get();
        const next = s.future[0];
        if (!next || s.readOnly !== false) return;
        const { key: _key, ...redone } = next;
        set({ ...next.after, past: [...s.past, redone].slice(-historyBound), future: s.future.slice(1), revision: s.revision + 1, contentRevision: s.contentRevision + 1 });
      },
      select: (ids) => set({ selection: new Set(ids) }),
      focus: (id) => set({ focused: id }),
      openConfig: (id) => set({ configOpen: id }),
      requestRename: (id) => set({ configOpen: id, renameRequest: get().renameRequest + 1 }),
      markSaved: (revision) => set({ savedRevision: revision }),
      setReadOnly: (readOnly) => set({ readOnly }),
      setFindings: (findings) => set({ findings }),
      setServerFindings: (serverFindings) => set({ serverFindings }),
      setOverlay: (overlay) => set({ overlay }),
      setEstimates: (estimates) => set({ estimates }),
    };
  });
}

export const CanvasStoreContext = createContext<CanvasStore | null>(null);

export function useCanvas<T>(selector: (state: CanvasState) => T): T {
  const store = useContext(CanvasStoreContext);
  if (store === null) throw new Error('useCanvas is used outside a canvas.');
  return useStore(store, selector);
}

export function useCanvasStore(): CanvasStore {
  const store = useContext(CanvasStoreContext);
  if (store === null) throw new Error('useCanvasStore is used outside a canvas.');
  return store;
}
