// Code highlighting, loaded on demand (L10, sections 1 and 13): Shiki's core with the JavaScript regular-expression engine (no WebAssembly,
// which the content security policy does not allow), the languages Studio shows, each loaded when first asked for, and two themes. The result
// is a React tree made from Shiki's syntax tree, never HTML set from a string (L10, section 12).
import { toJsxRuntime } from 'hast-util-to-jsx-runtime';
import type { ReactNode } from 'react';
import { Fragment, jsx, jsxs } from 'react/jsx-runtime';
import { createHighlighterCore, type HighlighterCore, type LanguageRegistration } from 'shiki/core';
import { createJavaScriptRegexEngine } from 'shiki/engine/javascript';

type Loader = () => Promise<{ default: LanguageRegistration[] }>;

const languages: Readonly<Record<string, Loader>> = {
  json: () => import('shiki/langs/json.mjs'),
  yaml: () => import('shiki/langs/yaml.mjs'),
  python: () => import('shiki/langs/python.mjs'),
  typescript: () => import('shiki/langs/typescript.mjs'),
  javascript: () => import('shiki/langs/javascript.mjs'),
  bash: () => import('shiki/langs/bash.mjs'),
  csharp: () => import('shiki/langs/csharp.mjs'),
  sql: () => import('shiki/langs/sql.mjs'),
  http: () => import('shiki/langs/http.mjs'),
  xml: () => import('shiki/langs/xml.mjs'),
  markdown: () => import('shiki/langs/markdown.mjs'),
};

const aliases: Readonly<Record<string, string>> = {
  ts: 'typescript', js: 'javascript', sh: 'bash', shell: 'bash', shellscript: 'bash', cs: 'csharp', 'c#': 'csharp', py: 'python',
  yml: 'yaml', md: 'markdown', html: 'xml', curl: 'bash',
};

export function knownLanguage(language: string): string | undefined {
  const name = aliases[language.toLowerCase()] ?? language.toLowerCase();
  return name in languages ? name : undefined;
}

let highlighter: Promise<HighlighterCore> | undefined;
const loaded = new Set<string>();

function core(): Promise<HighlighterCore> {
  highlighter ??= createHighlighterCore({
    // The high-contrast pair: every token meets 4.5:1 on its background (STU-UX-3; the AccessibilitySuite checks it).
    themes: [import('shiki/themes/github-light-high-contrast.mjs'), import('shiki/themes/github-dark-high-contrast.mjs')],
    langs: [],
    engine: createJavaScriptRegexEngine(),
  });
  return highlighter;
}

/** The highlighted code as React elements, or undefined for a language Studio does not highlight. */
export async function highlight(code: string, language: string, dark: boolean): Promise<ReactNode | undefined> {
  const name = knownLanguage(language);
  if (name === undefined) return undefined;
  const h = await core();
  if (!loaded.has(name)) {
    await h.loadLanguage((await languages[name]!()).default);
    loaded.add(name);
  }
  const tree = h.codeToHast(code, { lang: name, theme: dark ? 'github-dark-high-contrast' : 'github-light-high-contrast' });
  return toJsxRuntime(tree, { Fragment, jsx, jsxs });
}
