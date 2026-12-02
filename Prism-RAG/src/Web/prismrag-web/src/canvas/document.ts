import type { components } from '@prismrag/client';
import type { Edge, Node } from '@xyflow/react';

/** A node type of the catalogue, from which the canvas draws and configures a node (design 04, section 4). */
export type NodeType = components['schemas']['NodeCatalogItem'];

/** A finding of the server's checklist. */
export interface ChecklistItem {
  readonly nodeId: string | null;
  readonly severity: string;
  readonly code: string;
  readonly message: string;
}

/** Which catalogue a canvas draws from. */
export type CanvasKind = 'agent' | 'pipeline';

/** A node of the server's canvas document. Properties this client does not know are kept as they are. */
export interface CanvasNodeDocument {
  readonly id: string;
  readonly type: string;
  readonly config?: Record<string, unknown>;
  readonly name?: string | null;
  readonly body?: CanvasGraphDocument | null;
  readonly [extra: string]: unknown;
}

/** An edge of the server's canvas document: from an output port of one node to another node. */
export interface CanvasEdgeDocument {
  readonly from: string;
  readonly to: string;
  readonly port?: string | null;
  readonly [extra: string]: unknown;
}

/** Nodes and the edges between them: a document's graph, or a container's body. */
export interface CanvasGraphDocument {
  readonly nodes: readonly CanvasNodeDocument[];
  readonly edges: readonly CanvasEdgeDocument[];
}

/** Where a node is drawn; a container's size besides. Presentation only: the server ignores it. */
export interface LayoutEntry {
  readonly x: number;
  readonly y: number;
  readonly width?: number;
  readonly height?: number;
}

/** The variables a canvas declares. */
export interface CanvasVariables {
  readonly conversation?: readonly { readonly key: string; readonly type?: string; readonly default?: unknown }[];
  readonly environment?: readonly { readonly key: string; readonly secret?: boolean }[];
  readonly [extra: string]: unknown;
}

/** The server's canvas document (design 04, section 4): what the editor loads and saves. */
export interface CanvasDocument {
  readonly schemaVersion: string;
  readonly kind: CanvasKind;
  readonly variables?: CanvasVariables;
  readonly nodes: readonly CanvasNodeDocument[];
  readonly edges?: readonly CanvasEdgeDocument[];
  readonly layout?: Readonly<Record<string, LayoutEntry>> | null;
  readonly [extra: string]: unknown;
}

/** What the editor keeps of a node besides where it is drawn. */
export interface StepData extends Record<string, unknown> {
  /** The id of the node type in the catalogue. */
  readonly nodeType: string;
  readonly config: Record<string, unknown>;
  /** The name a person gave the node; absent when the document had none. */
  readonly name?: string | null;
  /** Whether the document gave the node a `body`, which a container keeps even when it is empty. */
  readonly hasBody?: boolean;
  /** Whether the document's node had no `config`, which a round trip keeps absent while it stays empty. */
  readonly noConfig?: boolean;
  /** The properties of the document's node this client does not know, kept for the round trip. */
  readonly extra?: Readonly<Record<string, unknown>>;
}

/** The graph library's node types of the editor: a step, or a container whose body nodes are its children. */
export type StepNode = Node<StepData, 'step' | 'container'>;

/** What the editor keeps of an edge. */
export interface LinkData extends Record<string, unknown> {
  /** The port as the document wrote it: absent, null, or a name. */
  readonly port?: string | null;
  readonly extra?: Readonly<Record<string, unknown>>;
}

export type LinkEdge = Edge<LinkData>;

/** Where a node of a run stands, as the run overlay shows it on the canvas (FR-AGT-040). */
export interface NodeRunState {
  readonly status: 'running' | 'done' | 'failed' | 'waiting';
  readonly durationMs?: number | undefined;
  readonly inputTokens?: number | undefined;
  readonly outputTokens?: number | undefined;
  readonly port?: string | undefined;
  readonly error?: string | undefined;
}

/** The default output port, which an edge without a port leaves from. */
export const defaultPort = 'default';

/** The port of the error branch, which a node whose error policy branches has. */
export const errorPort = 'error';

/** The one input of a node type that declares none. */
export const defaultInput = 'in';

/** The node type that starts every canvas. */
export const beginType = 'begin';

/** The names a node id may not take: the scopes of references. */
export const reservedIds: ReadonlySet<string> = new Set(['sys', 'conv', 'env', 'loop', 'item']);

/** The edge id of a connection: stable, so that the same connection is the same edge. */
export function edgeId(source: string, port: string, target: string): string {
  return `${source}:${port}->${target}`;
}
