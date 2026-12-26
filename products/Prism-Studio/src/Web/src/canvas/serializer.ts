// The document and what the canvas draws, both ways (L10, section 6.1): React Flow's nodes and edges are the one source of what is drawn,
// and the document is derived from them on demand. A document read and written back is equal in canonical form, unknown properties included.
// canonical() is L03, section 1's form, used to compare documents; the hash itself is only ever the server's (L10, section 6.9).
import type { Edge, Node } from '@xyflow/react';
import { visualType, type Catalogue } from './catalogue';
import { defaultPort, portOf, type CanvasDocument, type CanvasEdgeDocument, type CanvasNodeDocument, type LayoutEntry } from './document';

export interface StepData extends Record<string, unknown> {
  node: CanvasNodeDocument;
}

export interface LinkData extends Record<string, unknown> {
  edge: CanvasEdgeDocument;
}

export type StepNode = Node<StepData>;
export type LinkEdge = Edge<LinkData>;

/** The document without what the canvas draws: kept as it is and written back. (Omit would lose the named members to the index signature.) */
export interface DocumentBase {
  schemaVersion: string;
  kind: CanvasDocument['kind'];
  settings?: Record<string, unknown>;
  variables?: CanvasDocument['variables'];
  [extra: string]: unknown;
}

export function edgeId(edge: CanvasEdgeDocument): string {
  return `${edge.from}:${portOf(edge)}->${edge.to}`;
}

const gridX = 260;
const gridY = 140;

function autoPosition(index: number): LayoutEntry {
  return { x: (index % 4) * gridX, y: Math.floor(index / 4) * gridY };
}

export function toFlow(document: CanvasDocument, catalogue: Catalogue): { base: DocumentBase; nodes: StepNode[]; edges: LinkEdge[] } {
  const { nodes, edges, layout = {}, ...rest } = document;
  const base = rest as DocumentBase;
  return {
    base,
    nodes: nodes.map((node, i) => ({
      id: node.id,
      type: visualType(catalogue.get(node.type)),
      position: layout[node.id] ?? autoPosition(i),
      data: { node },
    })),
    edges: edges.map((edge) => ({
      id: edgeId(edge),
      source: edge.from,
      target: edge.to,
      sourceHandle: portOf(edge),
      data: { edge },
    })),
  };
}

export function toDocument(base: DocumentBase, nodes: readonly StepNode[], edges: readonly LinkEdge[]): CanvasDocument {
  const layout: Record<string, LayoutEntry> = {};
  for (const n of nodes) layout[n.id] = { x: Math.round(n.position.x), y: Math.round(n.position.y) };
  return {
    ...base,
    nodes: nodes.map((n) => ({ ...n.data.node, id: n.id })),
    edges: edges.map((e) => {
      const { port: _port, ...rest } = e.data?.edge ?? { from: e.source, to: e.target };
      const port = e.sourceHandle ?? defaultPort;
      return { ...rest, from: e.source, to: e.target, ...(port === defaultPort ? {} : { port }) };
    }),
    layout,
  } as CanvasDocument;
}

// ---- Canonical form (L03, section 1) -------------------------------------------------------------------------------------------------------

function sortGraph(value: Record<string, unknown>): Record<string, unknown> {
  const out = { ...value };
  if (Array.isArray(out.nodes)) {
    out.nodes = [...(out.nodes as Record<string, unknown>[])].map((n) => (n.body && typeof n.body === 'object' ? { ...n, body: sortGraph(n.body as Record<string, unknown>) } : n))
      .sort((a, b) => (String(a.id) < String(b.id) ? -1 : String(a.id) > String(b.id) ? 1 : 0));
  }
  if (Array.isArray(out.edges)) {
    const keyOf = (e: Record<string, unknown>) => `${String(e.from)}\u0000${String(e.port ?? defaultPort)}\u0000${String(e.to)}`;
    out.edges = [...(out.edges as Record<string, unknown>[])].sort((a, b) => (keyOf(a) < keyOf(b) ? -1 : keyOf(a) > keyOf(b) ? 1 : 0));
  }
  return out;
}

function stable(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(stable);
  if (value !== null && typeof value === 'object') {
    const entries = Object.entries(value as Record<string, unknown>).filter(([k, v]) => v !== null && v !== undefined && !k.startsWith('x-ui'));
    entries.sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
    return Object.fromEntries(entries.map(([k, v]) => [k, stable(v)]));
  }
  return value;
}

/** The canonical text of a document: keys sorted, nulls and layout left out, nodes, edges and variables in their fixed order. */
export function canonical(document: CanvasDocument): string {
  const { layout: _layout, ...rest } = document;
  const sorted = sortGraph(rest as Record<string, unknown>);
  const variables = sorted.variables as { conversation?: { key: string }[]; environment?: { key: string }[] } | undefined;
  if (variables) {
    const byKey = (a: { key: string }, b: { key: string }) => (a.key < b.key ? -1 : a.key > b.key ? 1 : 0);
    sorted.variables = { ...variables, ...(variables.conversation ? { conversation: [...variables.conversation].sort(byKey) } : {}), ...(variables.environment ? { environment: [...variables.environment].sort(byKey) } : {}) };
  }
  return JSON.stringify(stable(sorted));
}
