import { create } from 'zustand';

interface ThemeState {
  readonly dark: boolean;
  readonly setDark: (dark: boolean) => void;
}

const themeKey = 'prismrag.theme';

function storedDark(): boolean {
  try {
    return window.localStorage.getItem(themeKey) === 'dark';
  } catch {
    return false;
  }
}

/** The colour theme the user chose for this browser (FR-ID-041); the profile keeps the preference for every browser. */
export const useTheme = create<ThemeState>((set) => ({
  dark: storedDark(),
  setDark: (dark) => {
    try {
      window.localStorage.setItem(themeKey, dark ? 'dark' : 'light');
    } catch {
      // A browser that keeps nothing still switches for this tab.
    }

    set({ dark });
  },
}));
