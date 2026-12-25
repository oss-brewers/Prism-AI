// A list's filters, sort and search live in the address (design 12, sections 3 and 5.1), so that a filtered list can be bookmarked and shared
// and the back button restores it. A change replaces the history entry: navigating is a step back, filtering is not.
import { useCallback } from 'react';
import { useSearchParams } from 'react-router';

export function useUrlState(name: string, fallback = ''): [string, (value: string) => void] {
  const [params, setParams] = useSearchParams();
  const value = params.get(name) ?? fallback;
  const set = useCallback((next: string) => {
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next === '' || next === fallback) updated.delete(name);
      else updated.set(name, next);
      return updated;
    }, { replace: true });
  }, [name, fallback, setParams]);
  return [value, set];
}

/** A filter with several values (`?state=live&state=draft`). */
export function useUrlList(name: string): [string[], (values: readonly string[]) => void] {
  const [params, setParams] = useSearchParams();
  const values = params.getAll(name);
  const set = useCallback((next: readonly string[]) => {
    setParams((current) => {
      const updated = new URLSearchParams(current);
      updated.delete(name);
      for (const v of next) updated.append(name, v);
      return updated;
    }, { replace: true });
  }, [name, setParams]);
  return [values, set];
}

/** Clears the named parameters at once ("Clear filters"). */
export function useClearUrlState(names: readonly string[]): () => void {
  const [, setParams] = useSearchParams();
  return useCallback(() => {
    setParams((current) => {
      const updated = new URLSearchParams(current);
      for (const n of names) updated.delete(n);
      return updated;
    }, { replace: true });
  }, [names, setParams]);
}
