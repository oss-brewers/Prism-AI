// @vitest-environment node
// The canvas's pure core (L10, section 6): the serializer's round trip over the golden documents, the store's commands with their patches and
// inverses, coalescing, the bound and paste, and the connection verdicts of each kind.
import { describe, expect, it } from 'vitest';
import { catalogueFixture, goldenDocuments } from '@/test/canvasFixtures';
import { indexCatalogue } from './catalogue';
import { verdict } from './connect';
import { emptyDocument, type CanvasDocument, type CanvasKind } from './document';
import { canonical, toDocument, toFlow } from './serializer';
import { coalesceMs, createCanvasStore, historyBound } from './store';

const fixture = catalogueFixture();
const catalogueOf = (kind: CanvasKind) => indexCatalogue(fixture.kinds[kind]);

describe('serializer', () => {
  it.each(goldenDocuments().map((g) => [g.name, g.document] as const))('%s round-trips in canonical form', (_name, document) => {
    const flow = toFlow(document, catalogueOf(document.kind));
    const back = toDocument(flow.base, flow.nodes, flow.edges);
    expect(canonical(back)).toBe(canonical(document));
  });

  it('keeps properties it does not know, on the document, a node and an edge', () => {
    const document = { ...emptyDocument('flow'), 'x-future': { a: 1 }, nodes: [{ id: 'begin', type: 'begin', 'x-note': 'kept' }], edges: [{ from: 'begin', to: 'begin', weight: 2 }] } as CanvasDocument;
    const flow = toFlow(document, catalogueOf('flow'));
    const back = toDocument(flow.base, flow.nodes, flow.edges);
    expect(back['x-future']).toEqual({ a: 1 });
    expect(back.nodes[0]!['x-note']).toBe('kept');
    expect(back.edges[0]!.weight).toBe(2);
  });

  it('orders the canonical form whatever the order on the canvas', () => {
    const a = { ...emptyDocument('flow'), nodes: [{ id: 'b', type: 'message' }, { id: 'a', type: 'message' }], edges: [{ from: 'b', to: 'a' }, { from: 'a', to: 'b' }] };
    const b = { ...emptyDocument('flow'), nodes: [{ id: 'a', type: 'message' }, { id: 'b', type: 'message' }], edges: [{ from: 'a', to: 'b' }, { from: 'b', to: 'a' }], layout: { a: { x: 9, y: 9 } } };
    expect(canonical(a)).toBe(canonical(b));
  });
});

function flowStore(now: () => number = Date.now) {
  return createCanvasStore({ ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin', config: { mode: 'conversational' } }], layout: { begin: { x: 0, y: 0 } } }, catalogueOf('flow'), now);
}

describe('canvasStore', () => {
  it('adds a node with its defaults and the lowest free id, and undoes and redoes it', () => {
    const store = flowStore();
    const id = store.getState().addNode('message', { x: 200, y: 0 });
    expect(id).toBe('message-1');
    expect(store.getState().addNode('message', { x: 400, y: 0 })).toBe('message-2');
    store.getState().undo();
    expect(store.getState().nodes.map((n) => n.id)).toEqual(['begin', 'message-1']);
    store.getState().redo();
    expect(store.getState().nodes.map((n) => n.id)).toEqual(['begin', 'message-1', 'message-2']);
    expect(store.getState().document().nodes[1]).toMatchObject({ type: 'message', name: 'Message', config: {} });
  });

  it('removes a node with its connections in one patch', () => {
    const store = flowStore();
    const id = store.getState().addNode('message', { x: 200, y: 0 })!;
    store.getState().connect({ source: 'begin', target: id });
    store.getState().removeNodes([id]);
    expect(store.getState().edges).toHaveLength(0);
    store.getState().undo();
    expect(store.getState().edges).toHaveLength(1);
    expect(store.getState().nodes).toHaveLength(2);
  });

  it('inserts a node into an edge in one patch', () => {
    const store = flowStore();
    const reply = store.getState().addNode('message', { x: 400, y: 0 })!;
    store.getState().connect({ source: 'begin', target: reply });
    const edge = store.getState().edges[0]!.id;
    const web = store.getState().insertOnEdge('http-request', edge, { x: 200, y: 0 })!;
    expect(store.getState().edges.map((e) => `${e.source}->${e.target}`)).toEqual([`begin->${web}`, `${web}->${reply}`]);
    store.getState().undo();
    expect(store.getState().edges.map((e) => `${e.source}->${e.target}`)).toEqual([`begin->${reply}`]);
  });

  it('folds edits of one field within 800 ms into one patch, and not beyond', () => {
    let clock = 0;
    const store = flowStore(() => clock);
    const id = store.getState().addNode('message', { x: 0, y: 0 })!;
    for (const text of ['H', 'He', 'Hey']) {
      clock += 100;
      store.getState().updateConfig(id, { text }, 'text');
    }
    expect(store.getState().past).toHaveLength(2);
    clock += coalesceMs + 1;
    store.getState().updateConfig(id, { text: 'Hey!' }, 'text');
    expect(store.getState().past).toHaveLength(3);
    store.getState().undo();
    store.getState().undo();
    expect(store.getState().document().nodes[1]!.config).toEqual({});
  });

  it('keeps at most 200 patches', () => {
    let clock = 0;
    const store = flowStore(() => (clock += 1000));
    for (let i = 0; i < historyBound + 20; i += 1) store.getState().rename('begin', `Start ${i}`);
    expect(store.getState().past).toHaveLength(historyBound);
  });

  it('pastes nodes under new ids, rewriting the references among them', () => {
    const store = flowStore();
    const web = store.getState().addNode('http-request', { x: 0, y: 100 })!;
    const reply = store.getState().addNode('message', { x: 0, y: 200 })!;
    store.getState().updateConfig(reply, { text: `{{${web}.body}} and {{begin.query}}` });
    store.getState().connect({ source: web, target: reply });
    const pasted = store.getState().paste(store.getState().copy([web, reply]));
    expect(pasted).toEqual(['http-request-2', 'message-2']);
    const doc = store.getState().document();
    expect(doc.nodes.find((n) => n.id === 'message-2')!.config).toEqual({ text: '{{http-request-2.body}} and {{begin.query}}' });
    expect(doc.edges.some((e) => e.from === 'http-request-2' && e.to === 'message-2')).toBe(true);
    expect([...store.getState().selection]).toEqual(pasted);
  });

  it('refuses every command while read-only, and loading clears the history', () => {
    const store = flowStore();
    store.getState().addNode('message', { x: 0, y: 0 });
    store.getState().setReadOnly('locked');
    expect(store.getState().addNode('message', { x: 0, y: 0 })).toBeNull();
    store.getState().undo();
    expect(store.getState().nodes).toHaveLength(2);
    store.getState().setReadOnly(false);
    store.getState().load(emptyDocument('flow'));
    expect(store.getState().past).toHaveLength(0);
  });

  it('attaches to the agent on the side of the attachment\'s type', () => {
    const store = createCanvasStore({ ...emptyDocument('agent'), nodes: [{ id: 'agent', type: 'agent', config: {} }] }, catalogueOf('agent'));
    const tool = store.getState().attach('tool')!;
    expect(store.getState().document().edges).toEqual([{ from: tool, to: 'agent', port: 'attach' }]);
  });
});

describe('connect', () => {
  const ctx = (kind: CanvasKind, document: CanvasDocument) => {
    const catalogue = catalogueOf(kind);
    const flow = toFlow(document, catalogue);
    return { kind, catalogue, nodes: flow.nodes, edges: flow.edges, settings: document.settings };
  };
  const flowDoc: CanvasDocument = { ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin' }, { id: 'a', type: 'message', config: { text: 'a' } }, { id: 'b', type: 'switch', config: { cases: [{ port: 'yes' }] } }], edges: [{ from: 'begin', to: 'a' }] };

  it.each([
    ['a step to itself', { source: 'a', target: 'a' }, 'connect.self'],
    ['twice', { source: 'begin', target: 'a' }, 'connect.exists'],
    ['into the start', { source: 'a', target: 'begin' }, 'connect.noInput'],
    ['by a port the step lacks', { source: 'begin', sourcePort: 'nope', target: 'b' }, 'connect.noPort'],
    ['back on itself', { source: 'a', target: 'b' }, null],
    ['by a configured port', { source: 'b', sourcePort: 'yes', target: 'a' }, 'connect.cycle'],
  ] as const)('flow: %s', (_name, request, reason) => {
    const doc = _name === 'by a configured port' ? { ...flowDoc, edges: [...flowDoc.edges, { from: 'a', to: 'b' }] } : flowDoc;
    const v = verdict(ctx('flow', doc), request);
    expect(v.ok ? null : v.reason).toBe(reason);
  });

  it('agent: attachments to the hub only, on their side, once; one sandbox', () => {
    const doc: CanvasDocument = { ...emptyDocument('agent'), nodes: [{ id: 'agent', type: 'agent' }, { id: 't', type: 'tool' }, { id: 'u', type: 'tool' }, { id: 's1', type: 'sandbox' }, { id: 's2', type: 'sandbox' }], edges: [{ from: 's1', to: 'agent', port: 'attach' }] };
    const c = ctx('agent', doc);
    expect(verdict(c, { source: 't', target: 'agent' })).toEqual({ ok: true });
    expect(verdict(c, { source: 't', target: 'u' })).toEqual({ ok: false, reason: 'connect.agentHub' });
    expect(verdict(c, { source: 's2', target: 'agent' })).toEqual({ ok: false, reason: 'connect.onlyOne' });
    expect(verdict(c, { source: 's1', target: 'agent' })).toEqual({ ok: false, reason: 'connect.attachedOnce' });
  });

  it('team: a supervisor\'s member has one parent; a sequence is a chain', () => {
    const base = { nodes: [{ id: 'lead', type: 'lead' }, { id: 'm1', type: 'member' }, { id: 'm2', type: 'member' }], edges: [{ from: 'lead', to: 'm1' }] };
    expect(verdict(ctx('team', { ...emptyDocument('team'), ...base, settings: { pattern: 'supervisor' } }), { source: 'm2', target: 'm1' })).toEqual({ ok: false, reason: 'connect.oneParent' });
    expect(verdict(ctx('team', { ...emptyDocument('team'), ...base, settings: { pattern: 'sequential' } }), { source: 'lead', target: 'm2' })).toEqual({ ok: false, reason: 'connect.chain' });
    expect(verdict(ctx('team', { ...emptyDocument('team'), ...base, settings: { pattern: 'handoff' } }), { source: 'm1', target: 'm2' })).toEqual({ ok: true });
  });

  it('context: the lanes stay apart and stages go forward', () => {
    const doc: CanvasDocument = { ...emptyDocument('context'), nodes: [{ id: 'p', type: 'parse' }, { id: 'c', type: 'chunk' }, { id: 's', type: 'strategy' }, { id: 'a', type: 'answer-settings' }], edges: [] };
    const c = ctx('context', doc);
    expect(verdict(c, { source: 'p', target: 'c' })).toEqual({ ok: true });
    expect(verdict(c, { source: 'c', target: 'p' })).toEqual({ ok: false, reason: 'connect.stageOrder' });
    expect(verdict(c, { source: 'c', target: 'a' })).toEqual({ ok: false, reason: 'connect.lanes' });
  });
});
