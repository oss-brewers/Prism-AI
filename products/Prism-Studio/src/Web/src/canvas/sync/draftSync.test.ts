// @vitest-environment node
// draftSync (L10, section 6.9): each transition; one save at a time and edits during a save in the next; the device's copy written while a
// change is unsaved and removed once saved; offline retries; a conflict with the server's draft, resolved by keeping mine, taking theirs or
// choosing node by node.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, unreachableCode } from '@/api/problems';
import { catalogueFixture } from '@/test/canvasFixtures';
import { indexCatalogue } from '../catalogue';
import { emptyDocument, type CanvasDocument } from '../document';
import { createCanvasStore } from '../store';
import { changedNodes, DraftSync, mergeNodes, next, type SyncState } from './draftSync';
import { memoryCopy } from './localCopy';

const catalogue = indexCatalogue(catalogueFixture().kinds.flow);
const start = (): CanvasDocument => ({ ...emptyDocument('flow'), nodes: [{ id: 'begin', type: 'begin' }] });

describe('the save state', () => {
  const saved: SyncState = { status: 'saved', baseHash: 'h1', savedRevision: 0 };
  it.each([
    ['saved', { type: 'edited' }, 'pending'],
    ['pending', { type: 'saving' }, 'saving'],
    ['saving', { type: 'edited' }, 'saving'],
    ['saving', { type: 'offline' }, 'offline'],
    ['saving', { type: 'failed', error: new Error('x') }, 'failed'],
    ['conflict', { type: 'edited' }, 'conflict'],
    ['conflict', { type: 'saving' }, 'conflict'],
  ] as const)('%s, then %o, is %s', (status, event, expected) => {
    expect(next({ ...saved, status }, event).status).toBe(expected);
  });

  it('is saved after a save that caught up, and pending after one that did not', () => {
    expect(next({ ...saved, status: 'saving' }, { type: 'saved', hash: 'h2', revision: 3, current: 3 })).toMatchObject({ status: 'saved', baseHash: 'h2', savedRevision: 3 });
    expect(next({ ...saved, status: 'saving' }, { type: 'saved', hash: 'h2', revision: 3, current: 4 }).status).toBe('pending');
  });

  it('keeps the server\'s draft on a conflict and drops it once resolved', () => {
    const conflicted = next(saved, { type: 'conflict', document: start(), hash: 'h9' });
    expect(conflicted.theirs?.hash).toBe('h9');
    expect(next(conflicted, { type: 'resolved', hash: 'h9' })).toMatchObject({ status: 'pending', baseHash: 'h9' });
  });
});

describe('DraftSync', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  function setup(save: (doc: CanvasDocument, base: string) => Promise<{ documentHash: string; revision: number }>) {
    const store = createCanvasStore(start(), catalogue);
    const local = memoryCopy();
    const states: string[] = [];
    const sync = new DraftSync({ store, baseHash: 'h1', key: 'k', save, local, onChange: (s) => states.push(s.status) });
    return { store, local, states, sync };
  }

  it('saves 1.5 s after the last edit, against the base hash, and drops the device copy', async () => {
    const save = vi.fn((_d: CanvasDocument, base: string) => Promise.resolve({ documentHash: `${base}+`, revision: 1 }));
    const { store, local, sync } = setup(save);
    store.getState().addNode('message', { x: 0, y: 0 });
    expect(local.entries.has('k')).toBe(true);
    await vi.advanceTimersByTimeAsync(1000);
    store.getState().rename('begin', 'Go');
    await vi.advanceTimersByTimeAsync(1499);
    expect(save).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(save).toHaveBeenCalledOnce();
    expect(save.mock.calls[0]![1]).toBe('h1');
    expect(sync.current).toMatchObject({ status: 'saved', baseHash: 'h1+' });
    expect(local.entries.has('k')).toBe(false);
    sync.stop();
  });

  it('never overtakes a save in flight: an edit made meanwhile goes in the next save', async () => {
    let release: (v: { documentHash: string; revision: number }) => void = () => undefined;
    const save = vi.fn().mockImplementationOnce(() => new Promise((r) => { release = r; })).mockImplementation((_d: CanvasDocument, base: string) => Promise.resolve({ documentHash: `${base}+`, revision: 2 }));
    const { store, sync } = setup(save);
    store.getState().addNode('message', { x: 0, y: 0 });
    await vi.advanceTimersByTimeAsync(1500);
    expect(sync.current.status).toBe('saving');
    store.getState().rename('begin', 'Go');
    await vi.advanceTimersByTimeAsync(1500);
    expect(save).toHaveBeenCalledOnce();
    release({ documentHash: 'h2', revision: 1 });
    await vi.advanceTimersByTimeAsync(0);
    expect(sync.current.status).toBe('pending');
    await vi.advanceTimersByTimeAsync(1500);
    expect(save).toHaveBeenCalledTimes(2);
    expect(save.mock.calls[1]![1]).toBe('h2');
    expect(sync.current.status).toBe('saved');
    sync.stop();
  });

  it('goes offline when Studio cannot be reached, keeps the copy, and retries every 10 s', async () => {
    const save = vi.fn().mockRejectedValueOnce(new ApiError({ status: 0, code: unreachableCode, title: 'x', retryable: true })).mockResolvedValue({ documentHash: 'h2', revision: 1 });
    const { store, local, sync } = setup(save);
    store.getState().addNode('message', { x: 0, y: 0 });
    await vi.advanceTimersByTimeAsync(1500);
    expect(sync.current.status).toBe('offline');
    expect(local.entries.has('k')).toBe(true);
    await vi.advanceTimersByTimeAsync(10_000);
    expect(sync.current.status).toBe('saved');
    sync.stop();
  });

  it('turns draft_changed into a conflict with their draft; keeping mine saves against their hash', async () => {
    const theirs = { ...start(), nodes: [{ id: 'begin', type: 'begin', name: 'Theirs' }] };
    const save = vi.fn().mockRejectedValueOnce(new ApiError({ status: 409, code: 'studio.design.draft_changed', title: 'x', retryable: false, extensions: { current: { document: theirs, documentHash: 'h7' } } }))
      .mockResolvedValue({ documentHash: 'h8', revision: 2 });
    const { store, sync } = setup(save);
    store.getState().rename('begin', 'Mine');
    await vi.advanceTimersByTimeAsync(1500);
    expect(sync.current.status).toBe('conflict');
    store.getState().rename('begin', 'Mine again');
    await vi.advanceTimersByTimeAsync(1500);
    expect(save).toHaveBeenCalledOnce();
    sync.keepMine();
    await vi.advanceTimersByTimeAsync(0);
    expect(save.mock.calls[1]![1]).toBe('h7');
    expect(sync.current).toMatchObject({ status: 'saved', baseHash: 'h8' });
    sync.stop();
  });

  it('takes theirs, giving mine back for the clipboard', async () => {
    const theirs = { ...start(), nodes: [{ id: 'begin', type: 'begin', name: 'Theirs' }] };
    const save = vi.fn().mockRejectedValue(new ApiError({ status: 409, code: 'studio.design.draft_changed', title: 'x', retryable: false, extensions: { current: { document: theirs, documentHash: 'h7' } } }));
    const { store, local, sync } = setup(save);
    store.getState().rename('begin', 'Mine');
    await vi.advanceTimersByTimeAsync(1500);
    const mine = sync.takeTheirs()!;
    expect(JSON.parse(mine).nodes[0].name).toBe('Mine');
    expect(store.getState().document().nodes[0]!.name).toBe('Theirs');
    expect(sync.current).toMatchObject({ status: 'saved', baseHash: 'h7' });
    expect(local.entries.has('k')).toBe(false);
    sync.stop();
  });
});

describe('node by node', () => {
  it('lists the nodes that differ and merges the chosen ones from mine', () => {
    const mine: CanvasDocument = { ...start(), nodes: [{ id: 'begin', type: 'begin' }, { id: 'a', type: 'message', name: 'Mine' }, { id: 'n', type: 'message' }], edges: [{ from: 'begin', to: 'a' }, { from: 'a', to: 'n' }] };
    const theirs: CanvasDocument = { ...start(), nodes: [{ id: 'begin', type: 'begin' }, { id: 'a', type: 'message', name: 'Theirs' }, { id: 't', type: 'message' }], edges: [{ from: 'begin', to: 'a' }, { from: 'a', to: 't' }] };
    expect(changedNodes(mine, theirs).map((c) => c.id)).toEqual(['a', 'n', 't']);
    const merged = mergeNodes(mine, theirs, new Set(['a', 'n']));
    expect(merged.nodes.map((n) => `${n.id}:${n.name ?? ''}`)).toEqual(['begin:', 'a:Mine', 't:', 'n:']);
    expect(merged.edges).toEqual([{ from: 'begin', to: 'a' }, { from: 'a', to: 't' }, { from: 'a', to: 'n' }]);
  });
});
