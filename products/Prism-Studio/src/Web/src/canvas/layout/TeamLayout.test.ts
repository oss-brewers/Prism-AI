// @vitest-environment node
// A team's layout by its pattern (L10, section 6.5): a tree from the lead, a row in the chain's order, a fan into the combine, a ring about
// the manager.
import { describe, expect, it } from 'vitest';
import { catalogueFixture } from '@/test/canvasFixtures';
import { indexCatalogue } from '../catalogue';
import { teamGaps, teamLayout, teamShapes } from './kinds';

const catalogue = indexCatalogue(catalogueFixture().kinds.team);

describe('teamLayout', () => {
  it('names a shape for every pattern', () => {
    expect(teamShapes).toEqual({ supervisor: 'tree', handoff: 'tree', sequential: 'row', concurrent: 'fan', group: 'ring' });
  });

  it('supervisor: the lead on top and each level beneath, unreachable members last', () => {
    const nodes = [{ id: 'm1', type: 'member' }, { id: 'lead', type: 'lead' }, { id: 'm2', type: 'member' }, { id: 'm3', type: 'member' }, { id: 'lost', type: 'member' }];
    const p = teamLayout(nodes, [{ from: 'lead', to: 'm1' }, { from: 'lead', to: 'm2' }, { from: 'm2', to: 'm3' }], catalogue, 'supervisor');
    expect(p.lead).toEqual({ x: 0, y: 0 });
    expect(p.m1!.y).toBe(teamGaps.level);
    expect(p.m2!.y).toBe(teamGaps.level);
    expect(p.m1!.x + p.m2!.x).toBe(0);
    expect(p.m3!.y).toBe(2 * teamGaps.level);
    expect(p.lost!.y).toBe(3 * teamGaps.level);
  });

  it('sequential: a row in the chain\'s order, whatever the nodes\' order', () => {
    const nodes = [{ id: 'c', type: 'member' }, { id: 'a', type: 'member' }, { id: 'b', type: 'member' }];
    const p = teamLayout(nodes, [{ from: 'a', to: 'b' }, { from: 'b', to: 'c' }], catalogue, 'sequential');
    expect([p.a!.x, p.b!.x, p.c!.x]).toEqual([0, teamGaps.row, 2 * teamGaps.row]);
    expect(new Set([p.a!.y, p.b!.y, p.c!.y])).toEqual(new Set([0]));
  });

  it('concurrent: members in a column fanning into the combine', () => {
    const nodes = [{ id: 'a', type: 'member' }, { id: 'b', type: 'member' }, { id: 'c', type: 'member' }, { id: 'merge', type: 'combine' }];
    const p = teamLayout(nodes, [], catalogue, 'concurrent');
    expect(p.merge).toEqual({ x: teamGaps.fanOut, y: 0 });
    expect([p.a!.x, p.b!.x, p.c!.x]).toEqual([0, 0, 0]);
    expect(p.b!.y).toBe(0);
    expect(p.a!.y).toBe(-p.c!.y);
  });

  it('group: the manager in the centre and the members on a ring, the first at the top', () => {
    const nodes = [{ id: 'chair', type: 'manager' }, { id: 'a', type: 'member' }, { id: 'b', type: 'member' }, { id: 'c', type: 'member' }, { id: 'd', type: 'member' }];
    const p = teamLayout(nodes, [], catalogue, 'group');
    expect(p.chair).toEqual({ x: 0, y: 0 });
    expect(p.a).toEqual({ x: 0, y: -teamGaps.ring });
    expect(p.c).toEqual({ x: 0, y: teamGaps.ring });
    for (const id of ['a', 'b', 'c', 'd']) expect(Math.round(Math.hypot(p[id]!.x, p[id]!.y) / 8)).toBe(teamGaps.ring / 8);
  });

  it('falls back to a tree without a pattern', () => {
    const p = teamLayout([{ id: 'a', type: 'member' }, { id: 'b', type: 'member' }], [{ from: 'a', to: 'b' }], catalogue, undefined);
    expect(p.b!.y).toBe(teamGaps.level);
  });
});
