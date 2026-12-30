// Keeping a draft in step with the server (L10, section 6.9). A pure state machine of the save state, and a controller that saves 1.5 s after
// the last edit, never overtakes a save in flight, keeps a copy on the device while a change is unsaved, retries every 10 s when offline,
// and turns the server's "draft changed" into a conflict carrying the server's draft. The hash is never computed here, only kept from the
// server's answers.
import { ApiError, unreachableCode } from '@/api/problems';
import type { CanvasDocument } from '../document';
import type { CanvasStore } from '../store';
import type { LocalCopy } from './localCopy';

export type SyncStatus = 'saved' | 'pending' | 'saving' | 'conflict' | 'offline' | 'failed';
export const autosaveDelayMs = 1500;
export const offlineRetryMs = 10_000;

export interface SyncState {
  status: SyncStatus;
  /** The hash the server gave for the last accepted save: every save is sent against it. */
  baseHash: string;
  savedRevision: number;
  error?: unknown;
  theirs?: { document: CanvasDocument; hash: string };
}

export type SyncEvent =
  | { type: 'edited' }
  | { type: 'saving' }
  | { type: 'saved'; hash: string; revision: number; current: number }
  | { type: 'conflict'; document: CanvasDocument; hash: string }
  | { type: 'offline' }
  | { type: 'failed'; error: unknown }
  | { type: 'resolved'; hash: string };

/** The state after an event (pure; draftSync.test.ts walks every transition). */
export function next(state: SyncState, event: SyncEvent): SyncState {
  switch (event.type) {
    case 'edited':
      // An edit while saving waits for the next save; a conflict stays until the person resolves it.
      return state.status === 'saving' || state.status === 'conflict' ? state : { ...state, status: 'pending' };
    case 'saving':
      return state.status === 'conflict' ? state : { ...state, status: 'saving' };
    case 'saved': {
      const { error: _e, theirs: _t, ...rest } = state;
      return { ...rest, baseHash: event.hash, savedRevision: event.revision, status: event.current > event.revision ? 'pending' : 'saved' };
    }
    case 'conflict':
      return { ...state, status: 'conflict', theirs: { document: event.document, hash: event.hash } };
    case 'offline':
      return { ...state, status: 'offline' };
    case 'failed':
      return { ...state, status: 'failed', error: event.error };
    case 'resolved': {
      const { theirs: _t, ...rest } = state;
      return { ...rest, baseHash: event.hash, status: 'pending' };
    }
    default:
      return state;
  }
}

export interface SaveAnswer {
  documentHash: string;
  revision: number;
}

export interface DraftSyncOptions {
  store: CanvasStore;
  baseHash: string;
  key: string;
  save: (document: CanvasDocument, baseHash: string) => Promise<SaveAnswer>;
  local: LocalCopy;
  onChange?: (state: SyncState) => void;
  delayMs?: number;
  retryMs?: number;
}

/** What a draft_changed refusal carries: the server's current draft (L09, section 2.1). */
function theirsOf(error: unknown): { document: CanvasDocument; hash: string } | undefined {
  if (!(error instanceof ApiError) || error.code !== 'studio.design.draft_changed') return undefined;
  const current = error.problem.extensions?.current as { document?: CanvasDocument; documentHash?: string } | undefined;
  return current?.document && current.documentHash ? { document: current.document, hash: current.documentHash } : undefined;
}

export class DraftSync {
  private state: SyncState;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private inFlight = false;
  private stopped = false;
  private readonly unsubscribe: () => void;

  constructor(private readonly options: DraftSyncOptions) {
    this.state = { status: 'saved', baseHash: options.baseHash, savedRevision: options.store.getState().revision };
    let revision = options.store.getState().revision;
    this.unsubscribe = options.store.subscribe((s) => {
      if (s.revision === revision) return;
      revision = s.revision;
      this.edited();
    });
  }

  get current(): SyncState {
    return this.state;
  }

  private emit(event: SyncEvent): void {
    this.state = next(this.state, event);
    this.options.onChange?.(this.state);
  }

  private edited(): void {
    this.emit({ type: 'edited' });
    void this.options.local.put(this.options.key, { document: this.options.store.getState().document(), baseHash: this.state.baseHash, at: Date.now() });
    this.schedule(this.options.delayMs ?? autosaveDelayMs);
  }

  private schedule(ms: number): void {
    if (this.stopped) return;
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.flush(), ms);
  }

  /** Saves now if there is something to save and no save is in flight. */
  async flush(): Promise<void> {
    if (this.inFlight || this.stopped || this.state.status === 'conflict') return;
    const store = this.options.store.getState();
    if (store.revision === this.state.savedRevision) return;
    const revision = store.revision;
    this.inFlight = true;
    this.emit({ type: 'saving' });
    try {
      const answer = await this.options.save(store.document(), this.state.baseHash);
      this.options.store.getState().markSaved(revision);
      const current = this.options.store.getState().revision;
      this.emit({ type: 'saved', hash: answer.documentHash, revision, current });
      if (current === revision) void this.options.local.remove(this.options.key);
      else this.schedule(this.options.delayMs ?? autosaveDelayMs);
    } catch (error) {
      const theirs = theirsOf(error);
      if (theirs) this.emit({ type: 'conflict', ...theirs });
      else if (error instanceof ApiError && error.code === unreachableCode) {
        this.emit({ type: 'offline' });
        this.schedule(this.options.retryMs ?? offlineRetryMs);
      } else this.emit({ type: 'failed', error });
    } finally {
      this.inFlight = false;
    }
  }

  /** Keep mine: the next save goes against the server's hash, overwriting theirs. */
  keepMine(): void {
    const theirs = this.state.theirs;
    if (!theirs) return;
    this.emit({ type: 'resolved', hash: theirs.hash });
    this.state = { ...this.state, savedRevision: -1 };
    void this.flush();
  }

  /** Take theirs: the canvas shows the server's draft; mine is returned for the clipboard. */
  takeTheirs(): string | undefined {
    const theirs = this.state.theirs;
    if (!theirs) return undefined;
    const mine = JSON.stringify(this.options.store.getState().document(), null, 2);
    this.options.store.getState().load(theirs.document);
    this.state = { status: 'saved', baseHash: theirs.hash, savedRevision: this.options.store.getState().revision };
    this.options.onChange?.(this.state);
    void this.options.local.remove(this.options.key);
    return mine;
  }

  /** Another person's save, followed by a canvas open read-only: it shows their draft, and the next save, if the canvas becomes editable, goes
   *  against their hash. Nothing is followed over a change of this canvas's own that is not saved. */
  follow(document: CanvasDocument, hash: string): boolean {
    if (this.stopped || this.state.status !== 'saved' || this.options.store.getState().revision !== this.state.savedRevision) return false;
    this.options.store.getState().load(document);
    this.state = { status: 'saved', baseHash: hash, savedRevision: this.options.store.getState().revision };
    this.options.onChange?.(this.state);
    void this.options.local.remove(this.options.key);
    return true;
  }

  /** Node by node: a merged document, saved against the server's hash. */
  merge(document: CanvasDocument): void {
    const theirs = this.state.theirs;
    if (!theirs) return;
    this.options.store.getState().load(document);
    this.emit({ type: 'resolved', hash: theirs.hash });
    this.state = { ...this.state, savedRevision: -1 };
    void this.flush();
  }

  stop(): void {
    this.stopped = true;
    clearTimeout(this.timer);
    this.unsubscribe();
  }
}

/** The nodes two documents disagree on, for the conflict panel's node-by-node choice. */
export function changedNodes(mine: CanvasDocument, theirs: CanvasDocument): { id: string; mine?: CanvasDocument['nodes'][number]; theirs?: CanvasDocument['nodes'][number] }[] {
  const a = new Map(mine.nodes.map((n) => [n.id, n]));
  const b = new Map(theirs.nodes.map((n) => [n.id, n]));
  const ids = [...new Set([...a.keys(), ...b.keys()])].sort();
  return ids.filter((id) => JSON.stringify(a.get(id)) !== JSON.stringify(b.get(id))).map((id) => ({ id, ...(a.has(id) ? { mine: a.get(id)! } : {}), ...(b.has(id) ? { theirs: b.get(id)! } : {}) }));
}

/** Theirs, with the chosen nodes taken from mine (and my edges among nodes that are mine). */
export function mergeNodes(mine: CanvasDocument, theirs: CanvasDocument, takeMine: ReadonlySet<string>): CanvasDocument {
  const mineById = new Map(mine.nodes.map((n) => [n.id, n]));
  const nodes = theirs.nodes.filter((n) => !takeMine.has(n.id) || mineById.has(n.id)).map((n) => (takeMine.has(n.id) ? mineById.get(n.id)! : n));
  for (const id of takeMine) if (!theirs.nodes.some((n) => n.id === id) && mineById.has(id)) nodes.push(mineById.get(id)!);
  const present = new Set(nodes.map((n) => n.id));
  const key = (e: { from: string; to: string; port?: string }) => `${e.from}|${e.port ?? ''}|${e.to}`;
  const edges = [...theirs.edges, ...mine.edges.filter((e) => takeMine.has(e.from) || takeMine.has(e.to))]
    .filter((e, i, all) => present.has(e.from) && present.has(e.to) && all.findIndex((x) => key(x) === key(e)) === i);
  return { ...theirs, nodes, edges, layout: { ...theirs.layout, ...Object.fromEntries([...takeMine].filter((id) => mine.layout?.[id]).map((id) => [id, mine.layout![id]!])) } };
}
