import { NodeChangeset } from '@xyflow/react';
import { describe, expect, it } from 'vitest';

import { defined } from '@/test/canvas';

import { agentCatalogue, loopAgent, pipelineCatalogue, supportAgent, tokenPipeline } from './canvasFixtures';
import { containerSize, documentToCanvas } from './canvasSerializer';
import { createCanvasStore, newNodeId } from './canvasStore';
import type { CanvasDocument, StepNode } from './document';

function storeOf(document: CanvasDocument = supportAgent, catalogue = agentCatalogue) {
  return createCanvasStore(documentToCanvas(document, catalogue), catalogue);
}

function edgesOf(store: ReturnType<typeof storeOf>) {
  return store.getState().edges.map((edge) => `${edge.source}:${edge.sourceHandle ?? 'default'}->${edge.target}`);
}

/** CanvasStateTests (WP-6.15): the editor's store, the single source of truth of the canvas document. */
describe('canvas store', () => {
  it('adds a node with its type defaults and a readable id, and selects it', () => {
    const store = storeOf();
    const id = store.getState().addNode('retrieval', { position: { x: 10, y: 20 } });
    const node = store.getState().nodes.find((candidate) => candidate.id === id);

    expect(id).toBe('retrieval');
    expect(node?.data.config).toEqual({ topN: 8 });
    expect(node?.position).toEqual({ x: 10, y: 20 });
    expect(node?.selected).toBe(true);
    expect(store.getState().focusedId).toBe(id);
    expect(store.getState().revision).toBe(1);
  });

  it('adds a node after a port, connected from it', () => {
    const store = storeOf();
    const id = store.getState().addNode('message', { from: { source: 'route', port: 'order' } });

    expect(edgesOf(store)).toContain(`route:order->${id ?? ''}`);
  });

  it('connects, deletes a node with its edges, and duplicates', () => {
    const store = storeOf();

    expect(store.getState().connect({ source: 'kb', target: 'sorry', sourceHandle: 'default' }).ok).toBe(true);
    expect(edgesOf(store)).toContain('kb:default->sorry');

    store.getState().removeNodes(['kb']);
    expect(store.getState().nodes.some((node) => node.id === 'kb')).toBe(false);
    expect(edgesOf(store).some((edge) => edge.includes('kb'))).toBe(false);

    store.getState().duplicate(['answer']);
    const copy = store.getState().nodes.find((node) => node.id === 'agent');
    expect(copy?.data.config).toEqual(store.getState().nodes.find((node) => node.id === 'answer')?.data.config);
    expect(copy?.position).toEqual({ x: 900 + 32, y: -100 + 32 });
  });

  it('restores the exact document on undo, and the changed one on redo', () => {
    const store = storeOf();
    const original = store.getState().document();
    store.getState().addNode('message', { from: { source: 'reply' } });
    store.getState().connect({ source: 'sorry', target: 'reply' });
    store.getState().updateConfig('answer', { systemPrompt: 'Changed.' });
    store.getState().moveBy('kb', 16, 0);
    store.getState().removeNodes(['route']);
    const changed = store.getState().document();

    for (let step = 0; step < 5; step += 1) {
      store.getState().undo();
    }

    expect(store.getState().document()).toEqual(original);
    expect(store.getState().undoStack).toHaveLength(0);

    for (let step = 0; step < 5; step += 1) {
      store.getState().redo();
    }

    expect(store.getState().document()).toEqual(changed);
  });

  it('makes one undo step of a whole drag, which keeps every other node as it was', () => {
    const store = storeOf();
    const others = store.getState().nodes.filter((node) => node.id !== 'kb');
    const drag = (position: { x: number; y: number }, dragging: boolean) => {
      store.getState().onNodesChange(new NodeChangeset<StepNode>([{ id: 'kb', type: 'position', position, dragging }]));
    };
    drag({ x: 610, y: -100 }, true);
    drag({ x: 620, y: -90 }, true);
    drag({ x: 650, y: -50 }, false);

    expect(store.getState().undoStack).toHaveLength(1);
    expect(store.getState().nodes.filter((node) => node.id !== 'kb')).toEqual(others);
    for (const node of others) {
      // The same objects: the graph library skips nodes whose identity did not change.
      expect(store.getState().nodes).toContain(node);
    }

    store.getState().undo();
    expect(store.getState().nodes.find((node) => node.id === 'kb')?.position).toEqual({ x: 600, y: -100 });
  });

  it('pastes copies under new ids, with their edges and references remapped', () => {
    const store = storeOf();
    store.getState().copy(['kb', 'answer']);
    store.getState().paste();
    const ids = store.getState().nodes.map((node) => node.id);

    expect(ids).toEqual(expect.arrayContaining(['retrieval', 'agent']));
    expect(edgesOf(store)).toContain('retrieval:default->agent');
    expect(store.getState().nodes.find((node) => node.id === 'agent')?.data.config.userPrompt).toBe(
      '{{retrieval.formalized_content}}',
    );
    // The originals are untouched.
    expect(store.getState().nodes.find((node) => node.id === 'answer')?.data.config.userPrompt).toBe(
      '{{kb.formalized_content}}',
    );
    expect(
      new Set(
        store
          .getState()
          .nodes.filter((node) => node.selected)
          .map((node) => node.id),
      ),
    ).toEqual(new Set(['retrieval', 'agent']));
  });

  it('keeps a container with its children: deleting, copying and pasting them together', () => {
    const store = storeOf(loopAgent);
    store.getState().duplicate(['repeat']);
    // A node is not named after a scope of references: the copy of a Loop is loop_node.
    const copy = store.getState().nodes.find((node) => node.id === 'loop_node');
    const children = store.getState().nodes.filter((node) => node.parentId === 'loop_node');

    expect(copy?.type).toBe('container');
    expect(children.map((node) => node.data.nodeType)).toEqual(['agent', 'message']);
    expect(children.every((node) => node.extent === 'parent')).toBe(true);
    // A child keeps its place inside the container; the container moves.
    expect(children[0]?.position).toEqual({ x: 20, y: 70 });
    expect(edgesOf(store)).toContain(`${children[0]?.id ?? ''}:default->${children[1]?.id ?? ''}`);
    const ids = store.getState().nodes.map((node) => node.id);
    expect(ids.indexOf('loop_node')).toBeLessThan(ids.indexOf(defined(children[0]).id));

    store.getState().removeNodes(['repeat']);
    expect(store.getState().nodes.some((node) => ['repeat', 'think', 'note'].includes(node.id))).toBe(false);
    store.getState().undo();
    expect(
      store
        .getState()
        .nodes.filter((node) => node.parentId === 'repeat')
        .map((node) => node.id),
    ).toEqual(['think', 'note']);
  });

  it('adds a node into a container below its header, and keeps it there when it is moved', () => {
    const store = storeOf(loopAgent);
    const id = defined(store.getState().addNode('message', { parentId: 'repeat', position: { x: -40, y: 0 } }));
    const node = () => store.getState().nodes.find((candidate) => candidate.id === id);

    expect(node()?.parentId).toBe('repeat');
    expect(node()?.position).toEqual({ x: 0, y: containerSize.header });
    store.getState().moveBy(id, 0, -100);
    expect(node()?.position.y).toBe(containerSize.header);
    store
      .getState()
      .onNodesChange(new NodeChangeset<StepNode>([{ id, type: 'position', position: { x: 5, y: 2 }, dragging: true }]));
    expect(node()?.position).toEqual({ x: 5, y: containerSize.header });
  });

  it('refuses a connection whose kinds of value differ, a second edge into an input that takes one, and a cycle', () => {
    const store = storeOf();
    store.getState().addNode('summary', { position: { x: 0, y: 400 } });
    store.getState().addNode('summary', { position: { x: 300, y: 400 } });

    expect(store.getState().connect({ source: 'kb', target: 'summary' })).toEqual({ ok: false, reason: 'type' });
    expect(store.getState().connect({ source: 'summary', target: 'summary_2', sourceHandle: 'out' }).ok).toBe(true);
    store.getState().addNode('summary', { position: { x: 0, y: 600 } });
    expect(store.getState().connect({ source: 'summary_3', target: 'summary_2', sourceHandle: 'out' })).toEqual({
      ok: false,
      reason: 'single-input',
    });
    expect(store.getState().connect({ source: 'reply', target: 'kb' })).toEqual({ ok: false, reason: 'cycle' });
    expect(store.getState().announcement?.key).toBe('refused.cycle');
  });

  it('refuses edges into Begin, from a port the node lacks, across containers, twice and to itself', () => {
    const store = storeOf(loopAgent);

    expect(store.getState().connect({ source: 'done', target: 'begin' })).toEqual({ ok: false, reason: 'begin' });
    expect(store.getState().connect({ source: 'begin', target: 'done', sourceHandle: 'error' })).toEqual({
      ok: false,
      reason: 'port',
    });
    expect(store.getState().connect({ source: 'begin', target: 'think' })).toEqual({ ok: false, reason: 'scope' });
    expect(store.getState().connect({ source: 'begin', target: 'repeat' })).toEqual({ ok: false, reason: 'duplicate' });
    expect(store.getState().connect({ source: 'done', target: 'done' })).toEqual({ ok: false, reason: 'self' });
    expect(store.getState().connect({ source: 'nowhere', target: 'done' })).toEqual({ ok: false, reason: 'missing' });
  });

  it('gives a node whose error policy branches an error port', () => {
    const store = storeOf();
    store.getState().updateConfig('kb', { query: 'x', onError: { action: 'branch' } });

    expect(store.getState().connect({ source: 'kb', target: 'sorry', sourceHandle: 'error' }).ok).toBe(true);
  });

  it('adds no second Parser, chunker or Indexer to a pipeline, nor a second Begin', () => {
    const store = storeOf(tokenPipeline, pipelineCatalogue);

    expect(store.getState().addNode('parser')).toBeUndefined();
    expect(store.getState().addNode('chunker.token')).toBeUndefined();
    expect(store.getState().addNode('indexer')).toBeUndefined();
    expect(store.getState().addNode('begin')).toBeUndefined();
    expect(store.getState().announcement?.key).toBe('refused.exhausted');
    expect(store.getState().addNode('transformer')).toBe('transformer');
  });

  it('keeps the keyboard state: focus, connect mode, configuration, dirtiness', () => {
    const store = storeOf();
    store.getState().focus('kb');
    store.getState().startConnecting();
    expect(store.getState().connectingFrom).toBe('kb');
    store.getState().completeConnecting('sorry');
    expect(edgesOf(store)).toContain('kb:default->sorry');
    store.getState().startConnecting();
    store.getState().cancelConnecting();
    expect(store.getState().connectingFrom).toBeNull();
    store.getState().openConfig('kb');
    store.getState().removeNodes();
    expect(store.getState().configuringId).toBeNull();
    expect(store.getState().focusedId).toBeNull();

    const revision = store.getState().revision;
    store.getState().markSaved(revision);
    store.getState().markDirty();
    expect(store.getState().revision).toBe(revision + 1);
  });

  it('renames a node and arranges the canvas as undoable steps', () => {
    const store = storeOf();
    store.getState().rename('kb', 'Knowledge');
    store.getState().setPositions(new Map([['kb', { x: 1, y: 2 }]]));

    expect(store.getState().document().nodes[2]).toMatchObject({ id: 'kb', name: 'Knowledge' });
    expect(store.getState().document().layout?.kb).toEqual({ x: 1, y: 2 });
    store.getState().undo();
    store.getState().undo();
    expect(store.getState().document()).toEqual(supportAgent);
  });

  it('deletes the selected edges when no node is selected, and nothing when nothing is', () => {
    const store = storeOf();
    store.getState().deleteSelection();
    expect(store.getState().undoStack).toHaveLength(0);

    store.setState({
      edges: store
        .getState()
        .edges.map((edge) => (edge.id === 'kb:default->answer' ? { ...edge, selected: true } : edge)),
    });
    store.getState().deleteSelection();
    expect(edgesOf(store)).not.toContain('kb:default->answer');
  });

  it('names a new node after its type, and never as a reference scope', () => {
    expect(newNodeId('http-request', new Set())).toBe('http_request');
    expect(newNodeId('agent', new Set(['agent', 'agent_2']))).toBe('agent_3');
    expect(newNodeId('sys', new Set())).toBe('sys_node');
    expect(newNodeId('9lives', new Set())).toBe('n_9lives');
  });
});
