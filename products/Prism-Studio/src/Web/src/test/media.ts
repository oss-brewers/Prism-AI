// jsdom has no layout and no media queries. This answers matchMedia from a viewport the test sets, and tells listeners when it changes, so
// that the breakpoints of design 12, section 4.2, and the system's theme and contrast can be driven by a test.

interface Viewport {
  width: number;
  dark: boolean;
  forcedColors: boolean;
  reducedMotion: boolean;
}

// Reduced motion by default: Fluent UI then skips its animations, so that a test never meets an element half way through appearing.
const initial: Viewport = { width: 1440, dark: false, forcedColors: false, reducedMotion: true };
let viewport: Viewport = { ...initial };
const lists = new Set<{ query: string; listeners: Set<(e: MediaQueryListEvent) => void>; last: boolean }>();

function evaluate(query: string): boolean {
  return query.split(/\s+and\s+/).every((part) => {
    const p = part.trim().replace(/^\(|\)$/g, '');
    if (p === 'screen' || p === 'all' || p === 'only screen') return true;
    const [feature, raw] = p.split(':').map((s) => s.trim());
    const value = raw ?? '';
    if (feature === 'min-width') return viewport.width >= parseFloat(value);
    if (feature === 'max-width') return viewport.width <= parseFloat(value);
    if (feature === 'prefers-color-scheme') return (value === 'dark') === viewport.dark;
    if (feature === 'forced-colors') return (value === 'active') === viewport.forcedColors;
    if (feature === 'prefers-reduced-motion') return (value === 'reduce') === viewport.reducedMotion;
    return false;
  });
}

export function installMedia(): void {
  window.matchMedia = (query: string): MediaQueryList => {
    const entry = { query, listeners: new Set<(e: MediaQueryListEvent) => void>(), last: evaluate(query) };
    lists.add(entry);
    return {
      get matches() { return evaluate(query); },
      media: query,
      onchange: null,
      addEventListener: (_: string, l: (e: MediaQueryListEvent) => void) => entry.listeners.add(l),
      removeEventListener: (_: string, l: (e: MediaQueryListEvent) => void) => entry.listeners.delete(l),
      addListener: (l: (e: MediaQueryListEvent) => void) => entry.listeners.add(l),
      removeListener: (l: (e: MediaQueryListEvent) => void) => entry.listeners.delete(l),
      dispatchEvent: () => true,
    } as unknown as MediaQueryList;
  };
}

export function setViewport(next: Partial<Viewport>): void {
  viewport = { ...viewport, ...next };
  for (const entry of lists) {
    const now = evaluate(entry.query);
    if (now === entry.last) continue;
    entry.last = now;
    for (const l of entry.listeners) l({ matches: now, media: entry.query } as MediaQueryListEvent);
  }
}

export function resetViewport(): void {
  setViewport(initial);
  for (const entry of [...lists]) if (entry.listeners.size === 0) lists.delete(entry);
}
