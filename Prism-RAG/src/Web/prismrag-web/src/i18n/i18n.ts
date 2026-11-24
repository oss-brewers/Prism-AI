import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';

import common from './locales/en/common.json';

export const defaultNamespace = 'common';

/** Every user-visible string lives in a resource file. English is the source language. */
export const resources = { en: { common } } as const;

export const i18n = i18next.createInstance();

// The resources are bundled, so initialisation completes synchronously and never rejects.
void i18n.use(initReactI18next).init({
  lng: 'en',
  fallbackLng: 'en',
  defaultNS: defaultNamespace,
  resources,
  initAsync: false,
  // React escapes text content itself.
  interpolation: { escapeValue: false },
});
