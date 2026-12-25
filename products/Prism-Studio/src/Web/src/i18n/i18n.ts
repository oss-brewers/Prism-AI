// Every text is a key of the catalogue (L10, section 11). British English is the catalogue Studio ships. The catalogue's type is the
// translation function's, so that a key that does not exist does not compile; TranslationCompleteness.test.ts checks the other way, that
// every key of the catalogue is used.
import i18next, { type ParseKeys } from 'i18next';
import { initReactI18next } from 'react-i18next';
import enGB from './en-GB.json';

export const defaultLanguage = 'en-GB';

declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: { translation: typeof enGB };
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
      resources: { [defaultLanguage]: { translation: enGB } },
      interpolation: { escapeValue: false },
      returnNull: false,
    });
  }
  return i18next;
}
