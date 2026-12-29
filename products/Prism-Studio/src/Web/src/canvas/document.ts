// A design's document, schema 2.0 (design 03, section 1; L10, section 6.1). Unknown properties are kept and written back, so that a document
// written by a newer client survives this one.
import type { DesignKind } from '@/api/pending';

export type CanvasKind = DesignKind;

export interface CanvasNodeDocument {
  id: string;
  type: string;
  name?: string;
  config?: Record<string, unknown>;
  body?: CanvasGraphDocument;
  [extra: string]: unknown;
}

export interface CanvasEdgeDocument {
  from: string;
  to: string;
  port?: string;
  [extra: string]: unknown;
}

export interface CanvasGraphDocument {
  nodes: CanvasNodeDocument[];
  edges: CanvasEdgeDocument[];
}

export interface ConversationVariable {
  key: string;
  type?: string;
  default?: unknown;
}

export interface EnvironmentEntry {
  key: string;
  secret?: boolean;
  credential?: string;
  value?: string;
}

export interface CanvasVariables {
  conversation?: ConversationVariable[];
  environment?: EnvironmentEntry[];
}

export interface LayoutEntry {
  x: number;
  y: number;
}

export interface CanvasDocument extends CanvasGraphDocument {
  schemaVersion: string;
  kind: CanvasKind;
  settings?: Record<string, unknown>;
  variables?: CanvasVariables;
  layout?: Record<string, LayoutEntry>;
  [extra: string]: unknown;
}

export const currentSchemaVersion = '2.0';
export const defaultPort = 'default';
export const errorPort = 'error';
export const defaultInput = 'in';
/** Roots of a reference that no node may take as its id (L03, section 2.1). */
export const reservedIds: ReadonlySet<string> = new Set(['sys', 'conv', 'env', 'loop', 'item']);
export const idPattern = /^[A-Za-z][A-Za-z0-9_-]*$/;
export const keyPattern = /^[A-Za-z_][A-Za-z0-9_]*$/;
/** The bounds of a document (L03, CNV-104). */
export const limits = { nodes: 1000, edges: 4000, nesting: 6, bytes: 2 * 1024 * 1024 } as const;

export function emptyDocument(kind: CanvasKind): CanvasDocument {
  return { schemaVersion: currentSchemaVersion, kind, settings: {}, variables: { conversation: [], environment: [] }, nodes: [], edges: [], layout: {} };
}

/** Every node of a document, bodies included, with the graph it belongs to. */
export function* allNodes(graph: CanvasGraphDocument, parent: CanvasNodeDocument | null = null, depth = 1): Generator<{ node: CanvasNodeDocument; parent: CanvasNodeDocument | null; depth: number; graph: CanvasGraphDocument }> {
  for (const node of graph.nodes ?? []) {
    yield { node, parent, depth, graph };
    if (node.body) yield* allNodes(node.body, node, depth + 1);
  }
}

/** A node's new id: its type and the lowest free number (L10, section 6.2). */
export function newNodeId(typeId: string, taken: ReadonlySet<string>): string {
  const base = typeId.replace(/[^A-Za-z0-9_-]/g, '-').replace(/^[^A-Za-z]+/, '') || 'node';
  for (let n = 1; ; n += 1) {
    const id = `${base}-${n}`;
    if (!taken.has(id) && !reservedIds.has(id)) return id;
  }
}

export function portOf(edge: CanvasEdgeDocument): string {
  return edge.port ?? defaultPort;
}
