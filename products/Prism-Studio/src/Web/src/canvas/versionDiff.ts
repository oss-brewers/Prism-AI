// The difference between a published version and the draft, by node (design 12, section 6.4): nodes added, removed and changed, with the
// settings that changed; connections added and removed; and whether the design's settings or variables changed. Positions are not a change.
import { allNodes, portOf, type CanvasDocument, type CanvasEdgeDocument, type CanvasNodeDocument } from './document';
import { canonical, edgeId } from './serializer';

export interface NodeChange {
  id: string;
  before: CanvasNodeDocument;
  after: CanvasNodeDocument;
  /** The top-level settings that differ, the name and the body among them. */
  fields: string[];
}

export interface DocumentDiff {
  added: CanvasNodeDocument[];
  removed: CanvasNodeDocument[];
  changed: NodeChange[];
  edgesAdded: CanvasEdgeDocument[];
  edgesRemoved: CanvasEdgeDocument[];
  settings: boolean;
  variables: boolean;
  /** No difference at all. */
  same: boolean;
}

const json = (v: unknown) => canonical({ schemaVersion: '', kind: 'flow', nodes: [], edges: [], value: v } as unknown as CanvasDocument);

function nodesOf(document: CanvasDocument): Map<string, CanvasNodeDocument> {
  return new Map([...allNodes(document)].map(({ node }) => [node.id, node]));
}

function edgesOf(document: CanvasDocument): Map<string, CanvasEdgeDocument> {
  const out = new Map<string, CanvasEdgeDocument>();
  const walk = (edges: readonly CanvasEdgeDocument[]) => edges.forEach((e) => out.set(edgeId(e), e));
  walk(document.edges);
  for (const { node } of allNodes(document)) if (node.body) walk(node.body.edges);
  return out;
}

function changedFields(before: CanvasNodeDocument, after: CanvasNodeDocument): string[] {
  const fields: string[] = [];
  if (before.type !== after.type) fields.push('type');
  if ((before.name ?? '') !== (after.name ?? '')) fields.push('name');
  const a = before.config ?? {};
  const b = after.config ?? {};
  for (const k of [...new Set([...Object.keys(a), ...Object.keys(b)])].sort()) if (json(a[k]) !== json(b[k])) fields.push(k);
  const { id: _i, type: _t, name: _n, config: _c, ...restA } = before;
  const { id: _i2, type: _t2, name: _n2, config: _c2, ...restB } = after;
  for (const k of [...new Set([...Object.keys(restA), ...Object.keys(restB)])].sort()) {
    // A body's own nodes are compared as nodes; here only whether its connections differ.
    const va = k === 'body' ? (restA.body as { edges?: unknown } | undefined)?.edges : restA[k];
    const vb = k === 'body' ? (restB.body as { edges?: unknown } | undefined)?.edges : restB[k];
    if (json(va) !== json(vb)) fields.push(k);
  }
  return fields;
}

export function diffDocuments(published: CanvasDocument, draft: CanvasDocument): DocumentDiff {
  const before = nodesOf(published);
  const after = nodesOf(draft);
  const added = [...after.values()].filter((n) => !before.has(n.id));
  const removed = [...before.values()].filter((n) => !after.has(n.id));
  const changed: NodeChange[] = [];
  for (const [id, a] of after) {
    const b = before.get(id);
    if (!b) continue;
    const fields = changedFields(b, a);
    if (fields.length > 0) changed.push({ id, before: b, after: a, fields });
  }
  const eb = edgesOf(published);
  const ea = edgesOf(draft);
  const edgesAdded = [...ea.entries()].filter(([k]) => !eb.has(k)).map(([, e]) => e);
  const edgesRemoved = [...eb.entries()].filter(([k]) => !ea.has(k)).map(([, e]) => e);
  const settings = json(published.settings ?? {}) !== json(draft.settings ?? {});
  const variables = json(published.variables ?? {}) !== json(draft.variables ?? {});
  return {
    added, removed, changed, edgesAdded, edgesRemoved, settings, variables,
    same: added.length + removed.length + changed.length + edgesAdded.length + edgesRemoved.length === 0 && !settings && !variables,
  };
}

/** A connection in words: from, port and to. */
export function describeEdge(edge: CanvasEdgeDocument): { from: string; port: string; to: string } {
  return { from: edge.from, port: portOf(edge), to: edge.to };
}
