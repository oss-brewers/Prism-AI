import type { Edge, Node } from '@xyflow/react';

/** What a node card shows. The canvas document of the product will hold the same three things: a title, a kind and settings. */
export interface CardData extends Record<string, unknown> {
  title: string;
  kind: 'agent' | 'retrieval' | 'tool' | 'switch' | 'loop';
  settings: [string, string, string];
}

export type CardNode = Node<CardData, 'card'>;
export type ContainerNode = Node<CardData, 'container'>;
export type CanvasNode = CardNode | ContainerNode;

export const CARD_WIDTH = 220;
export const CARD_HEIGHT = 112;

/** The id of the container node every generated graph has, and how many nodes sit inside it. */
export const CONTAINER_ID = 'loop';
export const CHILDREN_IN_CONTAINER = 4;

const kinds = ['agent', 'retrieval', 'tool', 'switch'] as const;

/** A small deterministic generator, so that every run measures the same graph. */
function random(seed: number): () => number {
  let state = seed;
  return () => {
    state = (state * 1664525 + 1013904223) % 4294967296;
    return state / 4294967296;
  };
}

/**
 * A graph of the given size: a chain that keeps it connected, extra forward edges up to the edge count, and
 * one container node (a loop body) with child nodes confined to it. The container and its children count
 * towards the node count.
 */
export function generateGraph(nodeCount: number, edgeCount: number): { nodes: CanvasNode[]; edges: Edge[] } {
  const next = random(nodeCount * 7919 + edgeCount);
  const topLevel = nodeCount - CHILDREN_IN_CONTAINER - 1;
  const nodes: CanvasNode[] = [];

  for (let index = 0; index < topLevel; index++) {
    const kind = kinds[index % kinds.length] ?? 'agent';
    nodes.push({
      id: `n${index}`,
      type: 'card',
      position: { x: 0, y: 0 },
      data: {
        title: `${kind[0]?.toUpperCase()}${kind.slice(1)} ${index}`,
        kind,
        settings: [`model: gpt-test-${index % 3}`, `temperature: 0.${index % 10}`, `top n: ${4 + (index % 8)}`],
      },
    });
  }

  // The container is as wide as its children in one row, with room for its header.
  nodes.push({
    id: CONTAINER_ID,
    type: 'container',
    position: { x: 0, y: 0 },
    style: { width: CHILDREN_IN_CONTAINER * (CARD_WIDTH + 24) + 24, height: CARD_HEIGHT + 96 },
    data: {
      title: 'Loop over documents',
      kind: 'loop',
      settings: ['items: documents', 'parallel: 4', 'on error: continue'],
    },
  });
  for (let index = 0; index < CHILDREN_IN_CONTAINER; index++) {
    nodes.push({
      id: `${CONTAINER_ID}-c${index}`,
      type: 'card',
      parentId: CONTAINER_ID,
      extent: 'parent',
      position: { x: 24 + index * (CARD_WIDTH + 24), y: 64 },
      data: { title: `Step ${index + 1}`, kind: 'tool', settings: ['tool: summarise', 'timeout: 30 s', 'retries: 2'] },
    });
  }

  const edges: Edge[] = [];
  const seen = new Set<string>();
  const add = (source: string, target: string): void => {
    const id = `${source}->${target}`;
    if (source !== target && !seen.has(id)) {
      seen.add(id);
      edges.push({ id, source, target, type: 'counting' });
    }
  };

  for (let index = 0; index + 1 < topLevel; index++) {
    add(`n${index}`, `n${index + 1}`);
  }
  add(`n${Math.floor(topLevel / 2)}`, CONTAINER_ID);
  for (let index = 0; index + 1 < CHILDREN_IN_CONTAINER; index++) {
    add(`${CONTAINER_ID}-c${index}`, `${CONTAINER_ID}-c${index + 1}`);
  }

  // Extra edges only run forwards, so the graph stays acyclic and the layout stays readable.
  let guard = 0;
  while (edges.length < edgeCount && guard++ < edgeCount * 20) {
    const from = Math.floor(next() * (topLevel - 1));
    const to = from + 2 + Math.floor(next() * 6);
    if (to < topLevel) {
      add(`n${from}`, `n${to}`);
    }
  }

  return { nodes, edges };
}
