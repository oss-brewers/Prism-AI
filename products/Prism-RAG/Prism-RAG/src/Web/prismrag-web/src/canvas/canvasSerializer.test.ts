import { describe, expect, it } from 'vitest';

import { agentCatalogue, fixtureCanvases, loopAgent, supportAgent, unknownTypeAgent } from './canvasFixtures';
import { canvasToDocument, containerSize, documentToCanvas, dragHandleClass } from './canvasSerializer';
import type { CanvasDocument } from './document';

/** CanvasSerializerTests (WP-6.15): the store's form of a canvas and the server's document map onto each other. */
describe('canvasSerializer', () => {
  it.each(Object.entries(fixtureCanvases))('reads and writes %s without losing anything', (_, document) => {
    const content = documentToCanvas(document, agentCatalogue);

    expect(canvasToDocument(content)).toEqual(document);
    // And again, from what it wrote: the round trip is stable.
    expect(canvasToDocument(documentToCanvas(canvasToDocument(content), agentCatalogue))).toEqual(document);
  });

  it('keeps node ids as they are', () => {
    const content = documentToCanvas(supportAgent, agentCatalogue);

    expect(content.nodes.map((node) => node.id)).toEqual(supportAgent.nodes.map((node) => node.id));
    expect(content.edges.map((edge) => edge.id)).toContain('route:product->kb');
  });

  it('keeps the layout apart from what the canvas does', () => {
    const content = documentToCanvas(supportAgent, agentCatalogue);
    const moved = {
      ...content,
      nodes: content.nodes.map((node) => ({ ...node, position: { x: node.position.x + 40.4, y: 7 } })),
    };
    const written = canvasToDocument(moved);
    const { layout: before, ...semantics } = supportAgent;
    const { layout: after, ...rest } = written;

    expect(rest).toEqual(semantics);
    expect(after).not.toEqual(before);
    expect(after?.kb).toEqual({ x: 640, y: 7 });
  });

  it('keeps a node of an unknown type, with its configuration and its own properties', () => {
    const content = documentToCanvas(unknownTypeAgent, agentCatalogue);
    const legacy = content.nodes.find((node) => node.id === 'legacy');

    expect(legacy?.type).toBe('step');
    expect(legacy?.data.nodeType).toBe('acme.legacy');
    expect(canvasToDocument(content).nodes[1]).toEqual(unknownTypeAgent.nodes[1]);
  });

  it('makes a container of a body, its children confined to it and placed after it', () => {
    const content = documentToCanvas(loopAgent, agentCatalogue);
    const ids = content.nodes.map((node) => node.id);
    const repeat = content.nodes.find((node) => node.id === 'repeat');
    const think = content.nodes.find((node) => node.id === 'think');

    expect(repeat?.type).toBe('container');
    expect(repeat?.dragHandle).toBe(`.${dragHandleClass}`);
    expect(repeat?.style).toEqual({ width: 500, height: 300 });
    expect(think?.parentId).toBe('repeat');
    expect(think?.extent).toBe('parent');
    expect(ids.indexOf('repeat')).toBeLessThan(ids.indexOf('think'));
  });

  it('places nodes that have no layout, and sizes a container that has none', () => {
    const bare: CanvasDocument = {
      schemaVersion: '1.0',
      kind: 'agent',
      nodes: [
        { id: 'begin', type: 'begin', config: {} },
        {
          id: 'each',
          type: 'iteration',
          config: {},
          body: { nodes: [{ id: 'inner', type: 'message', config: {} }], edges: [] },
        },
      ],
    };
    const content = documentToCanvas(bare, agentCatalogue);
    const written = canvasToDocument(content);

    expect(content.nodes.map((node) => node.position)).toEqual([
      { x: 0, y: 0 },
      { x: 304, y: 0 },
      { x: 16, y: containerSize.header + 16 },
    ]);
    expect(written.layout?.each).toEqual({ x: 304, y: 0, width: containerSize.width, height: containerSize.height });
    expect(written.edges).toEqual([]);
  });

  it('writes a new edge from the default port without a port, and from a named port with it', () => {
    const content = documentToCanvas(supportAgent, agentCatalogue);
    const written = canvasToDocument({
      ...content,
      edges: [
        { id: 'a', source: 'kb', target: 'reply', sourceHandle: 'default', targetHandle: null, data: {} },
        { id: 'b', source: 'route', target: 'reply', sourceHandle: 'order', targetHandle: null, data: {} },
      ],
    });

    expect(written.edges).toEqual([
      { from: 'kb', to: 'reply' },
      { from: 'route', to: 'reply', port: 'order' },
    ]);
  });
});
