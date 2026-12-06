import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';

import type adminStrings from './locales/en/admin.json';
import type agentsStrings from './locales/en/agents.json';
import auth from './locales/en/auth.json';
import type canvasStrings from './locales/en/canvas.json';
import chat from './locales/en/chat.json';
import common from './locales/en/common.json';
import datasets from './locales/en/datasets.json';
import files from './locales/en/files.json';
import models from './locales/en/models.json';
import settings from './locales/en/settings.json';

export const defaultNamespace = 'common';

/** Every user-visible string lives in a resource file, one per feature. English is the source language. */
export const resources = { en: { common, auth, settings, models, datasets, chat, files } } as const;

/**
 * The namespaces of the features whose strings arrive with their code, not with the shell, so that the scripts the
 * browser loads before the shell renders stay within their budget: the canvas, the agents' pages and the administration.
 */
export const lazyNamespaces = {
  canvas: () => import('./locales/en/canvas.json'),
  agents: () => import('./locales/en/agents.json'),
  admin: () => import('./locales/en/admin.json'),
} as const;

export type LazyNamespace = keyof typeof lazyNamespaces;

/** Every namespace's strings, those loaded on demand included, as the typed keys see them. */
export type Resources = (typeof resources)['en'] & {
  readonly canvas: typeof canvasStrings;
  readonly agents: typeof agentsStrings;
  readonly admin: typeof adminStrings;
};

export const i18n = i18next.createInstance();

// The resources are bundled, so initialisation completes synchronously and never rejects.
void i18n.use(initReactI18next).init({
  lng: 'en',
  fallbackLng: 'en',
  defaultNS: defaultNamespace,
  ns: ['common', 'auth', 'settings', 'models', 'datasets', 'chat', 'files'],
  resources,
  initAsync: false,
  // React escapes text content itself.
  interpolation: { escapeValue: false },
});

/**
 * The pseudo-locale of the tests (FR-ADM-013): every string bracketed and lengthened, so that a string that is not
 * in a resource file, or a layout that cannot take longer text, shows.
 */
export function pseudoLocalise(value: unknown): unknown {
  if (typeof value === 'string') {
    return `[${value.replace(/\{\{[^}]+\}\}|[aeiou]/g, (part) => (part.length > 1 ? part : `${part}${part}`))}]`;
  }

  if (value !== null && typeof value === 'object') {
    return Object.fromEntries(Object.entries(value).map(([key, inner]) => [key, pseudoLocalise(inner)]));
  }

  return value;
}

/** Loads the strings of features loaded on demand, once; a route loads them with its page. */
export async function loadNamespaces(...names: readonly LazyNamespace[]): Promise<void> {
  await Promise.all(
    names.map(async (name) => {
      if (!i18n.hasResourceBundle('en', name)) {
        const strings = await lazyNamespaces[name]();
        i18n.addResourceBundle('en', name, strings.default);
      }
    }),
  );
}
