// Passes 1 to 4 of the validator in the client (L03, sections 2 and 3; L10, section 6.8), so that the checklist answers as the builder types.
// Kind-specific structure is read from the descriptors (role, uiHints.port, single, teamRole, lane, stage, source, route, bodyScope, ownScope,
// answers), never from type names, apart from `begin`, the one type the flow's rules name. Findings are ordered by pass, node, pointer, code;
// pass 1 errors stop everything, pass 2 errors stop pass 4.
import type { NodeDescriptor } from '@/api/pending';
import { attachmentPort, hasInput, hasPort, hint, visualType, type Catalogue } from '../catalogue';
import {
  currentSchemaVersion, errorPort, idPattern, keyPattern, limits, portOf, reservedIds,
  type CanvasDocument, type CanvasGraphDocument, type CanvasNodeDocument,
} from '../document';
import { graphOf, reachableFrom, dominators, dominates } from '../reach';
import { parseText, stringsOf, systemKeys } from '../references';
import { rules, type Severity } from './rules';

export interface CanvasFinding {
  code: string;
  severity: Severity;
  nodeId?: string;
  pointer?: string;
  arguments?: Record<string, string>;
}

export interface ValidationInput {
  catalogue: Catalogue;
  /** Capabilities of the deployment; a type that needs one it lacks is an error. */
  capabilities?: ReadonlySet<string>;
}

const kinds = new Set(['agent', 'team', 'flow', 'context']);
const beginType = 'begin';

class Findings {
  readonly list: CanvasFinding[] = [];
  add(code: string, at: { nodeId?: string | undefined; pointer?: string | undefined; arguments?: Record<string, string> } = {}): void {
    const rule = rules[code]!;
    this.list.push({
      code, severity: rule.severity,
      ...(at.nodeId !== undefined ? { nodeId: at.nodeId } : {}),
      ...(at.pointer !== undefined ? { pointer: at.pointer } : {}),
      ...(at.arguments ? { arguments: at.arguments } : {}),
    });
  }
  errorsOf(pass: number): boolean {
    return this.list.some((f) => f.severity === 'error' && rules[f.code]!.pass === pass);
  }
}

interface Located {
  node: CanvasNodeDocument;
  pointer: string;
  graphPointer: string;
  parent: CanvasNodeDocument | null;
  depth: number;
}

function locate(graph: CanvasGraphDocument, prefix = '', parent: CanvasNodeDocument | null = null, depth = 1): Located[] {
  const out: Located[] = [];
  (graph.nodes ?? []).forEach((node, i) => {
    const pointer = `${prefix}/nodes/${i}`;
    out.push({ node, pointer, graphPointer: prefix, parent, depth });
    if (node.body) out.push(...locate(node.body, `${pointer}/body`, node, depth + 1));
  });
  return out;
}

function graphs(graph: CanvasGraphDocument, prefix = '', owner: CanvasNodeDocument | null = null): { graph: CanvasGraphDocument; prefix: string; owner: CanvasNodeDocument | null }[] {
  const out = [{ graph, prefix, owner }];
  (graph.nodes ?? []).forEach((node, i) => { if (node.body) out.push(...graphs(node.body, `${prefix}/nodes/${i}/body`, node)); });
  return out;
}

function canonicalSize(document: CanvasDocument): number {
  const { layout: _layout, ...rest } = document;
  return new TextEncoder().encode(JSON.stringify(rest)).length;
}

// ---- Pass 1: the document ------------------------------------------------------------------------------------------------------------------

function pass1(document: CanvasDocument, f: Findings): void {
  if (document.schemaVersion !== currentSchemaVersion) f.add('CNV-102', { pointer: '/schemaVersion', arguments: { version: String(document.schemaVersion) } });
  if (!kinds.has(document.kind) || !Array.isArray(document.nodes) || !Array.isArray(document.edges)) {
    f.add('CNV-101', { pointer: '' });
    return;
  }
  const seen = new Set<string>();
  let count = 0;
  let edges = 0;
  for (const g of graphs(document)) {
    g.graph.edges?.forEach((e, i) => {
      edges += 1;
      if (typeof e.from !== 'string' || typeof e.to !== 'string') f.add('CNV-101', { pointer: `${g.prefix}/edges/${i}` });
    });
  }
  for (const { node, pointer, depth } of locate(document)) {
    count += 1;
    if (typeof node.id !== 'string' || typeof node.type !== 'string') {
      f.add('CNV-101', { pointer });
      continue;
    }
    if (!idPattern.test(node.id) || reservedIds.has(node.id)) f.add('CNV-103', { nodeId: node.id, pointer: `${pointer}/id`, arguments: { id: node.id } });
    else if (seen.has(node.id)) f.add('CNV-103', { nodeId: node.id, pointer: `${pointer}/id`, arguments: { id: node.id } });
    seen.add(node.id);
    if (depth > limits.nesting) f.add('CNV-104', { nodeId: node.id, pointer });
  }
  if (count > limits.nodes || edges > limits.edges || canonicalSize(document) > limits.bytes) f.add('CNV-104', { pointer: '' });
  for (const scope of ['conversation', 'environment'] as const) {
    const keys = new Set<string>();
    (document.variables?.[scope] ?? []).forEach((v, i) => {
      const pointer = `/variables/${scope}/${i}`;
      if (typeof v.key !== 'string' || !keyPattern.test(v.key) || keys.has(v.key)) f.add('CNV-105', { pointer, arguments: { key: String(v.key) } });
      keys.add(v.key);
      if (scope === 'environment') {
        const entry = v as { secret?: boolean; credential?: string; value?: string };
        if (entry.secret ? (entry.credential === undefined || entry.value !== undefined) : entry.credential !== undefined) f.add('CNV-106', { pointer, arguments: { key: String(v.key) } });
      }
    });
  }
}

// ---- Pass 2: structure ---------------------------------------------------------------------------------------------------------------------

function pass2(document: CanvasDocument, catalogue: Catalogue, f: Findings): void {
  const located = locate(document);
  const counts = new Map<string, number>();
  for (const { node, pointer } of located) {
    const descriptor = catalogue.get(node.type);
    const n = (counts.get(node.type) ?? 0) + 1;
    counts.set(node.type, n);
    if (descriptor && !descriptor.repeatable && n > 1) f.add('CNV-204', { nodeId: node.id, pointer, arguments: { type: descriptor.displayName } });
  }

  for (const { graph, prefix, owner } of graphs(document)) {
    const ids = new Set(graph.nodes.map((n) => n.id));
    const byId = new Map(graph.nodes.map((n) => [n.id, n]));
    graph.edges.forEach((e, i) => {
      const pointer = `${prefix}/edges/${i}`;
      if (!ids.has(e.from) || !ids.has(e.to)) {
        f.add('CNV-201', { nodeId: ids.has(e.from) ? e.from : undefined, pointer });
        return;
      }
      const source = byId.get(e.from)!;
      const descriptor = catalogue.get(source.type);
      if (descriptor && document.kind !== 'agent' && !hasPort(descriptor, source.config, portOf(e))) f.add('CNV-202', { nodeId: e.from, pointer, arguments: { port: portOf(e) } });
    });
    if (document.kind !== 'team' && document.kind !== 'agent') {
      graph.nodes.forEach((node, i) => {
        const descriptor = catalogue.get(node.type);
        // A node of a body with no edge into it is one of the body's entries, which take their input from the container (CNV-208 for a
        // body that may have only one).
        if (owner === null && descriptor && hasInput(descriptor) && !graph.edges.some((e) => e.to === node.id) && node.type !== beginType) {
          f.add('CNV-203', { nodeId: node.id, pointer: `${prefix}/nodes/${i}` });
        }
      });
    }
    if (document.kind === 'flow') flowStructure(graph, prefix, owner, catalogue, f);
  }
  if (document.kind === 'agent') agentStructure(document, catalogue, f);
  if (document.kind === 'team') teamStructure(document, catalogue, f);
  if (document.kind === 'context') contextStructure(document, catalogue, f);
}

function flowStructure(graph: CanvasGraphDocument, prefix: string, owner: CanvasNodeDocument | null, catalogue: Catalogue, f: Findings): void {
  const g = graphOf(graph);
  const pointerOf = (id: string) => `${prefix}/nodes/${graph.nodes.findIndex((n) => n.id === id)}`;
  let entry: string | undefined;
  if (owner === null) {
    const begins = graph.nodes.filter((n) => n.type === beginType);
    if (begins.length === 0) f.add('CNV-205', { pointer: `${prefix}/nodes` });
    begins.slice(1).forEach((b) => f.add('CNV-205', { nodeId: b.id, pointer: pointerOf(b.id) }));
    const begin = begins[0];
    if (begin && graph.edges.some((e) => e.to === begin.id)) f.add('CNV-205', { nodeId: begin.id, pointer: pointerOf(begin.id) });
    entry = begin?.id;
    if (begin) {
      const reachable = reachableFrom(g, begin.id);
      for (const n of graph.nodes) if (!reachable.has(n.id)) f.add('CNV-206', { nodeId: n.id, pointer: pointerOf(n.id) });
      const mode = (begin.config as { mode?: string } | undefined)?.mode ?? 'conversational';
      if (mode === 'conversational' && ![...reachable].some((id) => hint(catalogue.get(graph.nodes.find((n) => n.id === id)!.type), 'answers') === 'true')) {
        f.add('CNV-209', { nodeId: begin.id, pointer: pointerOf(begin.id) });
      }
    }
  } else {
    // A run begins once: a begin inside a body is one more.
    graph.nodes.forEach((n, i) => { if (n.type === beginType) f.add('CNV-205', { nodeId: n.id, pointer: `${prefix}/nodes/${i}` }); });
    entry = entriesOf(graph)[0] ?? graph.nodes[0]?.id;
  }
  // A cycle is allowed only inside a loop's body.
  const loopBody = owner !== null && hint(catalogue.get(owner.type), 'bodyScope') === 'loop';
  if (!loopBody) {
    const state = new Map<string, 'open' | 'done'>();
    const closing = new Set<number>();
    const visit = (id: string) => {
      state.set(id, 'open');
      graph.edges.forEach((e, i) => {
        if (e.from !== id || !g.successors.has(e.to)) return;
        const s = state.get(e.to);
        if (s === 'open') closing.add(i);
        else if (s === undefined) visit(e.to);
      });
      state.set(id, 'done');
    };
    const roots = entry !== undefined ? [entry, ...g.nodes.filter((n) => n !== entry)] : g.nodes;
    for (const id of roots) if (!state.has(id)) visit(id);
    for (const i of [...closing].sort((a, b) => a - b)) f.add('CNV-207', { nodeId: graph.edges[i]!.from, pointer: `${prefix}/edges/${i}` });
  }
  graph.nodes.forEach((node, i) => {
    const descriptor = catalogue.get(node.type);
    if (visualType(descriptor) !== 'container') return;
    if ((node.body?.nodes.length ?? 0) === 0) f.add('CNV-208', { nodeId: node.id, pointer: `${prefix}/nodes/${i}` });
    else if (hint(descriptor, 'bodyScope') !== undefined && entriesOf(node.body!).length > 1) f.add('CNV-208', { nodeId: node.id, pointer: `${prefix}/nodes/${i}` });
  });
}

/** The entries of a body: its nodes no edge enters, in document order (L03, section 2.3). */
function entriesOf(graph: CanvasGraphDocument): string[] {
  const g = graphOf(graph);
  return graph.nodes.filter((n) => (g.predecessors.get(n.id) ?? []).length === 0).map((n) => n.id);
}

function agentStructure(document: CanvasDocument, catalogue: Catalogue, f: Findings): void {
  const hubs = document.nodes.map((n, i) => ({ n, i })).filter(({ n }) => visualType(catalogue.get(n.type)) === 'hub');
  if (hubs.length !== 1) {
    if (hubs.length === 0) f.add('CNV-210', { pointer: '/nodes' });
    hubs.slice(1).forEach(({ n, i }) => f.add('CNV-210', { nodeId: n.id, pointer: `/nodes/${i}` }));
    return;
  }
  const hub = hubs[0]!.n;
  const hubDescriptor = catalogue.get(hub.type);
  const single = new Set((hint(hubDescriptor, 'single') ?? '').split(',').filter(Boolean));
  const perPort = new Map<string, string[]>();
  document.nodes.forEach((node, i) => {
    if (node === hub) return;
    const descriptor = catalogue.get(node.type);
    if (!descriptor) return;
    const port = attachmentPort(descriptor);
    const outgoing = document.edges.filter((e) => e.from === node.id || e.to === node.id);
    const ok = port !== undefined && outgoing.length === 1 && outgoing[0]!.from === node.id && outgoing[0]!.to === hub.id;
    if (!ok) f.add('CNV-211', { nodeId: node.id, pointer: `/nodes/${i}` });
    if (port !== undefined) perPort.set(port, [...(perPort.get(port) ?? []), node.id]);
  });
  for (const port of single) {
    const on = perPort.get(port) ?? [];
    on.slice(1).forEach((id) => f.add('CNV-212', { nodeId: id, pointer: `/nodes/${document.nodes.findIndex((n) => n.id === id)}`, arguments: { port } }));
  }
}

function teamStructure(document: CanvasDocument, catalogue: Catalogue, f: Findings): void {
  const pattern = (document.settings as { pattern?: string } | undefined)?.pattern;
  const roleOf = (n: CanvasNodeDocument) => hint(catalogue.get(n.type), 'teamRole');
  const of = (role: string) => document.nodes.filter((n) => roleOf(n) === role);
  const wants: Record<string, string | null> = { supervisor: 'lead', handoff: 'entry', sequential: null, concurrent: 'combine', group: 'manager' };
  if (pattern === undefined || !(pattern in wants)) {
    f.add('CNV-220', { pointer: '/settings/pattern' });
    return;
  }
  const head = wants[pattern]!;
  for (const role of ['lead', 'entry', 'combine', 'manager']) {
    const nodes = of(role);
    const allowed = role === head ? 1 : 0;
    if (role === head && nodes.length === 0) f.add('CNV-220', { pointer: '/nodes', arguments: { role } });
    nodes.slice(allowed).forEach((n) => f.add('CNV-220', { nodeId: n.id, pointer: `/nodes/${document.nodes.indexOf(n)}`, arguments: { role } }));
  }
  const g = graphOf(document);
  if (pattern === 'supervisor' || pattern === 'sequential') {
    // A tree from the lead, or a single chain: no node has two incoming connections.
    for (const n of document.nodes) {
      if ((g.predecessors.get(n.id)?.length ?? 0) > 1) f.add('CNV-220', { nodeId: n.id, pointer: `/nodes/${document.nodes.indexOf(n)}` });
    }
  }
  if (pattern === 'sequential') {
    for (const n of document.nodes) if ((g.successors.get(n.id)?.length ?? 0) > 1) f.add('CNV-220', { nodeId: n.id, pointer: `/nodes/${document.nodes.indexOf(n)}` });
  }
  if (head === 'lead' || head === 'entry') {
    const start = of(head)[0];
    if (start) {
      const reachable = reachableFrom(g, start.id);
      for (const n of document.nodes) if (!reachable.has(n.id)) f.add('CNV-221', { nodeId: n.id, pointer: `/nodes/${document.nodes.indexOf(n)}` });
    }
  }
}

function contextStructure(document: CanvasDocument, catalogue: Catalogue, f: Findings): void {
  const d = (n: CanvasNodeDocument) => catalogue.get(n.type);
  const laneOf = (id: string) => hint(d(document.nodes.find((n) => n.id === id) ?? { id, type: '' }), 'lane');
  document.edges.forEach((e, i) => {
    const a = laneOf(e.from);
    const b = laneOf(e.to);
    if (a !== undefined && b !== undefined && a !== b) f.add('CNV-230', { nodeId: e.from, pointer: `/edges/${i}` });
  });
  const datasets = document.nodes.filter((n) => hint(d(n), 'source') === 'true');
  if (datasets.length === 0) f.add('CNV-233', { pointer: '/nodes' });
  const g = graphOf(document);
  const byId = new Map(document.nodes.map((n) => [n.id, n]));
  for (const route of document.nodes.filter((n) => hint(d(n), 'route') === 'true')) {
    const from = g.predecessors.get(route.id) ?? [];
    if (!from.some((p) => hint(d(byId.get(p)!), 'source') === 'true')) f.add('CNV-233', { nodeId: route.id, pointer: `/nodes/${document.nodes.indexOf(route)}` });
  }
  // Each route (or a dataset without routes) is a chain of stages in their fixed order, each at most once, with the required ones present.
  const starts = document.nodes.filter((n) => hint(d(n), 'route') === 'true' || (hint(d(n), 'source') === 'true' && !(g.successors.get(n.id) ?? []).some((s) => hint(d(byId.get(s)!), 'route') === 'true')));
  const required = [...catalogue.values()].filter((x) => hint(x, 'stageRequired') === 'true').map((x) => Number(hint(x, 'stage')));
  for (const start of starts) {
    const orders: number[] = [];
    let at: string | undefined = (g.successors.get(start.id) ?? [])[0];
    const seen = new Set<string>();
    while (at !== undefined && !seen.has(at)) {
      seen.add(at);
      const stage = hint(d(byId.get(at)!), 'stage');
      if (stage !== undefined) orders.push(Number(stage));
      at = (g.successors.get(at) ?? [])[0];
    }
    const ordered = orders.every((o, i) => i === 0 || o > orders[i - 1]!);
    if (!ordered || required.some((r) => !orders.includes(r))) f.add('CNV-231', { nodeId: start.id, pointer: `/nodes/${document.nodes.indexOf(start)}` });
  }
}

// ---- Pass 3: configuration -----------------------------------------------------------------------------------------------------------------

interface Schema {
  type?: string;
  properties?: Record<string, Schema>;
  required?: string[];
  enum?: unknown[];
  minimum?: number;
  maximum?: number;
  'x-accepts'?: string;
}

function typeMatches(type: string | undefined, value: unknown): boolean {
  switch (type) {
    case undefined: return true;
    case 'string': return typeof value === 'string';
    case 'integer': return typeof value === 'number' && Number.isInteger(value);
    case 'number': return typeof value === 'number';
    case 'boolean': return typeof value === 'boolean';
    case 'array': return Array.isArray(value);
    case 'object': return value !== null && typeof value === 'object' && !Array.isArray(value);
    default: return true;
  }
}

function checkConfig(schema: Schema, value: Record<string, unknown>, pointer: string, nodeId: string, f: Findings): void {
  for (const name of schema.required ?? []) {
    const v = value[name];
    if (v === undefined || v === null || v === '') f.add('CNV-303', { nodeId, pointer: `${pointer}/${name}`, arguments: { field: name } });
  }
  for (const [name, property] of Object.entries(schema.properties ?? {})) {
    const v = value[name];
    if (v === undefined || name === 'onError') continue;
    // A whole reference keeps its type; whether the field takes it is pass 4's, not a string against the schema's type.
    if (typeof v === 'string' && parseText(v).whole) continue;
    const bad = !typeMatches(property.type, v)
      || (property.enum !== undefined && !property.enum.includes(v))
      || (typeof v === 'number' && ((property.minimum !== undefined && v < property.minimum) || (property.maximum !== undefined && v > property.maximum)));
    if (bad) f.add('CNV-303', { nodeId, pointer: `${pointer}/${name}`, arguments: { field: name } });
  }
}

function pass3(document: CanvasDocument, catalogue: Catalogue, capabilities: ReadonlySet<string> | undefined, f: Findings): void {
  for (const { node, pointer, graphPointer } of locate(document)) {
    const descriptor: NodeDescriptor | undefined = catalogue.get(node.type);
    if (!descriptor) {
      f.add('CNV-301', { nodeId: node.id, pointer: `${pointer}/type`, arguments: { type: node.type } });
      continue;
    }
    const missing = capabilities ? descriptor.requires.filter((c) => !capabilities.has(c)) : [];
    if (missing.length > 0) f.add('CNV-302', { nodeId: node.id, pointer, arguments: { capability: missing.join(', ') } });
    checkConfig(descriptor.configSchema as Schema, node.config ?? {}, `${pointer}/config`, node.id, f);
    const onError = node.config?.onError as { retries?: unknown; delayMs?: unknown; action?: unknown; defaultOutputs?: unknown } | undefined;
    if (onError !== undefined) {
      const graph = graphPointer === '' ? document : graphAt(document, graphPointer);
      const errorConnected = graph.edges.some((e) => e.from === node.id && e.port === errorPort);
      const bad = (onError.retries !== undefined && (typeof onError.retries !== 'number' || onError.retries < 0 || onError.retries > 10))
        || (onError.delayMs !== undefined && (typeof onError.delayMs !== 'number' || onError.delayMs < 0 || onError.delayMs > 300_000))
        || (onError.action !== undefined && !['fail', 'default', 'branch'].includes(String(onError.action)))
        || (onError.action === 'branch' && !errorConnected)
        || (onError.action === 'default' && (onError.defaultOutputs === null || typeof onError.defaultOutputs !== 'object'));
      if (bad) f.add('CNV-305', { nodeId: node.id, pointer: `${pointer}/config/onError` });
    }
  }
}

function graphAt(document: CanvasDocument, pointer: string): CanvasGraphDocument {
  return pointer.split('/').filter(Boolean).reduce<unknown>((v, part) => (v as Record<string, unknown>)[part], document) as CanvasGraphDocument;
}

// ---- Pass 4: references --------------------------------------------------------------------------------------------------------------------

function pass4(document: CanvasDocument, catalogue: Catalogue, f: Findings): void {
  const conv = new Set((document.variables?.conversation ?? []).map((v) => v.key));
  const env = new Map((document.variables?.environment ?? []).map((v) => [v.key, v]));
  const located = locate(document);
  const where = new Map(located.map((l) => [l.node.id, l]));
  const analysis = new Map<string, { idom: Map<string, string>; g: ReturnType<typeof graphOf>; branches: { idom: Map<string, string>; reach: Set<string> }[] }>();
  const analyse = (graphPointer: string) => {
    let a = analysis.get(graphPointer);
    if (!a) {
      const graph = graphPointer === '' ? document : graphAt(document, graphPointer);
      const g = graphOf(graph);
      const entries = graphPointer === '' ? [graph.nodes.find((n) => n.type === beginType)?.id].filter((e): e is string => e !== undefined)
        : entriesOf(graph).length > 0 ? entriesOf(graph) : [graph.nodes[0]?.id].filter((e): e is string => e !== undefined);
      const branches = entries.map((entry) => ({ idom: dominators(g, entry), reach: reachableFrom(g, entry) }));
      a = { g, idom: branches[0]?.idom ?? new Map(), branches };
      analysis.set(graphPointer, a);
    }
    return a;
  };
  const ancestors = (l: Located): Located[] => {
    const out: Located[] = [];
    let at = l.parent;
    while (at) {
      const p = where.get(at.id)!;
      out.push(p);
      at = p.parent;
    }
    return out;
  };

  for (const l of located) {
    const { node, pointer } = l;
    const descriptor = catalogue.get(node.type);
    const schema = (descriptor?.configSchema ?? {}) as Schema;
    for (const { pointer: inner, text } of stringsOf(node.config ?? {})) {
      if (!text.includes('{{')) continue;
      const at = `${pointer}/config${inner}`;
      const parsed = parseText(text);
      if (parsed.errors.length > 0) f.add('CNV-409', { nodeId: node.id, pointer: at });
      const field = inner.split('/')[1] ?? '';
      const accepts = schema.properties?.[field]?.['x-accepts'];
      for (const ref of parsed.references) {
        const key = ref.path[0] ?? '';
        if (ref.root === 'sys') { if (!systemKeys.includes(key)) f.add('CNV-410', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } }); continue; }
        if (ref.root === 'conv') { if (!conv.has(key)) f.add('CNV-410', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } }); continue; }
        if (ref.root === 'env') {
          const entry = env.get(key);
          if (!entry) f.add('CNV-410', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          else if (entry.secret && accepts !== 'credential') f.add('CNV-408', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          continue;
        }
        if (ref.root === 'loop' || ref.root === 'item') {
          // A container gives its body the scope; a node whose type says so (a context layer's route) gives it to its own configuration.
          const own = hint(catalogue.get(node.type), 'ownScope') === ref.root;
          if (!own && !ancestors(l).some((a) => hint(catalogue.get(a.node.type), 'bodyScope') === ref.root)) f.add('CNV-411', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          continue;
        }
        if (document.kind !== 'flow') continue;
        if (ref.root === node.id) { f.add('CNV-404', { nodeId: node.id, pointer: at }); continue; }
        const target = where.get(ref.root);
        if (!target) { f.add('CNV-401', { nodeId: node.id, pointer: at, arguments: { reference: ref.text }, }); continue; }
        if (target.graphPointer === l.graphPointer) {
          const { g, branches } = analyse(l.graphPointer);
          // A parallel's branches are analysed apart: one cannot read another's nodes (CNV-406).
          if (branches.length > 1 && !branches.some((b) => b.reach.has(target.node.id) && b.reach.has(node.id))) { f.add('CNV-406', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } }); continue; }
          const reaching = branches.filter((b) => b.idom.has(node.id));
          if (reaching.length > 0 && reaching.every((b) => dominates(b.idom, target.node.id, node.id))) {
            const values = descriptorValues(catalogue, target.node);
            if (values.length > 0 && key !== '' && !values.includes(key)) f.add('CNV-407', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          } else if (reachableFrom(g, target.node.id).has(node.id)) f.add('CNV-402', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          else f.add('CNV-401', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          continue;
        }
        const enclosing = ancestors(l).find((a) => a.graphPointer === target.graphPointer);
        if (enclosing) {
          const { branches } = analyse(target.graphPointer);
          const reaching = branches.filter((b) => b.idom.has(enclosing.node.id));
          if (!(reaching.length > 0 && reaching.every((b) => dominates(b.idom, target.node.id, enclosing.node.id)))) f.add('CNV-403', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
          continue;
        }
        f.add('CNV-405', { nodeId: node.id, pointer: at, arguments: { reference: ref.text } });
      }
    }
  }
}

function descriptorValues(catalogue: Catalogue, node: CanvasNodeDocument): string[] {
  return (catalogue.get(node.type)?.outputValues ?? []).map((v) => v.name);
}

/** Ordinal, as the server's StringComparer.Ordinal: the two sides must order findings alike. */
function ordinal(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

function order(a: CanvasFinding, b: CanvasFinding): number {
  return rules[a.code]!.pass - rules[b.code]!.pass || ordinal(a.nodeId ?? '', b.nodeId ?? '') || ordinal(a.pointer ?? '', b.pointer ?? '') || ordinal(a.code, b.code);
}

/** Passes 1 to 4 over a document. Never throws: a malformed document gives findings. */
export function validate(document: CanvasDocument, input: ValidationInput): CanvasFinding[] {
  const f = new Findings();
  try {
    pass1(document, f);
    if (!f.errorsOf(1)) {
      pass2(document, input.catalogue, f);
      pass3(document, input.catalogue, input.capabilities, f);
      if (!f.errorsOf(2)) pass4(document, input.catalogue, f);
    }
  } catch {
    f.add('CNV-101', { pointer: '' });
  }
  return f.list.sort(order);
}
