// Every text is a key of the catalogue (L10, section 11). British English is the catalogue Studio ships. The catalogue's type is the
// translation function's, so that a key that does not exist does not compile; TranslationCompleteness.test.ts checks the other way, that
// every key of the catalogue is used.
//
// The catalogue is in two files (L10, section 13): en-GB.json holds what the shell and the embedded chat say, and is in the entry chunk;
// en-GB.areas.json holds the areas' texts, loaded with the first area, so that the entry stays within its budget.
import i18next, { type ParseKeys } from 'i18next';
import { initReactI18next } from 'react-i18next';
import type areas from './en-GB.areas.json';
import enGB from './en-GB.json';

export const defaultLanguage = 'en-GB';

type Areas = typeof areas;

declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: { translation: typeof enGB & Areas };
    returnNull: false;
  }
}

/** A key of the catalogue, for a value that names a text rather than holding it. */
export type TextKey = ParseKeys;

export function initText(): typeof i18next {
  if (!i18next.isInitialized) {
    void i18next.use(initReactI18next).init({
      lng: defaultLanguage,
      fallbackLng: defaultLanguage,
      // A copy: adding the areas' texts merges into the resources, and the imported catalogue itself stays as it is.
      resources: { [defaultLanguage]: { translation: { ...enGB } } },
      interpolation: { escapeValue: false },
      returnNull: false,
    });
  }
  return i18next;
}

/** Adds the areas' texts to the catalogue. */
export function addAreaTexts(areas: Record<string, unknown>): void {
  initText().addResourceBundle(defaultLanguage, 'translation', areas, true, true);
}

let areaTexts: Promise<void> | undefined;

/** Loads the areas' texts once; every lazy area waits for it before it renders. */
export function loadAreaTexts(): Promise<void> {
  areaTexts ??= import('./en-GB.areas.json').then((m) => addAreaTexts((m as { default: Record<string, unknown> }).default));
  return areaTexts;
}
