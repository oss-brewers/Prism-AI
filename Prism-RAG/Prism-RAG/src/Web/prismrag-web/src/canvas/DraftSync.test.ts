import { ApiError } from '@prismrag/client';
import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { agentCatalogue, loopAgent, supportAgent } from './canvasFixtures';
import { documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import type { CanvasDocument } from './document';
import type { DraftSource } from './draftSource';
import { offlineRetryMs, useDraftSync } from './useDraftSync';

const delay = 1000;

function sourceOf(save: DraftSource['save'], load?: DraftSource['load']): DraftSource {
  return {
    kind: 'agent',
    load: load ?? vi.fn(async () => Promise.resolve({ canvas: supportAgent, etag: '"v1"', checklist: [] })),
    save,
    validate: vi.fn(async () => Promise.resolve([])),
    versions: vi.fn(async () => Promise.resolve([])),
    version: vi.fn(async () => Promise.resolve(supportAgent)),
    publish: vi.fn(),
  };
}

function setUp(source: DraftSource) {
  const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
  const hook = renderHook(() => useDraftSync(store, source, '"v1"', delay));
  return { store, hook };
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

/** DraftSyncTests (WP-6.15, fake time): the draft kept on the server as the person works. */
describe('useDraftSync', () => {
  it('saves once the person pauses, with the draft tag, and the next save with the tag it got back', async () => {
    const saves: { canvas: CanvasDocument; etag: string | undefined }[] = [];
    const save = vi.fn(async (canvas: CanvasDocument, etag: string | undefined) => {
      saves.push({ canvas, etag });
      return Promise.resolve({
        etag: `"v${String(saves.length + 1)}"`,
        checklist: [{ nodeId: 'kb', severity: 'warning', code: 'x', message: 'Check.' }],
      });
    });
    const { store, hook } = setUp(sourceOf(save));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
      store.getState().moveBy('kb', 16, 0);
    });
    expect(hook.result.current.status).toBe('pending');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay - 10);
    });
    expect(save).not.toHaveBeenCalled();
    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });

    expect(save).toHaveBeenCalledTimes(1);
    expect(saves[0]?.etag).toBe('"v1"');
    expect(saves[0]?.canvas.layout?.kb).toEqual({ x: 648, y: -100 });
    expect(hook.result.current.status).toBe('saved');
    expect(store.getState().savedRevision).toBe(store.getState().revision);
    expect(store.getState().issues).toHaveLength(1);

    act(() => {
      store.getState().moveBy('kb', 0, 16);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });
    expect(saves[1]?.etag).toBe('"v2"');
  });

  it('stops on a conflict, and reloads the server draft when asked', async () => {
    const save = vi.fn(async () => Promise.reject(new ApiError(412, 'concurrency.stale', 'Stale.')));
    const load = vi.fn(async () => Promise.resolve({ canvas: loopAgent, etag: '"v7"', checklist: [] }));
    const { store, hook } = setUp(sourceOf(save, load));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });
    expect(hook.result.current.status).toBe('conflict');

    act(() => {
      store.getState().moveBy('reply', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay * 3);
    });
    expect(save).toHaveBeenCalledTimes(1);

    await act(async () => {
      await hook.result.current.reload();
    });
    expect(store.getState().document()).toEqual(loopAgent);
    expect(hook.result.current.status).toBe('saved');
  });

  it('saves again with the new tag when only the draft row moved on, as a publish moves it', async () => {
    let refuse = true;
    const save = vi.fn(async (_canvas: CanvasDocument, etag: string | undefined) => {
      if (refuse) {
        refuse = false;
        return Promise.reject(new ApiError(412, 'concurrency.stale', 'Stale.'));
      }

      return Promise.resolve({ etag: `${etag ?? ''}+`, hash: 'h1', checklist: [] });
    });
    const load = vi.fn(async () => Promise.resolve({ canvas: supportAgent, etag: '"v2"', hash: 'h1', checklist: [] }));
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    const source = sourceOf(save, load);
    const hook = renderHook(() => useDraftSync(store, source, '"v1"', delay, 'h1'));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });

    expect(save).toHaveBeenLastCalledWith(expect.anything(), '"v2"');
    expect(hook.result.current.status).toBe('saved');
  });

  it('asks the person when the draft changed elsewhere, even with a definition it knew', async () => {
    const save = vi.fn(async () => Promise.reject(new ApiError(412, 'concurrency.stale', 'Stale.')));
    const load = vi.fn(async () =>
      Promise.resolve({ canvas: loopAgent, etag: '"v3"', hash: 'h-other', checklist: [] }),
    );
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    const source = sourceOf(save, load);
    const hook = renderHook(() => useDraftSync(store, source, '"v1"', delay, 'h1'));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });

    expect(save).toHaveBeenCalledTimes(1);
    expect(hook.result.current.status).toBe('conflict');
  });

  it('overwrites the server draft with the editor one, with the server tag read again', async () => {
    let refuse = true;
    const save = vi.fn(async (_canvas: CanvasDocument, etag: string | undefined) => {
      if (refuse) {
        refuse = false;
        return Promise.reject(new ApiError(412, 'concurrency.stale', 'Stale.'));
      }

      return Promise.resolve({ etag: `${etag ?? ''}+`, checklist: [] });
    });
    const load = vi.fn(async () => Promise.resolve({ canvas: loopAgent, etag: '"v9"', checklist: [] }));
    const { store, hook } = setUp(sourceOf(save, load));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });
    await act(async () => {
      await hook.result.current.overwrite();
    });

    expect(save).toHaveBeenLastCalledWith(expect.objectContaining({ kind: 'agent' }), '"v9"');
    expect(store.getState().document().layout?.kb).toEqual({ x: 616, y: -100 });
    expect(hook.result.current.status).toBe('saved');
  });

  it('keeps the changes made offline and saves them when the browser is back', async () => {
    let online = false;
    const save = vi.fn(async () =>
      online
        ? Promise.resolve({ etag: '"v2"', checklist: [] })
        : Promise.reject(new ApiError(0, 'network.failed', 'Offline.')),
    );
    const { store, hook } = setUp(sourceOf(save));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });
    expect(hook.result.current.status).toBe('offline');

    act(() => {
      store.getState().moveBy('reply', 16, 0);
    });
    expect(hook.result.current.status).toBe('offline');

    online = true;
    await act(async () => {
      window.dispatchEvent(new Event('online'));
      await vi.advanceTimersByTimeAsync(0);
    });

    expect(save).toHaveBeenCalledTimes(2);
    expect(hook.result.current.status).toBe('saved');
    expect(store.getState().savedRevision).toBe(store.getState().revision);
  });

  it('tries again by itself while offline, and says a save failed for another reason', async () => {
    let calls = 0;
    const save = vi.fn(async () => {
      calls += 1;
      return calls === 1
        ? Promise.reject(new ApiError(0, 'network.failed', 'Offline.'))
        : Promise.reject(new ApiError(500, 'server.failed', 'No.'));
    });
    const { store, hook } = setUp(sourceOf(save));

    act(() => {
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(delay);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(offlineRetryMs);
    });

    expect(save).toHaveBeenCalledTimes(2);
    expect(hook.result.current.status).toBe('failed');
  });

  it('saves at once when asked, and adopts the tag of a draft the server replaced', async () => {
    const save = vi.fn(async (_canvas: CanvasDocument, etag: string | undefined) =>
      Promise.resolve({ etag, checklist: [] }),
    );
    const { store, hook } = setUp(sourceOf(save));

    await act(async () => {
      await hook.result.current.flush();
    });
    expect(save).not.toHaveBeenCalled();

    act(() => {
      hook.result.current.adopt('"v5"');
      store.getState().moveBy('kb', 16, 0);
    });
    await act(async () => {
      await hook.result.current.flush();
    });
    expect(save).toHaveBeenCalledWith(expect.anything(), '"v5"');
  });
});
