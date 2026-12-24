import type { HighlighterCore } from 'shiki/core';

/** One coloured piece of a highlighted line. */
export interface HighlightedToken {
  readonly content: string;
  readonly color: string | undefined;
}

/** The themes code is highlighted in, by the application's theme. */
const themes = { light: 'github-light', dark: 'github-dark' } as const;

/** The names a fence may give a language, and the grammar each loads. */
const aliases: Readonly<Record<string, string>> = {
  js: 'javascript',
  ts: 'typescript',
  py: 'python',
  cs: 'csharp',
  'c#': 'csharp',
  sh: 'bash',
  shell: 'bash',
  ps1: 'powershell',
  yml: 'yaml',
  md: 'markdown',
};

let highlighter: Promise<HighlighterCore> | undefined;

/**
 * The highlighter, created the first time a code block asks for it (design 08, section 6: on demand): the regular
 * expression engine in JavaScript, so that no WebAssembly is fetched, the two themes, and no grammar until one is used.
 */
async function load(): Promise<HighlighterCore> {
  highlighter ??= (async () => {
    const [{ createHighlighterCore }, { createJavaScriptRegexEngine }, { bundledThemes }] = await Promise.all([
      import('shiki/core'),
      import('shiki/engine/javascript'),
      import('shiki/themes'),
    ]);
    return createHighlighterCore({
      themes: [bundledThemes[themes.light](), bundledThemes[themes.dark]()],
      langs: [],
      engine: createJavaScriptRegexEngine(),
    });
  })();
  return highlighter;
}

/** The grammar a fence's language names, or undefined for one the highlighter does not know. */
export async function grammarOf(language: string): Promise<string | undefined> {
  const name = aliases[language.toLowerCase()] ?? language.toLowerCase();
  const { bundledLanguages } = await import('shiki/langs');
  return Object.hasOwn(bundledLanguages, name) ? name : undefined;
}

/**
 * The lines of a code block as coloured tokens, or undefined when its language is unknown. Each token is text with a
 * colour, which the code block renders as text: nothing the highlighter returns is inserted as markup.
 */
export async function highlight(
  code: string,
  language: string,
  dark: boolean,
): Promise<readonly (readonly HighlightedToken[])[] | undefined> {
  const grammar = await grammarOf(language);
  if (!grammar) {
    return undefined;
  }

  const core = await load();
  if (!core.getLoadedLanguages().includes(grammar)) {
    const { bundledLanguages } = await import('shiki/langs');
    const loader = bundledLanguages[grammar as keyof typeof bundledLanguages];
    await core.loadLanguage(loader());
  }

  const theme = dark ? themes.dark : themes.light;
  return core
    .codeToTokensBase(code, { lang: grammar, theme })
    .map((line) => line.map((token) => ({ content: token.content, color: token.color })));
}
