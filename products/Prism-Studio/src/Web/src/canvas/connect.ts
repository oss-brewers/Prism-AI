// Whether a connection may be drawn (L10, section 6.3), answered before it is, for the pointer and the keyboard alike: a verdict with the
// reason's text when it may not. Read from the descriptors: ports, inputs, data types, roles, team roles, lanes and stages.
import type { TextKey } from '@/i18n/i18n';
import { attachmentPort, hasInput, hasPort, hint, visualType, type Catalogue } from './catalogue';
import { defaultPort, type CanvasKind, type CanvasNodeDocument } from './document';
import type { LinkEdge, StepNode } from './serializer';

export interface ConnectionRequest {
  source: string;
  sourcePort?: string | null;
  target: string;
}

export type Verdict = { ok: true } | { ok: false; reason: TextKey };

interface Context {
  kind: CanvasKind;
  catalogue: Catalogue;
  nodes: readonly StepNode[];
  edges: readonly LinkEdge[];
  settings?: Record<string, unknown> | undefined;
}

function reaches(edges: readonly LinkEdge[], from: string, to: string): boolean {
  const seen = new Set<string>();
  const stack = [from];
  while (stack.length > 0) {
    const n = stack.pop()!;
    if (n === to) return true;
    if (seen.has(n)) continue;
    seen.add(n);
    for (const e of edges) if (e.source === n) stack.push(e.target);
  }
  return false;
}

export function verdict(context: Context, request: ConnectionRequest): Verdict {
  const { kind, catalogue, nodes, edges } = context;
  const port = request.sourcePort ?? defaultPort;
  const source = nodes.find((n) => n.id === request.source)?.data.node;
  const target = nodes.find((n) => n.id === request.target)?.data.node;
  if (!source || !target) return { ok: false, reason: 'connect.missing' };
  if (source.id === target.id) return { ok: false, reason: 'connect.self' };
  if (edges.some((e) => e.source === source.id && (e.sourceHandle ?? defaultPort) === port && e.target === target.id)) return { ok: false, reason: 'connect.exists' };
  const from = catalogue.get(source.type);
  const to = catalogue.get(target.type);

  if (kind === 'agent') return agentVerdict(source, target, catalogue, nodes, edges);
  if (!hasPort(from, source.config, port)) return { ok: false, reason: 'connect.noPort' };
  if (!hasInput(to)) return { ok: false, reason: 'connect.noInput' };

  if (kind === 'flow' && reaches(edges, target.id, source.id)) return { ok: false, reason: 'connect.cycle' };
  if (kind === 'team') {
    const pattern = (context.settings as { pattern?: string } | undefined)?.pattern;
    const into = edges.filter((e) => e.target === target.id).length;
    const outOf = edges.filter((e) => e.source === source.id).length;
    if ((pattern === 'supervisor' || pattern === 'sequential') && into > 0) return { ok: false, reason: 'connect.oneParent' };
    if (pattern === 'sequential' && outOf > 0) return { ok: false, reason: 'connect.chain' };
    if (reaches(edges, target.id, source.id) && pattern !== 'handoff') return { ok: false, reason: 'connect.cycle' };
  }
  if (kind === 'context') {
    const a = hint(from, 'lane');
    const b = hint(to, 'lane');
    if (a !== undefined && b !== undefined && a !== b) return { ok: false, reason: 'connect.lanes' };
    const sa = Number(hint(from, 'stage') ?? 0);
    const sb = Number(hint(to, 'stage') ?? 0);
    if (sa > 0 && sb > 0 && sb <= sa) return { ok: false, reason: 'connect.stageOrder' };
  }
  return { ok: true };
}

function agentVerdict(source: CanvasNodeDocument, target: CanvasNodeDocument, catalogue: Catalogue, nodes: readonly StepNode[], edges: readonly LinkEdge[]): Verdict {
  const from = catalogue.get(source.type);
  const to = catalogue.get(target.type);
  if (visualType(to) !== 'hub') return { ok: false, reason: 'connect.agentHub' };
  const port = attachmentPort(from);
  if (port === undefined) return { ok: false, reason: 'connect.agentHub' };
  if (!(to?.inputs ?? []).some((i) => i.name === port)) return { ok: false, reason: 'connect.wrongSide' };
  if (edges.some((e) => e.source === source.id)) return { ok: false, reason: 'connect.attachedOnce' };
  const single = (hint(to, 'single') ?? '').split(',').includes(port);
  const typeOf = (id: string) => nodes.find((n) => n.id === id)?.data.node.type ?? '';
  if (single && edges.some((e) => e.target === target.id && attachmentPort(catalogue.get(typeOf(e.source))) === port)) return { ok: false, reason: 'connect.onlyOne' };
  return { ok: true };
}
