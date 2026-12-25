// Every text is a key of the catalogue (L10, section 11). British English is the catalogue Studio ships.
import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';
import enGB from './en-GB.json';

export const defaultLanguage = 'en-GB';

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
