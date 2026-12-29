// A container's body on its own canvas (design 12, section 6.4): opened from the container's panel, edited with the palette, written back
// to the container as one undoable change.
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

describe('BodyEditor', () => {
  it('edits a loop\'s steps on their own canvas and writes them back as one change', async () => {
    const row = db.find('designs', 'intake')!;
    db.update('designs', row.id, { document: {
      schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
      nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } },
        { id: 'each', type: 'loop', name: 'Each order', config: { maxIterations: 5 }, body: { nodes: [{ id: 'say', type: 'message', name: 'Say', config: { text: 'Hi' } }], edges: [] } }],
      edges: [{ from: 'begin', to: 'each' }], layout: { begin: { x: 0, y: 0 }, each: { x: 320, y: 0 } },
    } });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await user.click(await screen.findByRole('tab', { name: 'Outline' }));
    await user.click(await screen.findByRole('button', { name: 'Open the settings of Each order' }));
    await user.click(await screen.findByRole('button', { name: 'Edit its 1 step' }));
    const dialog = await screen.findByRole('dialog', { name: 'The steps of Each order' });
    await user.click(within(within(dialog).getByRole('navigation', { name: 'Steps' })).getByRole('button', { name: 'Add Set variable' }));
    await user.click(within(dialog).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByRole('button', { name: 'Edit its 2 steps' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    expect(await screen.findByRole('button', { name: 'Edit its 1 step' })).toBeInTheDocument();
  });
});
