// Local and session storage that never throws: a browser that refuses storage (a private window, a full quota) loses the convenience, not
// the page. Nothing secret is ever written here (L10, sections 5 and 12).

function store(kind: 'local' | 'session'): Storage | undefined {
  try {
    return kind === 'local' ? window.localStorage : window.sessionStorage;
  } catch {
    return undefined;
  }
}

export function readJson<T>(kind: 'local' | 'session', key: string): T | undefined {
  try {
    const text = store(kind)?.getItem(key);
    return text === null || text === undefined ? undefined : (JSON.parse(text) as T);
  } catch {
    return undefined;
  }
}

export function writeJson(kind: 'local' | 'session', key: string, value: unknown): void {
  try {
    store(kind)?.setItem(key, JSON.stringify(value));
  } catch {
    // Storage is a convenience; a refusal is not an error the person can act on.
  }
}

export function removeKey(kind: 'local' | 'session', key: string): void {
  try {
    store(kind)?.removeItem(key);
  } catch {
    // As above.
  }
}

/** Every key Studio keeps, so that a test can look through all of them. */
export function keysOf(kind: 'local' | 'session'): string[] {
  const s = store(kind);
  if (!s) return [];
  return Array.from({ length: s.length }, (_, i) => s.key(i)).filter((k): k is string => k !== null);
}
