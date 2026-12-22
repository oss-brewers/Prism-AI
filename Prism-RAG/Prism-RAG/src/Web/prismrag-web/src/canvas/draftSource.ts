import type { CanvasDocument, CanvasKind, ChecklistItem } from './document';

/** A published version of a canvas, as the versions panel lists it. */
export interface VersionSummary {
  readonly number: number;
  readonly name?: string | null;
  readonly notes?: string | null;
  readonly publishedAt: string;
  readonly publishedBy: string;
  /** Whether it is the version in use; absent where versions are chosen elsewhere, as a dataset pins a pipeline's. */
  readonly isPublished?: boolean;
}

/** A draft as the server gives it: its canvas, its checklist and, where drafts carry one, the entity tag. */
export interface LoadedDraft {
  readonly canvas: CanvasDocument;
  readonly etag?: string | undefined;
  /** The definition hash of the draft, which tells whether what it does changed. */
  readonly hash?: string | undefined;
  readonly checklist: readonly ChecklistItem[];
}

/**
 * Where the editor reads and writes a draft: an agent's or a pipeline's. A save that carries a stale entity tag is
 * refused with 412, which the editor shows as a conflict.
 */
export interface DraftSource {
  readonly kind: CanvasKind;
  load: () => Promise<LoadedDraft>;
  save: (
    canvas: CanvasDocument,
    etag: string | undefined,
  ) => Promise<{
    readonly etag?: string | undefined;
    readonly hash?: string | undefined;
    readonly checklist: readonly ChecklistItem[];
  }>;
  validate: () => Promise<readonly ChecklistItem[]>;
  versions: () => Promise<readonly VersionSummary[]>;
  version: (number: number) => Promise<CanvasDocument>;
  publish: (notes: string | undefined) => Promise<VersionSummary>;
  /** Makes a version the draft on the server; without it, the editor loads the version's canvas and saves it. */
  restore?: (number: number) => Promise<LoadedDraft>;
}

/** What changed between two canvases, by node: what the versions panel says of a version beside the draft. */
export interface CanvasDiff {
  readonly added: readonly string[];
  readonly removed: readonly string[];
  readonly changed: readonly string[];
  readonly edges: number;
}

function flatNodes(document: CanvasDocument): Map<string, string> {
  const nodes = new Map<string, string>();
  const visit = (graph: { readonly nodes: CanvasDocument['nodes'] }) => {
    for (const node of graph.nodes) {
      const { body, ...rest } = node;
      nodes.set(node.id, JSON.stringify(rest));
      if (body) {
        visit(body);
      }
    }
  };
  visit(document);
  return nodes;
}

function flatEdges(document: CanvasDocument): Set<string> {
  const edges = new Set<string>();
  const visit = (graph: { readonly nodes: CanvasDocument['nodes']; readonly edges?: CanvasDocument['edges'] }) => {
    for (const edge of graph.edges ?? []) {
      edges.add(`${edge.from}:${edge.port ?? 'default'}->${edge.to}`);
    }

    for (const node of graph.nodes) {
      if (node.body) {
        visit(node.body);
      }
    }
  };
  visit(document);
  return edges;
}

/** The nodes added, removed and changed from one canvas to another, and how many edges differ; layout is ignored. */
export function diffCanvases(from: CanvasDocument, to: CanvasDocument): CanvasDiff {
  const before = flatNodes(from);
  const after = flatNodes(to);
  const beforeEdges = flatEdges(from);
  const afterEdges = flatEdges(to);
  return {
    added: [...after.keys()].filter((id) => !before.has(id)),
    removed: [...before.keys()].filter((id) => !after.has(id)),
    changed: [...after.keys()].filter((id) => before.has(id) && before.get(id) !== after.get(id)),
    edges:
      [...afterEdges].filter((edge) => !beforeEdges.has(edge)).length +
      [...beforeEdges].filter((edge) => !afterEdges.has(edge)).length,
  };
}
