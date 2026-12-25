// The design system's root: the theme the person chose (or the system's), the density, and the toaster. Everything Studio renders, the
// embedded chat apart, sits inside it.
import { FluentProvider, makeStyles } from '@fluentui/react-components';
import { createContext, useContext, useEffect, type ReactNode } from 'react';
import { usePreferences, type Density } from '@/lib/preferences';
import { useMediaQuery } from './media';
import { resolveThemeMode, themes, type ThemeMode } from './theme';
import { StudioToaster } from './Toaster';

const ThemeModeContext = createContext<ThemeMode>('light');
const DensityContext = createContext<Density>('comfortable');

/** The theme in use, for what draws outside the tokens (code highlighting). */
export function useThemeMode(): ThemeMode {
  return useContext(ThemeModeContext);
}

export function useDensity(): Density {
  return useContext(DensityContext);
}

const useStyles = makeStyles({
  root: { height: '100%', display: 'flex', flexDirection: 'column' },
});

export function StudioProvider({ children }: { children: ReactNode }) {
  const choice = usePreferences((s) => s.theme);
  const density = usePreferences((s) => s.density);
  const dark = useMediaQuery('(prefers-color-scheme: dark)');
  const forcedColors = useMediaQuery('(forced-colors: active)');
  const mode = resolveThemeMode(choice, { dark, forcedColors });
  const styles = useStyles();

  useEffect(() => {
    document.documentElement.style.colorScheme = mode === 'dark' ? 'dark' : 'light';
    document.documentElement.dataset.theme = mode;
  }, [mode]);

  return (
    <ThemeModeContext.Provider value={mode}>
      <DensityContext.Provider value={density}>
        <FluentProvider theme={themes[mode]} className={styles.root} data-density={density}>
          {children}
          <StudioToaster />
        </FluentProvider>
      </DensityContext.Provider>
    </ThemeModeContext.Provider>
  );
}
