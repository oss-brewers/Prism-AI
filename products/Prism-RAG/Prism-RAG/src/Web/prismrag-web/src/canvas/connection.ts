import { compatible, hasInput, inputPort, outputPorts } from './catalogue';
import { defaultPort, type LinkEdge, type NodeType, type StepNode } from './document';

/** A connection a person asks for: from an output port of one node into another. */
export interface ConnectionRequest {
  readonly source: string;
  readonly target: string;
  readonly sourceHandle?: string | null;
}

/** Why a connection is refused; each has a message in the canvas's resources. */
export type ConnectionRefusal =
  'missing' | 'self' | 'scope' | 'begin' | 'port' | 'duplicate' | 'type' | 'single-input' | 'cycle';

export type ConnectionVerdict = { readonly ok: true } | { readonly ok: false; readonly reason: ConnectionRefusal };

/** Whether `to` can be reached from `from` along edges. */
function reaches(edges: readonly LinkEdge[], from: string, to: string): boolean {
  const next = new Map<string, string[]>();
  for (const edge of edges) {
    next.set(edge.source, [...(next.get(edge.source) ?? []), edge.target]);
  }

  const seen = new Set<string>();
  const stack = [from];
  for (let current = stack.pop(); current !== undefined; current = stack.pop()) {
    if (current === to) {
      return true;
    }

    if (!seen.has(current)) {
      seen.add(current);
      stack.push(...(next.get(current) ?? []));
    }
  }

  return false;
}

/**
 * Checks a connection before the editor makes it: both nodes exist and are in the same graph (the canvas, or one
 * container's body), nothing enters Begin, the port is one the source has, the edge is new, the kinds of value match,
 * an input that takes one edge has none yet, and the edge closes no cycle: a canvas repeats only through a Loop.
 */
export function checkConnection(
  nodes: readonly StepNode[],
  edges: readonly LinkEdge[],
  catalogue: ReadonlyMap<string, NodeType>,
  request: ConnectionRequest,
): ConnectionVerdict {
  const source = nodes.find((node) => node.id === request.source);
  const target = nodes.find((node) => node.id === request.target);
  if (!source || !target) {
    return { ok: false, reason: 'missing' };
  }

  if (source.id === target.id) {
    return { ok: false, reason: 'self' };
  }

  if (source.parentId !== target.parentId) {
    return { ok: false, reason: 'scope' };
  }

  if (!hasInput(target.data.nodeType)) {
    return { ok: false, reason: 'begin' };
  }

  const portName = request.sourceHandle ?? defaultPort;
  const port = outputPorts(catalogue.get(source.data.nodeType), source.data.config).find(
    (candidate) => candidate.name === portName,
  );
  if (!port) {
    return { ok: false, reason: 'port' };
  }

  if (
    edges.some(
      (edge) =>
        edge.source === source.id && (edge.sourceHandle ?? defaultPort) === portName && edge.target === target.id,
    )
  ) {
    return { ok: false, reason: 'duplicate' };
  }

  const input = inputPort(catalogue.get(target.data.nodeType));
  if (!compatible(port.dataType, input.dataType)) {
    return { ok: false, reason: 'type' };
  }

  if (!input.allowsMultiple && edges.some((edge) => edge.target === target.id)) {
    return { ok: false, reason: 'single-input' };
  }

  if (reaches(edges, target.id, source.id)) {
    return { ok: false, reason: 'cycle' };
  }

  return { ok: true };
}
