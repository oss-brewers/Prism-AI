import { isContainer } from './catalogue';
import {
  defaultPort,
  edgeId,
  type CanvasDocument,
  type CanvasEdgeDocument,
  type CanvasGraphDocument,
  type CanvasKind,
  type CanvasNodeDocument,
  type CanvasVariables,
  type LayoutEntry,
  type LinkEdge,
  type NodeType,
  type StepNode,
} from './document';

/** The size of a card, for placing nodes that have no layout and for the automatic layout. */
export const cardSize = { width: 240, height: 96 } as const;

/** The size a new container takes, and the band at its top that its children keep clear of. */
export const containerSize = { width: 440, height: 280, header: 48 } as const;

/** The class of a container's header, by which alone it is dragged: its children cover the rest of it. */
export const dragHandleClass = 'canvas-drag-handle';

/** The canvas as the editor holds it: the graph library's nodes and edges and what the document says besides. */
export interface CanvasContent {
  readonly kind: CanvasKind;
  readonly schemaVersion: string;
  readonly variables: CanvasVariables | undefined;
  /** The properties of the document this client does not know, kept for the round trip. */
  readonly extra: Readonly<Record<string, unknown>>;
  readonly nodes: StepNode[];
  readonly edges: LinkEdge[];
}

const nodeKeys = new Set(['id', 'type', 'config', 'name', 'body']);
const edgeKeys = new Set(['from', 'to', 'port']);
const documentKeys = new Set(['schemaVersion', 'kind', 'variables', 'nodes', 'edges', 'layout']);

function extraOf(value: Readonly<Record<string, unknown>>, known: ReadonlySet<string>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(value).filter(([key]) => !known.has(key)));
}

/** Where a node without a layout is drawn: in a row, or under the header of its container. */
function placeOf(index: number, nested: boolean): { x: number; y: number } {
  return nested
    ? { x: 16 + index * (cardSize.width + 16), y: containerSize.header + 16 }
    : { x: index * (cardSize.width + 64), y: 0 };
}

function stepOf(
  node: CanvasNodeDocument,
  index: number,
  parentId: string | undefined,
  layout: Readonly<Record<string, LayoutEntry>>,
  catalogue: ReadonlyMap<string, NodeType>,
): StepNode {
  const place = layout[node.id];
  const extra = extraOf(node, nodeKeys);
  const container = (node.body !== undefined && node.body !== null) || isContainer(catalogue.get(node.type));
  return {
    id: node.id,
    type: container ? 'container' : 'step',
    position: place ? { x: place.x, y: place.y } : placeOf(index, parentId !== undefined),
    data: {
      nodeType: node.type,
      config: { ...(node.config ?? {}) },
      ...(Object.hasOwn(node, 'name') ? { name: node.name } : {}),
      ...(node.body !== undefined && node.body !== null ? { hasBody: true } : {}),
      ...(Object.hasOwn(node, 'config') ? {} : { noConfig: true }),
      ...(Object.keys(extra).length > 0 ? { extra } : {}),
    },
    ...(parentId === undefined ? {} : { parentId, extent: 'parent' as const }),
    ...(container
      ? {
          dragHandle: `.${dragHandleClass}`,
          style: { width: place?.width ?? containerSize.width, height: place?.height ?? containerSize.height },
        }
      : {}),
  };
}

function linkOf(edge: CanvasEdgeDocument): LinkEdge {
  const port = edge.port ?? defaultPort;
  const extra = extraOf(edge, edgeKeys);
  return {
    id: edgeId(edge.from, port, edge.to),
    source: edge.from,
    target: edge.to,
    sourceHandle: port,
    targetHandle: null,
    data: {
      ...(Object.hasOwn(edge, 'port') ? { port: edge.port } : {}),
      ...(Object.keys(extra).length > 0 ? { extra } : {}),
    },
  };
}

function flatten(
  graph: CanvasGraphDocument,
  parentId: string | undefined,
  layout: Readonly<Record<string, LayoutEntry>>,
  catalogue: ReadonlyMap<string, NodeType>,
  nodes: StepNode[],
  edges: LinkEdge[],
): void {
  graph.nodes.forEach((node, index) => {
    // A container comes before its children: the graph library requires it.
    nodes.push(stepOf(node, index, parentId, layout, catalogue));
    if (node.body) {
      flatten(node.body, node.id, layout, catalogue, nodes, edges);
    }
  });
  const seen = new Set(edges.map((edge) => edge.id));
  for (const edge of graph.edges) {
    const link = linkOf(edge);
    if (!seen.has(link.id)) {
      seen.add(link.id);
      edges.push(link);
    }
  }
}

/** Reads the server's canvas document into the editor: the bodies of containers become their child nodes. */
export function documentToCanvas(
  document: CanvasDocument,
  catalogue: ReadonlyMap<string, NodeType> = new Map(),
): CanvasContent {
  const nodes: StepNode[] = [];
  const edges: LinkEdge[] = [];
  flatten(
    { nodes: document.nodes, edges: document.edges ?? [] },
    undefined,
    document.layout ?? {},
    catalogue,
    nodes,
    edges,
  );
  return {
    kind: document.kind,
    schemaVersion: document.schemaVersion,
    variables: document.variables,
    extra: extraOf(document, documentKeys),
    nodes,
    edges,
  };
}

function numberOf(value: unknown): number | undefined {
  return typeof value === 'number' ? value : undefined;
}

/** The layout of a node: where it is drawn, and a container's size. */
function layoutOf(node: StepNode): LayoutEntry {
  const width = numberOf(node.style?.width);
  const height = numberOf(node.style?.height);
  return {
    x: Math.round(node.position.x),
    y: Math.round(node.position.y),
    ...(node.type === 'container' && width !== undefined && height !== undefined ? { width, height } : {}),
  };
}

function nodeDocumentOf(
  node: StepNode,
  children: ReadonlyMap<string, StepNode[]>,
  edges: ReadonlyMap<string, LinkEdge[]>,
): CanvasNodeDocument {
  const inside = children.get(node.id) ?? [];
  const hasBody = node.data.hasBody === true || inside.length > 0;
  return {
    id: node.id,
    type: node.data.nodeType,
    ...(node.data.noConfig === true && Object.keys(node.data.config).length === 0 ? {} : { config: node.data.config }),
    ...(Object.hasOwn(node.data, 'name') ? { name: node.data.name } : {}),
    ...(hasBody
      ? {
          body: {
            nodes: inside.map((child) => nodeDocumentOf(child, children, edges)),
            edges: (edges.get(node.id) ?? []).map(edgeDocumentOf),
          },
        }
      : {}),
    ...node.data.extra,
  };
}

function edgeDocumentOf(edge: LinkEdge): CanvasEdgeDocument {
  const port = edge.sourceHandle ?? defaultPort;
  const written =
    edge.data && Object.hasOwn(edge.data, 'port') ? edge.data.port : port === defaultPort ? undefined : port;
  return {
    from: edge.source,
    to: edge.target,
    ...(written === undefined ? {} : { port: written }),
    ...(edge.data?.extra ?? {}),
  };
}

/** Writes the editor's canvas as the server's document; positions go to `layout`, which the server ignores. */
export function canvasToDocument(content: CanvasContent): CanvasDocument {
  const byId = new Map(content.nodes.map((node) => [node.id, node]));
  const children = new Map<string, StepNode[]>();
  const top: StepNode[] = [];
  for (const node of content.nodes) {
    if (node.parentId === undefined) {
      top.push(node);
    } else {
      children.set(node.parentId, [...(children.get(node.parentId) ?? []), node]);
    }
  }

  // An edge belongs to the graph of the node it leaves: the document's, or a container's body.
  const scoped = new Map<string, LinkEdge[]>();
  const topEdges: LinkEdge[] = [];
  for (const edge of content.edges) {
    const parent = byId.get(edge.source)?.parentId;
    if (parent === undefined) {
      topEdges.push(edge);
    } else {
      scoped.set(parent, [...(scoped.get(parent) ?? []), edge]);
    }
  }

  return {
    ...content.extra,
    schemaVersion: content.schemaVersion,
    kind: content.kind,
    ...(content.variables === undefined ? {} : { variables: content.variables }),
    nodes: top.map((node) => nodeDocumentOf(node, children, scoped)),
    edges: topEdges.map(edgeDocumentOf),
    layout: Object.fromEntries(content.nodes.map((node) => [node.id, layoutOf(node)])),
  };
}
