# Adding a language

**Level:** Intermediate · **Status:** Available now — the titles of problem documents in five languages; the German, French, Spanish and Arabic texts await review by native speakers

## In short

Prism-RAG has no screens, so the only texts it shows a person are the titles of its problem documents, the errors of the API. They come from one resource file per language and are chosen by the request's `Accept-Language` header. Adding a language means translating that file, registering the language in one list, and running the test that proves nothing is missing. English is the source language; a text missing in another language falls back to English, but the test does not let a missing one through. The stable `code` of a problem never changes with the language: a client decides by the code.

The screens Prism-RAG had, with their translations, are Prism AI Studio's now.

## Where the texts are

| Texts | Files | Loaded |
|---|---|---|
| Titles of problem documents | [`src/BuildingBlocks/PrismRag.Infrastructure/Localization/problems.<language>.json`](../../src/BuildingBlocks/PrismRag.Infrastructure/Localization) | Embedded; chosen by the request's `Accept-Language` |

The languages are `en`, `de`, `fr`, `es` and `ar` (`PlatformLanguages.Supported` in [`Localization.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Localization/Localization.cs)). `UsePrismRagLanguage`, the first step of the request pipeline, sets the request's user-interface culture to the first language of the header, by quality, that Prism-RAG speaks, and to English otherwise; the formats of values the server writes do not change with it.

## Steps

1. **Copy `problems.en.json`** to the new language's two-letter code (for example `problems.pt.json`) and translate the values. Keep every key. Do not translate product and protocol names (Prism-RAG, API, MCP, JSON) or anything that looks like code.
2. **Nothing to embed by hand**: `PrismRag.Infrastructure.csproj` embeds every `Localization/*.json`.
3. **Register the language** in `PlatformLanguages.Supported`.
4. **Run the test**: `ProblemDetailsTests` in `PrismRag.Api.Tests` checks that every supported language has every key of English, that every kind of error has a translated title, and that `Accept-Language` chooses as described (`./build.ps1 test-unit -Project PrismRag.Api.Tests`).
5. **Record the review.** Say in the commit, and in [Accessibility and languages](../reference/accessibility.md), whether a native speaker has reviewed the texts.

## Writing code that stays translatable

- A problem's title is chosen by the error's kind, from the resource file; its `detail` is for a person and may name what was wrong, and its `code` is stable and the same in every language.
- Never build a title by joining texts: add a key to every file.
- A text that is the user's own data — a dataset's name, a document's text — is never translated; it is returned as it was stored.

## Related

- [Accessibility and languages](../reference/accessibility.md) · [Coding conventions](coding-conventions.md) · [Building and testing](building-and-testing.md)
- [L10 — API contracts](../../../design/low-level-design/L10-api-contracts.md), section 7
