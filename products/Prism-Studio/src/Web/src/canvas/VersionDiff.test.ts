// @vitest-environment node
// A version against the draft, by node (design 12, section 6.4): added, removed and changed nodes with their fields; connections; settings;
// positions are not a change.
import { describe, expect, it } from 'vitest';
import { emptyDocument, type CanvasDocument } from './document';
import { diffDocuments } from './versionDiff';

const published: CanvasDocument = {
  ...emptyDocument('flow'),
  nodes: [
    { id: 'begin', type: 'begin', config: { mode: 'conversational' } },
    { id: 'answer', type: 'message', name: 'Answer', config: { text: 'Hello' } },
    { id: 'old', type: 'http-request', config: { url: 'https://a.example', method: 'GET' } },
  ],
  edges: [{ from: 'begin', to: 'answer' }, { from: 'answer', to: 'old' }],
  layout: { begin: { x: 0, y: 0 }, answer: { x: 280, y: 0 } },
};

describe('diffDocuments', () => {
  it('finds no difference between a document and itself, positions aside', () => {
    const d = diffDocuments(published, { ...published, layout: { begin: { x: 800, y: 80 } } });
    expect(d.same).toBe(true);
  });

  it('names added, removed and changed nodes, and the fields that changed', () => {
    const draft: CanvasDocument = {
      ...published,
      nodes: [
        { id: 'begin', type: 'begin', config: { mode: 'conversational' } },
        { id: 'answer', type: 'message', name: 'Reply', config: { text: 'Hello there' } },
        { id: 'fresh', type: 'code', config: { source: 'return 1' } },
      ],
      edges: [{ from: 'begin', to: 'answer' }, { from: 'answer', to: 'fresh' }],
    };
    const d = diffDocuments(published, draft);
    expect(d.same).toBe(false);
    expect(d.added.map((n) => n.id)).toEqual(['fresh']);
    expect(d.removed.map((n) => n.id)).toEqual(['old']);
    expect(d.changed).toHaveLength(1);
    expect(d.changed[0]).toMatchObject({ id: 'answer', fields: ['name', 'text'] });
    expect(d.edgesAdded).toEqual([{ from: 'answer', to: 'fresh' }]);
    expect(d.edgesRemoved).toEqual([{ from: 'answer', to: 'old' }]);
  });

  it('ignores the order of keys and of nodes', () => {
    const draft: CanvasDocument = { ...published, nodes: [...published.nodes].reverse().map((n) => ({ config: n.config, type: n.type, id: n.id, ...(n.name ? { name: n.name } : {}) })) as CanvasDocument['nodes'] };
    expect(diffDocuments(published, draft).same).toBe(true);
  });

  it('sees a node inside a loop\'s body', () => {
    const withLoop = (text: string): CanvasDocument => ({ ...emptyDocument('flow'), nodes: [{ id: 'loop', type: 'loop', config: {}, body: { nodes: [{ id: 'inner', type: 'message', config: { text } }], edges: [] } }], edges: [] });
    const d = diffDocuments(withLoop('a'), withLoop('b'));
    expect(d.changed.map((c) => c.id)).toEqual(['inner']);
  });

  it('notes changed settings and variables', () => {
    const d = diffDocuments(published, { ...published, settings: { limits: { cost: 1 } }, variables: { conversation: [{ key: 'name' }], environment: [] } });
    expect(d.settings).toBe(true);
    expect(d.variables).toBe(true);
    expect(d.same).toBe(false);
  });
});
