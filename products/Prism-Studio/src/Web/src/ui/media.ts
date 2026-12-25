// The breakpoints of design 12, section 4.2, and the system's preferences, read as media queries that re-render when they change.
import { useMemo, useSyncExternalStore } from 'react';

export const breakpoints = {
  /** Below: the rail is a drawer and only the narrow areas work. */
  narrow: 768,
  /** Below: the side panel covers the content and the canvas is read-only. */
  medium: 1024,
  /** From here the rail is expanded unless the person chose otherwise. */
  navExpanded: 1280,
  wide: 1440,
} as const;

function subscribe(query: string) {
  return (onChange: () => void) => {
    if (typeof window.matchMedia !== 'function') return () => undefined;
    const list = window.matchMedia(query);
    list.addEventListener('change', onChange);
    return () => list.removeEventListener('change', onChange);
  };
}

export function useMediaQuery(query: string): boolean {
  const listen = useMemo(() => subscribe(query), [query]);
  return useSyncExternalStore(
    listen,
    () => typeof window.matchMedia === 'function' && window.matchMedia(query).matches,
    () => false,
  );
}

export function useMinWidth(px: number): boolean {
  return useMediaQuery(`(min-width: ${px}px)`);
}

export function useReducedMotion(): boolean {
  return useMediaQuery('(prefers-reduced-motion: reduce)');
}
