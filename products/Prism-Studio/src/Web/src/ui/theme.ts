// Studio's themes (design 12, section 11; L10, section 4): Fluent UI 9's tokens over Studio's brand ramp, a violet with #5B4BDB at its
// centre, in light, dark and high contrast. The high-contrast theme is Fluent's, which follows the system's forced colours. Components take
// colour, spacing, radii and type from the tokens only.
import { createDarkTheme, createHighContrastTheme, createLightTheme, type BrandVariants, type Theme } from '@fluentui/react-components';
import type { ThemeChoice } from '@/lib/preferences';

export const studioBrand: BrandVariants = {
  10: '#0B0724', 20: '#16113E', 30: '#221A58', 40: '#2D2472', 50: '#392E8D', 60: '#4438A7', 70: '#5041C1', 80: '#5B4BDB',
  90: '#6E60DF', 100: '#8276E4', 110: '#968BE8', 120: '#A9A0EC', 130: '#BCB6F1', 140: '#D0CBF5', 150: '#E4E1FA', 160: '#F7F6FE',
};

export type ThemeMode = 'light' | 'dark' | 'high-contrast';

const dark: Theme = {
  ...createDarkTheme(studioBrand),
  // On a dark ground the brand's foregrounds take its lighter shades, so that links and the current item keep 4.5:1.
  colorBrandForeground1: studioBrand[110],
  colorBrandForeground2: studioBrand[120],
  colorBrandForegroundLink: studioBrand[120],
  colorBrandForegroundLinkHover: studioBrand[130],
  colorBrandForegroundLinkPressed: studioBrand[110],
  colorCompoundBrandForeground1: studioBrand[110],
  colorCompoundBrandStroke: studioBrand[110],
};

export const themes: Readonly<Record<ThemeMode, Theme>> = {
  light: createLightTheme(studioBrand),
  dark,
  'high-contrast': createHighContrastTheme(),
};

/** The theme a choice gives: `system` follows the system's forced colours first, then its light or dark preference. */
export function resolveThemeMode(choice: ThemeChoice, system: { dark: boolean; forcedColors: boolean }): ThemeMode {
  if (choice !== 'system') return choice;
  if (system.forcedColors) return 'high-contrast';
  return system.dark ? 'dark' : 'light';
}
