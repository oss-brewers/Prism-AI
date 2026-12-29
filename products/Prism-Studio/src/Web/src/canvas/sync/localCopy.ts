// The copy of an unsaved draft on the device (L10, section 6.9): written on every pending change and removed once saved, so that a crash or a
// closed tab loses nothing. IndexedDB where the browser has it; memory otherwise (and in tests).
import type { CanvasDocument } from '../document';

export interface LocalDraft {
  document: CanvasDocument;
  baseHash: string;
  at: number;
}

export interface LocalCopy {
  get(key: string): Promise<LocalDraft | undefined>;
  put(key: string, value: LocalDraft): Promise<void>;
  remove(key: string): Promise<void>;
}

export function memoryCopy(): LocalCopy & { entries: Map<string, LocalDraft> } {
  const entries = new Map<string, LocalDraft>();
  return {
    entries,
    get: (key) => Promise.resolve(entries.get(key)),
    put: (key, value) => { entries.set(key, value); return Promise.resolve(); },
    remove: (key) => { entries.delete(key); return Promise.resolve(); },
  };
}

const databaseName = 'prism-studio';
const storeName = 'drafts';

function open(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(databaseName, 1);
    request.onupgradeneeded = () => request.result.createObjectStore(storeName);
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB is not available.'));
  });
}

function run<T>(mode: IDBTransactionMode, work: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  return open().then((db) => new Promise<T>((resolve, reject) => {
    const tx = db.transaction(storeName, mode);
    const request = work(tx.objectStore(storeName));
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB refused the request.'));
    tx.oncomplete = () => db.close();
  }));
}

export function indexedDbCopy(): LocalCopy {
  return {
    get: (key) => run<LocalDraft | undefined>('readonly', (s) => s.get(key) as IDBRequest<LocalDraft | undefined>).catch(() => undefined),
    put: (key, value) => run('readwrite', (s) => s.put(value, key)).then(() => undefined, () => undefined),
    remove: (key) => run('readwrite', (s) => s.delete(key)).then(() => undefined, () => undefined),
  };
}

/** The device's copy where it can be kept, else one in memory. */
export function deviceCopy(): LocalCopy {
  return typeof indexedDB === 'undefined' ? memoryCopy() : indexedDbCopy();
}
