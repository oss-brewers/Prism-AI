import { ApiError } from '@prismrag/client';
import { useCallback, useEffect, useRef, useState } from 'react';

import { documentToCanvas } from './canvasSerializer';
import type { CanvasStore } from './canvasStore';
import type { DraftSource } from './draftSource';

/** Where the draft stands against the server. */
export type SyncStatus = 'saved' | 'pending' | 'saving' | 'conflict' | 'offline' | 'failed';

/** How long the editor waits after the last change before it saves. */
export const autosaveDelayMs = 1500;

/** How long the editor waits before it tries again to save while offline. */
export const offlineRetryMs = 10_000;

function offline(error: unknown): boolean {
  return (error instanceof ApiError && error.status === 0) || (typeof navigator !== 'undefined' && !navigator.onLine);
}

/**
 * Keeps an editor's draft on the server (design 08, section 4.3): a change is saved once the person pauses, with the
 * entity tag of the draft it was made on. A save the server refuses as stale (412) reads the server's draft: when what
 * it does is what this editor last saved, only its row moved on, as a publish moves it, and the save is made again with
 * the new tag; otherwise the saving stops and the person is asked to reload the server's draft or overwrite it with
 * theirs. While the browser is offline the changes stay in the editor
 * and are saved when it is back.
 */
export function useDraftSync(
  store: CanvasStore,
  source: DraftSource,
  initialEtag: string | undefined,
  delayMs = autosaveDelayMs,
  initialHash?: string,
) {
  const [status, setStatus] = useState<SyncStatus>('saved');
  const etag = useRef(initialEtag);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const saving = useRef(false);
  const blocked = useRef(false);
  /** The definition hash of the draft this editor last loaded or saved. */
  const hash = useRef(initialHash);

  useEffect(() => {
    etag.current = initialEtag;
  }, [initialEtag]);

  /** Whether a stale tag is the draft's row moving on without its definition, as a publish does; the new tag is then taken. */
  const caughtUp = useCallback(async (): Promise<boolean> => {
    if (hash.current === undefined) {
      return false;
    }

    const server = await source.load();
    if (server.hash !== hash.current) {
      return false;
    }

    etag.current = server.etag;
    return true;
  }, [source]);

  const save = useCallback(async (): Promise<void> => {
    if (saving.current || blocked.current) {
      return;
    }

    const { revision, savedRevision } = store.getState();
    if (revision === savedRevision) {
      setStatus('saved');
      return;
    }

    saving.current = true;
    let wentOffline = false;
    setStatus('saving');
    try {
      const document = store.getState().document();
      let saved;
      try {
        saved = await source.save(document, etag.current);
      } catch (error) {
        if (!(error instanceof ApiError && error.status === 412 && (await caughtUp()))) {
          throw error;
        }

        saved = await source.save(document, etag.current);
      }

      etag.current = saved.etag ?? etag.current;
      hash.current = saved.hash ?? hash.current;
      store.getState().markSaved(revision);
      store.getState().setIssues(saved.checklist);
      setStatus(store.getState().revision === revision ? 'saved' : 'pending');
    } catch (error) {
      if (error instanceof ApiError && error.status === 412) {
        blocked.current = true;
        setStatus('conflict');
      } else if (offline(error)) {
        wentOffline = true;
        setStatus('offline');
        timer.current = setTimeout(() => void save(), offlineRetryMs);
      } else {
        setStatus('failed');
      }
    } finally {
      saving.current = false;
    }

    // Changes made while the save was on its way are saved in turn.
    const state = store.getState();
    if (!blocked.current && state.revision !== state.savedRevision && !wentOffline) {
      clearTimeout(timer.current);
      timer.current = setTimeout(() => void save(), delayMs);
    }
  }, [caughtUp, delayMs, source, store]);

  useEffect(() => {
    const unsubscribe = store.subscribe((state, previous) => {
      if (state.revision === previous.revision || state.revision === state.savedRevision || blocked.current) {
        return;
      }

      setStatus((current) => (current === 'offline' ? current : 'pending'));
      clearTimeout(timer.current);
      timer.current = setTimeout(() => void save(), delayMs);
    });
    const online = () => {
      if (!blocked.current) {
        void save();
      }
    };
    window.addEventListener('online', online);
    return () => {
      unsubscribe();
      window.removeEventListener('online', online);
      clearTimeout(timer.current);
    };
  }, [delayMs, save, store]);

  /** Replaces the editor's canvas with the server's draft, dropping the changes that were not saved. */
  const reload = useCallback(async () => {
    const draft = await source.load();
    etag.current = draft.etag;
    hash.current = draft.hash;
    store.getState().load(documentToCanvas(draft.canvas, store.getState().catalogue));
    store.getState().setIssues(draft.checklist);
    blocked.current = false;
    setStatus('saved');
  }, [source, store]);

  /** Saves the editor's canvas over the server's draft: the server's tag is read again first. */
  const overwrite = useCallback(async () => {
    const draft = await source.load();
    etag.current = draft.etag;
    blocked.current = false;
    await save();
  }, [save, source]);

  /** Saves now, without waiting for the pause. */
  const flush = useCallback(async () => {
    clearTimeout(timer.current);
    await save();
  }, [save]);

  /** Takes the entity tag of a draft the server replaced, as a restore of a version does. */
  const adopt = useCallback((tag: string | undefined, definition?: string) => {
    etag.current = tag;
    hash.current = definition ?? hash.current;
    blocked.current = false;
    setStatus('saved');
  }, []);

  return { status, reload, overwrite, flush, adopt };
}
