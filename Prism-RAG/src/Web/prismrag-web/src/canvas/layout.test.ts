import { describe, expect, it } from 'vitest';

import { cardSize, containerSize } from './canvasSerializer';
import type { LinkEdge, StepNode } from './document';
import { autoLayout } from './layout';

function step(id: string, parentId?: string, style?: { width: number; height: number }): StepNode {
  return {
    id,
    type: parentId === undefined && style ? 'container' : 'step',
    position: { x: 999, y: 999 },
    data: { nodeType: 'message', config: {} },
    ...(parentId === undefined ? {} : { parentId }),
    ...(style ? { style } : {}),
  };
}

function edge(source: string, target: string): LinkEdge {
  return { id: `${source}-${target}`, source, target };
}

function at(positions: Map<string, { x: number; y: number }>, id: string): { x: number; y: number } {
  const position = positions.get(id);
  if (!position) {
    throw new Error(`no position for ${id}`);
  }

  return position;
}

describe('autoLayout', () => {
  it('lays a chain out from left to right, each node to the right of the one before', () => {
    const positions = autoLayout(
      [step('begin'), step('ask'), step('reply')],
      [edge('begin', 'ask'), edge('ask', 'reply')],
    );

    expect(at(positions, 'begin').x).toBeLessThan(at(positions, 'ask').x);
    expect(at(positions, 'ask').x - at(positions, 'begin').x).toBeGreaterThanOrEqual(cardSize.width);
    expect(at(positions, 'ask').x).toBeLessThan(at(positions, 'reply').x);
    expect(at(positions, 'begin').y).toBe(at(positions, 'reply').y);
  });

  it('puts the branches of one node one above the other, and ignores an edge to a node it was not given', () => {
    const positions = autoLayout(
      [step('switch'), step('yes'), step('no')],
      [edge('switch', 'yes'), edge('switch', 'no'), edge('no', 'elsewhere')],
    );

    expect(at(positions, 'yes').x).toBe(at(positions, 'no').x);
    expect(at(positions, 'yes').y).not.toBe(at(positions, 'no').y);
  });

  it('lays a container out as one box, its sized style counted, and its body inside it below the header', () => {
    const nodes = [
      step('begin'),
      step('loop', undefined, { width: 600, height: 300 }),
      step('first', 'loop'),
      step('second', 'loop'),
      step('after'),
    ];
    const positions = autoLayout(nodes, [edge('begin', 'loop'), edge('loop', 'after'), edge('first', 'second')]);

    expect(at(positions, 'after').x - at(positions, 'loop').x).toBeGreaterThanOrEqual(600);
    expect(at(positions, 'first')).toEqual({ x: 16, y: containerSize.header + 16 });
    expect(at(positions, 'second').x).toBeGreaterThan(at(positions, 'first').x);
    expect(at(positions, 'second').y).toBe(containerSize.header + 16);
  });

  it('takes a measured size when a node has no sized style', () => {
    const wide: StepNode = { ...step('wide'), measured: { width: 800, height: 50 } };
    const positions = autoLayout([wide, step('next')], [edge('wide', 'next')]);

    expect(at(positions, 'next').x - at(positions, 'wide').x).toBeGreaterThanOrEqual(800);
  });
});
