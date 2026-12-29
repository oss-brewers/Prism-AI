// The mock server's in-memory database (L10, section 10): collections of rows by workspace. Reset to the seed for each test.
import { seed } from './seed';

export interface Row {
  id: string;
  slug?: string;
  workspace?: string;
  [field: string]: unknown;
}

let counter = 0;

export function newId(prefix = 'm'): string {
  counter += 1;
  return `${prefix}_${Date.now().toString(36)}${counter.toString(36).padStart(4, '0')}`;
}

export class MockDatabase {
  private collections = new Map<string, Row[]>();

  constructor(rows: Record<string, Row[]> = {}) {
    for (const [name, items] of Object.entries(rows)) this.collections.set(name, items.map((r) => ({ ...r })));
  }

  list(collection: string, workspace?: string, where: Record<string, string> = {}): Row[] {
    return (this.collections.get(collection) ?? []).filter((row) =>
      (workspace === undefined || row.workspace === undefined || row.workspace === workspace)
      && Object.entries(where).every(([k, v]) => row[k] === undefined || row[k] === v));
  }

  find(collection: string, idOrSlug: string, workspace?: string): Row | undefined {
    return this.list(collection, workspace).find((row) => row.id === idOrSlug || row.slug === idOrSlug);
  }

  insert(collection: string, row: Omit<Row, 'id'> & { id?: string }): Row {
    const stored: Row = { ...row, id: row.id ?? newId(collection.slice(0, 3)) };
    this.collections.set(collection, [...(this.collections.get(collection) ?? []), stored]);
    return stored;
  }

  update(collection: string, id: string, changes: Record<string, unknown>): Row | undefined {
    const rows = this.collections.get(collection) ?? [];
    const index = rows.findIndex((row) => row.id === id);
    if (index < 0) return undefined;
    const next = { ...rows[index]!, ...changes, id };
    rows[index] = next;
    return next;
  }

  remove(collection: string, id: string): boolean {
    const rows = this.collections.get(collection) ?? [];
    const next = rows.filter((row) => row.id !== id);
    this.collections.set(collection, next);
    return next.length !== rows.length;
  }
}

export let db = new MockDatabase(seed());

/** Back to the seed: each test starts from the same workspace. */
export function resetDatabase(): void {
  db = new MockDatabase(seed());
}
