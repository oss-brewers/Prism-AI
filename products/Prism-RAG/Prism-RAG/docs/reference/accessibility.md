# Accessibility and languages

**Level:** Beginner → Intermediate · **Status:** Available now — problem titles in five languages, and content in any language, with a dedicated analyser for Chinese, Japanese and Korean; the German, French, Spanish and Arabic titles await review by native speakers

## In short

Prism-RAG is a backend: it has an API, an MCP server and clients, and no screen. The accessibility of what people see — keyboard use, contrast, screen readers, right-to-left layout — is the concern of the application that shows Prism-RAG's results, in the suite Prism AI Studio. What Prism-RAG itself does about language is two things: the texts it writes for a person, the titles of its error documents, are in the language the caller asks for; and the content it indexes and answers from may be in any language, with tokenisation, search and answers that respect it.

The web client the platform once had, with its accessibility audit and its translations, is Prism AI Studio's now.

## Error texts in the caller's language

Every error is a problem document (RFC 9457) with a stable `code`, `retryable`, a `title` and a `traceId`. The title is in the language of the request's `Accept-Language` header: the first language, by quality, of English (`en`), German (`de`), French (`fr`), Spanish (`es`) and Arabic (`ar`), and English when none of them is asked for. The code is the same in every language, so a client decides by it and may show its own text. The `detail` names what was wrong for a person and may be in English.

| Language | Titles | Review |
|---|---|---|
| English | The source | — |
| German, French, Spanish, Arabic | Every key of English | Awaiting a native speaker |

[Adding a language](../contributing/adding-a-language.md) says how the texts are kept and how to add one.

## Content in many languages

| What | How |
|---|---|
| A dataset's language | `language` on the dataset, `en` by default: the primary language of its documents. The lexical index uses a record's language to choose its text-search configuration (PostgreSQL's, for the languages it has one for) or, where it has none, an analyser that serves the language |
| Tokenisation | `analysis.standard` serves every language; `analysis.cjk`, once enabled, serves Chinese, Japanese and Korean, which have no spaces between words |
| Searching across languages | The retrieval setting `crossLanguages` translates the question into the languages given and searches in each, so that a question in English finds passages in German |
| Answers | The model answers in the language its instructions and the question ask for; the template's `answer.instructions` may fix it |
| Text recognition | The layout and OCR models of the model pack read the scripts their models were trained on |

## For the applications that show Prism-RAG's results

- **Citations carry positions**, so that an application can highlight the cited passage on the page of the original document, and show the source to a person who wants to check it.
- **Streams** of answers are server-sent events with the text in pieces and the citations at the end; an application announcing a streamed answer to a screen reader can wait for `answer.completed` or `answer.revised`.
- **Names and content are returned as stored**: Prism-RAG never translates a dataset's name or a document's text.

## Related

- [Adding a language](../contributing/adding-a-language.md)
- [Retrieval and search](../guide/retrieval-and-search.md), [Answers and citations](../guide/answers-and-citations.md)
- [L10 — API contracts](../../../design/low-level-design/L10-api-contracts.md), section 7
