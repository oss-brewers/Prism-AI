import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';
import { create } from 'zustand';

import {
  directionOf,
  formattingLocaleOf,
  languageOf,
  pseudoLanguage,
  sourceLanguage,
  type InterfaceLanguage,
} from './languages';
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

/**
 * The English strings the shell needs before any feature loads, bundled with it, so that the first page renders at
 * once and every other language has its fallback. Every user-visible string lives in a resource file, one per feature.
 */
export const resources = { en: { common, auth, settings, models, datasets, chat, files } } as const;

/** The namespaces bundled with the shell, in English. */
export const shellNamespaces = ['common', 'auth', 'settings', 'models', 'datasets', 'chat', 'files'] as const;

/**
 * The namespaces of the features whose strings arrive with their code, not with the shell, so that the scripts the
 * browser loads before the shell renders stay within their budget: the canvas, the agents' pages and the administration.
 */
export const lazyNamespaces = ['canvas', 'agents', 'admin'] as const;

export type LazyNamespace = (typeof lazyNamespaces)[number];

export type Namespace = (typeof shellNamespaces)[number] | LazyNamespace;

/** Every namespace's strings, those loaded on demand included, as the typed keys see them. */
export type Resources = (typeof resources)['en'] & {
  readonly canvas: typeof canvasStrings;
  readonly agents: typeof agentsStrings;
  readonly admin: typeof adminStrings;
};

type Strings = Record<string, unknown>;

/**
 * Every resource file that is not bundled with the shell, one script each, fetched the first time its language and
 * feature are shown (FR-ADM-013): the translations, and the English strings of the features loaded on demand.
 */
const resourceFiles = import.meta.glob<{ default: Strings }>([
  './locales/*/*.json',
  '!./locales/en/{common,auth,settings,models,datasets,chat,files}.json',
]);

export const i18n = i18next.createInstance();

// The English resources are bundled, so initialisation completes synchronously and never rejects.
void i18n.use(initReactI18next).init({
  lng: sourceLanguage,
  fallbackLng: sourceLanguage,
  defaultNS: defaultNamespace,
  ns: [...shellNamespaces],
  resources,
  initAsync: false,
  // React escapes text content itself.
  interpolation: { escapeValue: false },
});

/**
 * The pseudo-locale (FR-ADM-013, NFR-UX-006): every string bracketed and lengthened, so that a string that is not in
 * a resource file, one put together from pieces, or a layout that cannot take longer text, shows. Placeholders are
 * kept, so the values put into a string stay inside its brackets.
 */
export function pseudoLocalise(value: unknown): unknown {
  if (typeof value === 'string') {
    return `⟦${value.replace(/\{\{[^}]+\}\}|[aeiou]/g, (part) => (part.length > 1 ? part : `${part}${part}`))}⟧`;
  }

  if (value !== null && typeof value === 'object') {
    return Object.fromEntries(Object.entries(value).map(([key, inner]) => [key, pseudoLocalise(inner)]));
  }

  return value;
}

async function englishOf(name: Namespace): Promise<Strings> {
  if (!i18n.hasResourceBundle(sourceLanguage, name)) {
    const file = resourceFiles[`./locales/en/${name}.json`];
    if (file === undefined) {
      throw new Error(`There is no English resource file for ${name}.`);
    }

    i18n.addResourceBundle(sourceLanguage, name, (await file()).default);
  }

  return i18n.getResourceBundle(sourceLanguage, name) as Strings;
}

/** Loads one namespace in one language, once; a translation that is missing leaves the English fallback. */
async function loadBundle(language: InterfaceLanguage, name: Namespace): Promise<void> {
  const english = await englishOf(name);
  if (language === sourceLanguage || i18n.hasResourceBundle(language, name)) {
    return;
  }

  if (language === pseudoLanguage) {
    i18n.addResourceBundle(language, name, pseudoLocalise(english));
    return;
  }

  const file = resourceFiles[`./locales/${language}/${name}.json`];
  if (file !== undefined) {
    i18n.addResourceBundle(language, name, (await file()).default);
  }
}

/** The language the interface shows now. */
export function currentLanguage(): InterfaceLanguage {
  return languageOf(i18n.language);
}

/** Loads the strings of features loaded on demand, in English and the current language; a route loads them with its page. */
export async function loadNamespaces(...names: readonly LazyNamespace[]): Promise<void> {
  const language = currentLanguage();
  await Promise.all(names.map((name) => loadBundle(language, name)));
}

/** The namespaces loaded so far, which a change of language loads in the new language before it switches. */
function loadedNamespaces(): Namespace[] {
  return [...shellNamespaces, ...lazyNamespaces.filter((name) => i18n.hasResourceBundle(sourceLanguage, name))];
}

const languageKey = 'prismrag.language';

/** The language this browser last showed, or the pseudo-language when a test or a translator chose it. */
function storedLanguage(): string | undefined {
  try {
    return window.localStorage.getItem(languageKey) ?? undefined;
  } catch {
    return undefined;
  }
}

function storeLanguage(language: InterfaceLanguage): void {
  try {
    window.localStorage.setItem(languageKey, language);
  } catch {
    // A browser that keeps nothing still shows the language for this tab.
  }
}

/** How dates, times and numbers are written: the locale, and the time zone (an IANA name) or the browser's own. */
export interface FormatSettings {
  readonly locale: string;
  readonly timeZone: string | undefined;
}

/** The format settings of the user, outside React so that a formatter reads the current ones. */
export const useFormatSettings = create<FormatSettings>(() => ({ locale: sourceLanguage, timeZone: undefined }));

/**
 * Shows the interface in a language: loads its strings for every namespace loaded so far, switches, and marks the
 * document with the language and its direction, which the design system and the browser follow (right to left for
 * Arabic). Dates and numbers follow the profile's locale when it is of the same language, else the language.
 */
export async function changeLanguage(language: InterfaceLanguage, profileLocale?: string | null): Promise<void> {
  await Promise.all(loadedNamespaces().map((name) => loadBundle(language, name)));
  if (i18n.language !== language) {
    await i18n.changeLanguage(language);
  }

  storeLanguage(language);
  useFormatSettings.setState({ locale: formattingLocaleOf(language, profileLocale) });
  document.documentElement.lang = language;
  document.documentElement.dir = directionOf(language);
}

/**
 * The language a page shows before the profile is read, as on the sign-in and public pages: the `locale` of the
 * address (the embedded widget passes it), the language this browser showed last, or the browser's own.
 */
export function initialLanguage(
  location: Pick<Location, 'search'> = window.location,
  browser: Pick<Navigator, 'languages'> = navigator,
): InterfaceLanguage {
  const asked = new URLSearchParams(location.search).get('locale');
  if (asked) {
    return languageOf(asked);
  }

  const stored = storedLanguage();
  if (stored) {
    return languageOf(stored);
  }

  return languageOf(browser.languages[0]);
}

/**
 * Applies the language and time zone of the signed-in user's profile (FR-ID-041). The pseudo-language, which is not a
 * profile choice, stays while this browser has it chosen.
 */
export async function applyProfile(profile: { readonly locale: string; readonly timeZone: string }): Promise<void> {
  const language = storedLanguage() === pseudoLanguage ? pseudoLanguage : languageOf(profile.locale);
  useFormatSettings.setState({ timeZone: profile.timeZone || undefined });
  await changeLanguage(language, profile.locale);
}
