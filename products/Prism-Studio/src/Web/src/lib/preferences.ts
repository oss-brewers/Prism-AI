// A person's preferences (L10, section 9): theme, density, the navigation's width, panel sizes, grid columns, the last workspace and the
// recent objects the command palette offers first. A Zustand store persisted to local storage; nothing here is shared with the server.
// It lives in lib/ rather than app/ so that the design-system layer (ui/) can keep a panel's size or a grid's columns without reaching up.
import { create } from 'zustand';
import { createJSONStorage, persist } from 'zustand/middleware';

export type ThemeChoice = 'system' | 'light' | 'dark' | 'high-contrast';
export type Density = 'comfortable' | 'compact';

export interface ColumnPreference {
  order?: string[];
  widths?: Record<string, number>;
}

export interface RecentItem {
  /** A stable identifier: the object's kind and id. */
  id: string;
  title: string;
  href: string;
  kind: string;
}

export interface PreferencesState {
  theme: ThemeChoice;
  density: Density;
  /** The person's choice for the navigation rail; null follows the window's width (design 12, section 4.1). */
  navExpanded: boolean | null;
  panelSizes: Record<string, number>;
  columns: Record<string, ColumnPreference>;
  lastWorkspace: string | null;
  recent: RecentItem[];
  /** Hints and checklists the person dismissed, by key ("getting-started:default"). */
  dismissed: Record<string, true>;
  dismiss(key: string): void;
  setTheme(theme: ThemeChoice): void;
  setDensity(density: Density): void;
  setNavExpanded(expanded: boolean | null): void;
  setPanelSize(key: string, size: number | null): void;
  setColumns(key: string, columns: ColumnPreference | null): void;
  setLastWorkspace(workspace: string): void;
  addRecent(item: RecentItem): void;
  reset(): void;
}

export const preferencesKey = 'prism.studio.preferences';
const maxRecent = 8;

const initial = {
  theme: 'system' as ThemeChoice,
  density: 'comfortable' as Density,
  navExpanded: null,
  panelSizes: {},
  columns: {},
  lastWorkspace: null,
  recent: [],
  dismissed: {},
};

function without<T>(record: Record<string, T>, key: string): Record<string, T> {
  const { [key]: _dropped, ...rest } = record;
  return rest;
}

export const usePreferences = create<PreferencesState>()(
  persist(
    (set) => ({
      ...initial,
      setTheme: (theme) => set({ theme }),
      setDensity: (density) => set({ density }),
      setNavExpanded: (navExpanded) => set({ navExpanded }),
      setPanelSize: (key, size) => set((s) => ({ panelSizes: size === null ? without(s.panelSizes, key) : { ...s.panelSizes, [key]: size } })),
      setColumns: (key, columns) => set((s) => ({ columns: columns === null ? without(s.columns, key) : { ...s.columns, [key]: columns } })),
      setLastWorkspace: (lastWorkspace) => set({ lastWorkspace }),
      addRecent: (item) => set((s) => ({ recent: [item, ...s.recent.filter((r) => r.id !== item.id)].slice(0, maxRecent) })),
      dismiss: (key) => set((s) => ({ dismissed: { ...s.dismissed, [key]: true } })),
      reset: () => set(initial),
    }),
    {
      name: preferencesKey,
      version: 1,
      storage: createJSONStorage(() => localStorage),
      partialize: ({ theme, density, navExpanded, panelSizes, columns, lastWorkspace, recent, dismissed }) =>
        ({ theme, density, navExpanded, panelSizes, columns, lastWorkspace, recent, dismissed }),
    },
  ),
);
