import { fireEvent, screen, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { beforeAll, describe, expect, it } from 'vitest';

import { defined, renderCanvas, stubLayoutForTheGraphLibrary } from '@/test/canvas';

import { agentCatalogue, pipelineCatalogue, supportAgent, tokenPipeline } from './canvasFixtures';
import { documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import type { CanvasDocument } from './document';
import { NodePalette, paletteTypes } from './NodePalette';

beforeAll(() => {
  stubLayoutForTheGraphLibrary();
});

function names(section: HTMLElement): string[] {
  return within(section)
    .getAllByRole('button')
    .map((button) => button.textContent);
}

/** NodePaletteTests (WP-6.15): the palette and the add menu of an output port. */
describe('NodePalette', () => {
  it('offers from a port only the types that can follow it', () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    const summary = defined(store.getState().addNode('summary'));
    const source = store.getState().nodes.find((node) => node.id === summary);
    const after = paletteTypes(agentCatalogue, 'agent', ['begin', 'summary'], source, 'out').map((type) => type.typeId);

    // The port gives text: a node that takes only text, or any value; never Begin.
    expect(after).toContain('summary');
    expect(after).toContain('message');
    expect(after).not.toContain('begin');

    const fromMessage = paletteTypes(
      agentCatalogue,
      'agent',
      ['begin'],
      store.getState().nodes.find((node) => node.id === 'kb'),
    );
    expect(fromMessage.map((type) => type.typeId)).not.toContain('summary');
  });

  it('does not offer a second Parser, chunker or Indexer in a pipeline, nor a second Begin', () => {
    const store = createCanvasStore(documentToCanvas(tokenPipeline, pipelineCatalogue), pipelineCatalogue);
    renderCanvas(<NodePalette />, store);
    const palette = screen.getByRole('region', { name: 'Add a node' });

    expect(names(palette)).toEqual(['Transformer']);
  });

  it('offers Parser, a chunker and Indexer to a pipeline that has none, and adds the one chosen', async () => {
    const empty: CanvasDocument = {
      schemaVersion: '1.0',
      kind: 'pipeline',
      nodes: [{ id: 'begin', type: 'begin', config: {} }],
    };
    const store = createCanvasStore(documentToCanvas(empty, pipelineCatalogue), pipelineCatalogue);
    renderCanvas(<NodePalette place={() => ({ x: 50, y: 60 })} />, store);
    const palette = screen.getByRole('region', { name: 'Add a node' });

    expect(names(palette)).toEqual(['Indexer', 'Parser', 'Title chunker', 'Token chunker', 'Transformer']);
    await userEvent.click(within(palette).getByRole('button', { name: 'Parser' }));
    expect(store.getState().nodes.find((node) => node.id === 'parser')?.position).toEqual({ x: 50, y: 60 });
    expect(names(palette)).not.toContain('Parser');
  });

  it('adds a node after a port, connected from it, and filters by name', async () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    let added = '';
    renderCanvas(
      <NodePalette
        target={{ from: { source: 'route', port: 'order' } }}
        onAdded={(id) => {
          added = id;
        }}
      />,
      store,
    );
    const menu = screen.getByRole('region', { name: 'Add a node after this port' });
    fireEvent.change(within(menu).getByRole('textbox', { name: 'Filter node types' }), { target: { value: 'mess' } });

    expect(names(menu)).toEqual(['Message']);
    await userEvent.click(within(menu).getByRole('button', { name: 'Message' }));
    expect(added).toBe('message');
    expect(store.getState().edges.map((edge) => edge.id)).toContain('route:order->message');

    fireEvent.change(within(menu).getByRole('textbox', { name: 'Filter node types' }), {
      target: { value: 'nothing like it' },
    });
    expect(screen.getByText('No node type can go here.')).toBeInTheDocument();
  });
});
