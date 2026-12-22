import { describe, expect, it } from 'vitest';

import { languages, sourceLanguage } from './languages';

type Strings = Record<string, unknown>;

/** Every resource file, by its path: `./locales/<language>/<namespace>.json`. */
const files = import.meta.glob<Strings>('./locales/*/*.json', { eager: true, import: 'default' });

/**
 * The source of the client that may use a key: everything but the tests, the test helpers and the resource files,
 * read as text.
 */
const code = Object.entries(
  import.meta.glob<string>(['../**/*.{ts,tsx}', '!../**/*.test.{ts,tsx}', '!../test/**'], {
    eager: true,
    query: '?raw',
    import: 'default',
  }),
)
  .map(([, text]) => text)
  .join('\n');

const pluralSuffix = /_(zero|one|two|few|many|other)$/;

function read(language: string, namespace: string): Strings {
  const strings = files[`./locales/${language}/${namespace}.json`];
  if (strings === undefined) {
    throw new Error(`There is no ${language}/${namespace}.json.`);
  }

  return strings;
}

function namespacesOf(language: string): string[] {
  const prefix = `./locales/${language}/`;
  return Object.keys(files)
    .filter((file) => file.startsWith(prefix))
    .map((file) => file.slice(prefix.length, -'.json'.length))
    .sort();
}

/** Every key of a resource file as a dotted path, with its string. */
function flatten(strings: Strings, prefix = ''): Map<string, string> {
  const flat = new Map<string, string>();
  for (const [key, value] of Object.entries(strings)) {
    if (typeof value === 'string') {
      flat.set(prefix + key, value);
    } else {
      for (const [inner, text] of flatten(value as Strings, `${prefix}${key}.`)) {
        flat.set(inner, text);
      }
    }
  }

  return flat;
}

/** The keys without their plural suffixes: what a language must have, whatever its plural forms. */
function baseKeys(flat: Map<string, string>): Set<string> {
  return new Set([...flat.keys()].map((key) => key.replace(pluralSuffix, '')));
}

const placeholders = (text: string) => [...text.matchAll(/\{\{\s*([^}\s]+)\s*\}\}/g)].map((match) => match[1]).sort();

const namespaces = namespacesOf(sourceLanguage);

const translations = languages.filter((language) => language !== sourceLanguage);

describe('LocalizationCompletenessTests', () => {
  it('has every namespace in every language', () => {
    for (const language of translations) {
      expect(namespacesOf(language), language).toEqual(namespaces);
    }
  });

  it.each(translations)('has every key of English in %s, and no other', (language) => {
    const missing: string[] = [];
    const extra: string[] = [];
    for (const namespace of namespaces) {
      const english = baseKeys(flatten(read(sourceLanguage, namespace)));
      const translated = baseKeys(flatten(read(language, namespace)));
      missing.push(...[...english].filter((key) => !translated.has(key)).map((key) => `${namespace}:${key}`));
      extra.push(...[...translated].filter((key) => !english.has(key)).map((key) => `${namespace}:${key}`));
    }

    expect(missing, `missing in ${language}`).toEqual([]);
    expect(extra, `only in ${language}`).toEqual([]);
  });

  it.each(translations)('has every plural form %s needs for each plural key', (language) => {
    const categories = new Intl.PluralRules(language).resolvedOptions().pluralCategories;
    const problems: string[] = [];
    for (const namespace of namespaces) {
      const english = flatten(read(sourceLanguage, namespace));
      const translated = flatten(read(language, namespace));
      const plurals = new Set(
        [...english.keys()].filter((key) => pluralSuffix.test(key)).map((key) => key.replace(pluralSuffix, '')),
      );
      for (const key of plurals) {
        for (const category of categories) {
          if (!translated.has(`${key}_${category}`)) {
            problems.push(`${namespace}:${key}_${category}`);
          }
        }
      }
    }

    expect(problems).toEqual([]);
  });

  it.each(translations)('keeps the placeholders of every English string in %s', (language) => {
    const problems: string[] = [];
    for (const namespace of namespaces) {
      const english = flatten(read(sourceLanguage, namespace));
      const translated = flatten(read(language, namespace));
      for (const [key, text] of translated) {
        const base = key.replace(pluralSuffix, '');
        const source = english.get(key) ?? english.get(`${base}_other`) ?? english.get(base);
        if (source === undefined) {
          continue;
        }

        // A plural form for zero, one or two may say the number in words instead of {{count}}, as Arabic does.
        const wordsForCount = /_(zero|one|two)$/.test(key);
        const expected = placeholders(source).filter((name) => !(wordsForCount && name === 'count'));
        const found = placeholders(text).filter((name) => !(wordsForCount && name === 'count'));
        if (JSON.stringify(expected) !== JSON.stringify(found)) {
          problems.push(
            `${namespace}:${key} has ${found.join(', ') || 'none'} instead of ${expected.join(', ') || 'none'}`,
          );
        }
      }
    }

    expect(problems).toEqual([]);
  });

  it('has no empty string in any language', () => {
    const empty: string[] = [];
    for (const language of languages) {
      for (const namespace of namespaces) {
        for (const [key, text] of flatten(read(language, namespace))) {
          if (text.trim() === '') {
            empty.push(`${language}/${namespace}:${key}`);
          }
        }
      }
    }

    expect(empty).toEqual([]);
  });

  it('has no unused key: each English key is named in the code, or starts with a prefix the code completes', () => {
    const literals = new Set([...code.matchAll(/['"`]([A-Za-z0-9_.:-]+)['"`]/g)].map((match) => match[1]));
    // A key built at run time, such as t(`error.next.${step}`): every key under the fixed start counts as used.
    const prefixes = [...code.matchAll(/`([A-Za-z0-9_.:-]+)\$\{/g)].map((match) => match[1] ?? '');

    const unused: string[] = [];
    for (const namespace of namespaces) {
      for (const key of baseKeys(flatten(read(sourceLanguage, namespace)))) {
        const named = literals.has(key) || literals.has(`${namespace}:${key}`);
        const completed = prefixes.some((prefix) => key.startsWith(prefix) || `${namespace}:${key}`.startsWith(prefix));
        if (!named && !completed) {
          unused.push(`${namespace}:${key}`);
        }
      }
    }

    expect(unused).toEqual([]);
  });
});
