// Finding a step on the canvas with Ctrl F, and double-click to rename (design 12, section 6.4).
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { db } from '@/mocks/db';
import { renderApp } from '@/test/render';

const flow = {
  schemaVersion: '2.0', kind: 'flow', settings: {}, variables: { conversation: [], environment: [] },
  nodes: [{ id: 'begin', type: 'begin', name: 'Start', config: { mode: 'conversational' } }, { id: 'refund', type: 'message', name: 'Refund reply', config: { text: 'Done' } },
    { id: 'call', type: 'http-request', name: 'Call billing', config: { url: 'https://billing.example.com', method: 'GET' } }],
  edges: [{ from: 'begin', to: 'refund' }, { from: 'refund', to: 'call' }], layout: { begin: { x: 0, y: 0 }, refund: { x: 320, y: 0 }, call: { x: 640, y: 0 } },
};

describe('CanvasSearch', () => {
  it('finds a step by name or type with Ctrl F and opens it', async () => {
    db.update('designs', db.find('designs', 'intake')!.id, { document: flow });
    const { user } = renderApp('/w/default/solutions/support/designs/intake');
    await screen.findByRole('application', { name: /^Canvas/ });
    await user.keyboard('{Control>}f{/Control}');
    const field = await screen.findByRole('textbox', { name: 'Name or type' });
    await user.type(field, 'http');
    expect(within(await screen.findByRole('list', { name: 'Steps found' })).getByText('Call billing')).toBeInTheDocument();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('complementary', { name: 'Settings of Call billing' })).toBeInTheDocument();
  });

  it('selects a step\'s name for typing on a double-click', async () => {
    db.update('designs', db.find('designs', 'intake')!.id, { document: flow });
    renderApp('/w/default/solutions/support/designs/intake');
    await screen.findByRole('application', { name: /^Canvas/ });
    const card = await waitFor(() => { const c = document.querySelector('[data-id="refund"]'); if (!c) throw new Error('no card'); return c; });
    act(() => { fireEvent.doubleClick(card); });
    const panel = await screen.findByRole('complementary', { name: 'Settings of Refund reply' });
    const name = within(panel).getByRole('textbox', { name: 'Name' });
    await waitFor(() => expect(name).toHaveFocus());
  });
});
