import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type * as Flow from '@xyflow/react';
import { NodeChangeset } from '@xyflow/react';
import { beforeAll, describe, expect, it, vi } from 'vitest';

import { defined, renderCanvas, stubLayoutForTheGraphLibrary } from '@/test/canvas';

import { agentCatalogue, loopAgent, supportAgent } from './canvasFixtures';
import { containerSize, documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import type { CanvasDocument, StepNode } from './document';
import { FlowCanvas } from './FlowCanvas';
import { renderProbe } from './NodeCard';

// jsdom lays nothing out, so the minimap's scale is not a number and it renders without end; the browser journeys
// show it.
vi.mock('@xyflow/react', async (importOriginal) => ({
  ...(await importOriginal<typeof Flow>()),
  MiniMap: () => null,
}));

beforeAll(() => {
  stubLayoutForTheGraphLibrary();
});

function show(document: CanvasDocument = supportAgent) {
  const store = createCanvasStore(documentToCanvas(document, agentCatalogue), agentCatalogue);
  renderCanvas(<FlowCanvas label="Canvas of Support" />, store);
  return store;
}

async function card(id: string): Promise<HTMLElement> {
  return waitFor(() => {
    const found = document.querySelector<HTMLElement>(`.react-flow__node[data-id="${id}"]`);
    expect(found).not.toBeNull();
    return defined(found);
  });
}

function press(key: string, options: Partial<KeyboardEventInit> = {}) {
  fireEvent.keyDown(screen.getByTestId('flow-canvas'), { key, ...options });
}

/** FlowCanvasTests (WP-6.15): the graph surface over the editor's store. */
describe('FlowCanvas', () => {
  it('draws a node from its type: its title, and a handle for its input and each output port', async () => {
    show();
    const route = await card('route');

    expect(within(route).getByText('Route')).toBeInTheDocument();
    expect(route.querySelector('.react-flow__handle-left')).not.toBeNull();
    expect(
      [...route.querySelectorAll('.react-flow__handle-right')].map((handle) => handle.getAttribute('data-handleid')),
    ).toEqual(['default', 'product', 'order']);
    // Begin starts the canvas: nothing enters it.
    expect((await card('begin')).querySelector('.react-flow__handle-left')).toBeNull();
  });

  it('connects two nodes with the keyboard alone, and announces it', async () => {
    const store = show();
    await card('kb');
    act(() => {
      store.getState().focus('kb');
    });

    press('c');
    expect(store.getState().connectingFrom).toBe('kb');
    // The nearest node below kb is sorry.
    press('ArrowDown');
    expect(store.getState().focusedId).toBe('sorry');
    press('Enter');

    expect(store.getState().edges.map((edge) => edge.id)).toContain('kb:default->sorry');
    expect(screen.getByTestId('canvas-status')).toHaveTextContent('Connected Retrieval to Message.');
  });

  it('deletes the selection with the Delete key, and undoes it', async () => {
    const store = show();
    await card('answer');
    act(() => {
      store.getState().focus('answer');
    });

    press('Delete');
    expect(store.getState().nodes.some((node) => node.id === 'answer')).toBe(false);
    await waitFor(() => {
      expect(document.querySelector('.react-flow__node[data-id="answer"]')).toBeNull();
    });

    press('z', { ctrlKey: true });
    expect(store.getState().nodes.some((node) => node.id === 'answer')).toBe(true);
  });

  it('goes on from the closest node after a deletion, and a key held down deletes one node only', async () => {
    const store = show();
    await card('kb');
    act(() => {
      store.getState().focus('kb');
    });

    press('Delete');
    const next = store.getState().focusedId;
    expect(next).toBe('sorry');
    expect(
      store
        .getState()
        .nodes.filter((node) => node.selected)
        .map((node) => node.id),
    ).toEqual([next]);
    expect(screen.getByTestId('canvas-status')).toHaveTextContent('Retrieval');
    const left = store.getState().nodes.length;
    press('Delete', { repeat: true });
    expect(store.getState().nodes).toHaveLength(left);
  });

  it('keeps the rest of the keyboard model: move, duplicate, copy and paste, configure, escape', async () => {
    const store = show();
    await card('kb');
    act(() => {
      store.getState().focus('kb');
    });

    press('ArrowRight', { altKey: true, shiftKey: true });
    expect(store.getState().nodes.find((node) => node.id === 'kb')?.position).toEqual({ x: 664, y: -100 });
    press('d', { ctrlKey: true });
    expect(store.getState().nodes.some((node) => node.id === 'retrieval')).toBe(true);
    press('c', { ctrlKey: true });
    press('v', { ctrlKey: true });
    expect(store.getState().nodes.some((node) => node.id === 'retrieval_2')).toBe(true);
    press('Enter');
    expect(store.getState().configuringId).toBe(store.getState().focusedId);
    press('Escape');
    expect(store.getState().focusedId).toBeNull();
    press('z', { ctrlKey: true, shiftKey: true });
    press('y', { ctrlKey: true });
    press('x');
  });

  it('keeps a child inside its container and clear of its header', async () => {
    const store = show(loopAgent);
    const container = await card('repeat');

    expect(container.querySelector('.canvas-drag-handle')).not.toBeNull();
    act(() => {
      store
        .getState()
        .onNodesChange(
          new NodeChangeset<StepNode>([
            { id: 'think', type: 'position', position: { x: -500, y: -500 }, dragging: true },
          ]),
        );
    });

    const think = store.getState().nodes.find((node) => node.id === 'think');
    expect(think?.parentId).toBe('repeat');
    expect(think?.extent).toBe('parent');
    expect(think?.position).toEqual({ x: 0, y: containerSize.header });
  });

  it('renders the dragged node alone while one node is dragged', async () => {
    const store = show();
    await card('kb');
    renderProbe.enabled = true;
    renderProbe.reset();
    try {
      for (let step = 1; step <= 10; step += 1) {
        act(() => {
          store
            .getState()
            .onNodesChange(
              new NodeChangeset<StepNode>([
                { id: 'kb', type: 'position', position: { x: 600 + step, y: -100 }, dragging: true },
              ]),
            );
        });
      }

      expect([...renderProbe.counts.keys()]).toEqual(['kb']);
      expect(renderProbe.counts.get('kb')).toBeGreaterThanOrEqual(10);
    } finally {
      renderProbe.enabled = false;
    }
  });
});
