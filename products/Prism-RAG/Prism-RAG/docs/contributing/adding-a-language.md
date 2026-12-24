# Adding a language

**Level:** Intermediate · **Status:** Available now — the localisation framework of the web client and the server (WP-9.11, release R3)

## In short

Every text a person reads comes from a resource file: the web client's, one JSON file per feature and language, and the server's, for the titles of errors and the emails it sends. Adding a language means translating those files, registering the language in two lists, and running the checks that prove nothing is missing. English is the source language; a text missing in another language falls back to English, but the checks do not let a missing one through.

## Where the texts are

| Texts | Files | Loaded |
|---|---|---|
| Web client, per feature | `src/Web/prismrag-web/src/i18n/locales/<language>/<feature>.json` (`common`, `auth`, `settings`, `models`, `datasets`, `chat`, `files`, `canvas`, `agents`, `admin`) | English for the shell is bundled; every other file is its own script, fetched the first time its language and feature are shown |
| Titles of problem documents | `src/BuildingBlocks/PrismRag.Infrastructure/Localization/problems.<language>.json` | Embedded; chosen by the request's `Accept-Language` |
| Emails | `src/Modules/Identity/PrismRag.Identity/Localization/emails.<language>.json` | Embedded; the language of the request, or of the account for a warning to an existing account |

The web client sends the language it shows as `Accept-Language`, so a person reading German gets German error titles and German emails.

## Steps

1. **Copy the English files** of the three places above to the new language's code (for example `pt`), and translate the values. Keep every key, every `{{placeholder}}` of the web files and every `{placeholder}` of the server files. Do not translate product and protocol names (Prism-RAG, API, MCP, JSON, OAuth) or anything that looks like code.
2. **Plural forms.** A key that English has as `name_one` and `name_other` needs every plural category of the new language, as `Intl.PluralRules` gives them: German has `one` and `other`; French and Spanish `one`, `many` and `other`; Arabic `zero`, `one`, `two`, `few`, `many` and `other`. A form for zero, one or two may say the number in words instead of `{{count}}`.
3. **Register the language** in `src/Web/prismrag-web/src/i18n/languages.ts` (`languages`, and a locale in `profileLocales` for the profile's choice) and in `PlatformLanguages.Supported` in `src/BuildingBlocks/PrismRag.Infrastructure/Localization/Localization.cs`. A right-to-left language also goes into the `rightToLeft` set of `languages.ts`.
4. **Built-in names.** The names and descriptions of the built-in node types (`canvas.json`, `nodeTypes`), agent templates (`agents.json`, `templateCatalogue`) and chunking templates (`datasets.json`, `templateHelp`) are in the client's files; they are translated with the rest.
5. **Run the checks**: `npx vitest run src/i18n` in `src/Web/prismrag-web` (`LocalizationCompletenessTests`: every key in every language, none unused, placeholders and plural forms), the .NET unit tests `EmailTemplateTests` and `ProblemDetailsTests`, and the browser checks of `./build.ps1 test-ui`. A right-to-left language also needs its own `RtlLayoutTests` snapshots.
6. **Record the review.** Say in the commit, and in [Accessibility and languages](../reference/accessibility.md), whether a native speaker has reviewed the texts.

## Writing code that stays translatable

- Put every text a person reads or hears in a resource file and use `t()`. ESLint fails on text written in a component (`localisation/no-hard-coded-text`), including `aria-label`, `title`, `placeholder` and the `label` and `hint` of a field.
- Never join a translated text to another text with `+` or in a template literal (`localisation/no-concatenated-text`): put the whole sentence in the resource file with a placeholder for the value. Word order differs between languages.
- Format dates, times, numbers and sizes with `useFormat()` or `currentFormat()` from `src/i18n/format.ts`, which use `Intl` with the user's language, region and time zone; `toLocaleString` and its siblings are refused (`localisation/no-locale-default-format`).
- Mark what is the user's own data — a name, a configuration value, an id — with `translate="no"` when it sits beside text, so that neither a browser's translator nor the pseudo-localisation check treats it as text.
- Use CSS logical properties (`insetInlineStart`, `paddingInlineEnd`) for anything that must follow the reading direction; the design system's own styles flip by themselves.

## The pseudo-language

The pseudo-language `en-XA` is English with every string bracketed and lengthened, `⟦Weelcoomee, Omar⟧`, made from the English files as the client loads; it needs no file. Choose it in a browser by setting `localStorage['prismrag.language'] = 'en-XA'` and reloading: it wins over the profile's language while it is set. Text outside the brackets was not taken from a resource file; two bracketed pieces side by side in one sentence were joined in code. `PseudoLocalizationTests` does this on the top 20 screens.

## Related

- [Accessibility and languages](../reference/accessibility.md) · [Coding conventions](coding-conventions.md) · [Building and testing](building-and-testing.md)
- [Design 08, section 7](../../../design/08-frontend-design.md#7-theming-localisation-accessibility) · WP-9.11 in [implementation 10](../../../implementation/10-phase-9-general-availability.md)
