// @vitest-environment node
// An agent's layout (L10, section 6.5): the hub in the centre and each attachment on the side its type's hint names; delegates far right;
// several on one side spread evenly about the hub's line; the store's attach places a new attachment in its slot.
import { describe, expect, it } from 'vitest';
import { catalogueFixture } from '@/test/canvasFixtures';
import { indexCatalogue } from '../catalogue';
import { emptyDocument } from '../document';
import { createCanvasStore } from '../store';
import { agentGaps, agentLayout, agentSide } from './kinds';

const catalogue = indexCatalogue(catalogueFixture().kinds.agent);
const nodes = [
  { id: 'agent', type: 'agent' },
  { id: 'lookup', type: 'tool' },
  { id: 'refund', type: 'tool' },
  { id: 'docs', type: 'knowledge' },
  { id: 'pii', type: 'guardrail' },
  { id: 'style', type: 'skill' },
  { id: 'box', type: 'sandbox' },
  { id: 'billing', type: 'delegate' },
];

describe('agentLayout', () => {
  const p = agentLayout(nodes, catalogue, { x: 400, y: 304 });

  it('keeps the hub where it stands', () => expect(p.agent).toEqual({ x: 400, y: 304 }));

  it.each([
    ['lookup', 'right'], ['docs', 'left'], ['pii', 'top'], ['style', 'bottom'], ['box', 'bottom'], ['billing', 'far'],
  ] as const)('puts %s on the %s', (id, side) => {
    expect(agentSide(catalogue, nodes.find((n) => n.id === id)!)).toBe(side);
    const q = p[id]!;
    if (side === 'right') expect(q.x).toBe(400 + agentGaps.side);
    if (side === 'far') expect(q.x).toBe(400 + agentGaps.far);
    if (side === 'left') expect(q.x).toBe(400 - agentGaps.side);
    if (side === 'top') expect(q.y).toBe(304 - agentGaps.vertical);
    if (side === 'bottom') expect(q.y).toBe(304 + agentGaps.vertical);
  });

  it('spreads two on one side evenly about the hub', () => {
    expect(p.lookup!.y + p.refund!.y).toBe(2 * 304);
    expect(p.refund!.y - p.lookup!.y).toBe(agentGaps.rowGap);
    expect(p.style!.x + p.box!.x).toBe(2 * 400);
  });

  it('puts one alone on the hub\'s line', () => expect(p.docs!.y).toBe(304));

  it('keeps every position on the grid', () => {
    for (const q of Object.values(p)) { expect(q.x % 8).toBe(0); expect(q.y % 8).toBe(0); }
  });

  it('lays nothing out without a hub', () => expect(agentLayout([{ id: 't', type: 'tool' }], catalogue)).toEqual({}));

  it('attaches a new tool in its slot on the right', () => {
    const store = createCanvasStore({ ...emptyDocument('agent'), nodes: [{ id: 'agent', type: 'agent' }], layout: { agent: { x: 0, y: 0 } } }, catalogue);
    const id = store.getState().attach('knowledge')!;
    expect(store.getState().nodes.find((n) => n.id === id)!.position).toEqual({ x: -agentGaps.side, y: 0 });
  });
});
