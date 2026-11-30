# Parsing and chunking

**Level:** Beginner → Advanced · **Status:** Available — plain-text PDF, Word, Excel, CSV, text, Markdown, HTML, JSON and XML parsing with the General and One templates, and the chunk list (WP-3.7 to WP-3.9 and WP-3.13, release R1); the parser host, layout-aware PDF and OCR, the remaining formats, vision enhancement, alternative parsers, every other template, parent-child chunks, chunk editing and the chunk viewer (Phase 5, WP-5.1 to WP-5.12, R2). Custom ingestion pipelines on the canvas arrive with WP-6.13 (R3).

## In short

Before a document can be searched, Prism-RAG has to **read** it (parsing) and **cut it into passages** (chunking). Parsing turns a file — a PDF, a Word document, a spreadsheet, a web page, a recording — into an ordered list of headings, paragraphs, tables and figures, with their position on the page. Chunking then groups that content into passages of a useful size. You choose how a dataset does this by picking a **template** that suits its documents, and you can inspect and correct the result chunk by chunk.

## Key ideas

| Idea | What it means |
|---|---|
| **Parser** | The component that reads one file format. Parsers come from [plugins](../extending/README.md). |
| **Block** | One piece of parsed content: a heading, paragraph, list item, table, figure, formula, code, header or footer, a timed segment of a recording, or a spreadsheet row. Blocks keep their reading order and, for page formats, their page and bounding box. |
| **Layout analysis** | Using vision models to find the regions of a page (title, text, table, figure, caption, …) and their reading order, which matters for scans and multi-column pages. |
| **OCR** | Optical character recognition: reading text from an image or a scanned page. |
| **Chunk** | A passage built from blocks: the unit that is embedded, searched, cited and edited. |
| **Token** | The unit models count text in; chunk sizes are measured in tokens. |
| **Template** | A ready-made chunking strategy for one kind of document (General, Q&A, Table, Manual, Paper, Book, Laws, Presentation, Picture, One, Audio, Email). |
| **Parent-child chunks** | Small child chunks are searched; their larger parent is returned as context. |
| **Heading path** | The chain of headings above a chunk, such as `Part > Chapter > Section`. |

```mermaid
flowchart LR
    F[File] --> P[Parser<br/>blocks with positions]
    P --> V[Vision enhancement<br/>optional]
    V --> C[Chunker<br/>chosen by the template]
    C --> K[Chunks<br/>text, positions, heading path]
```

## Choosing a template

Pick the template from the dataset's **parsing mode**. A help panel beside the selector describes each template, its formats and an example (FR-CHUNK-011).

| Template | Use it for | How it chunks | Release |
|---|---|---|---|
| **General** | Anything; the default | Token chunker: split at delimiters, merge up to the chunk size | R1 |
| **One** | Short documents that should stay whole | The whole document as one chunk (warned and truncated for embedding if over the model's input limit) | R1 |
| **Q&A** | FAQs: two-column sheets or CSV, delimited text, Markdown or Word with questions as headings | One chunk per question–answer pair, `Question: … Answer: …`; the question is also indexed on its own | R2 |
| **Table** | Spreadsheets and CSV where each row is a record | One chunk per row, `column: value` pairs; per-column roles (below); enables SQL-style question answering | R2 |
| **Manual** | Manuals with a clear section hierarchy | Title chunker, Group mode, automatic level; tables and figures stay with their section | R2 |
| **Paper** | Scientific papers | Title, authors and abstract as one chunk; sections by heading; references as low-priority chunks | R2 |
| **Book** | Books | Contents pages removed; chapters and sections by heading, Group mode | R2 |
| **Laws** | Legislation, contracts, regulations | Part / chapter / section / article numbering kept; every chunk keeps its full path | R2 |
| **Presentation** | Slide decks, slide-like PDFs | One chunk per slide or page, with the slide's first picture | R2 |
| **Picture** | Images | One chunk per image, from OCR and/or a vision description | R2 |
| **Audio** | Recordings | Token chunker over the transcript; chunks keep start and end times | R2 |
| **Email** | EML and MSG mail | A chunk of the headers; the body by the token chunker; each attachment, as its own format's parser read it, by the token chunker under the subject | R2 |

*Built — WP-5.8 (R2):* every template has its built-in pipeline and its own chunker, and `GET /api/v1/catalog/templates` describes each one, with the formats it suits and an example. The dataset's chunk size, overlap and delimiters reach every template; `chunker.childDelimiters` adds child chunks (below) and `chunker.columnRoles` sets the Table template's column roles.

A dataset can instead use a published version of a **custom pipeline** built on the canvas (WP-6.13, R3); see [Agents and workflows](agents-and-workflows.md#ingestion-pipelines).

## Parsing

### Formats

| Format | Behaviour as designed | Release |
|---|---|---|
| PDF (plain text mode) | Fast text extraction with positions, paragraph and heading heuristics, the outline as headings; no OCR or layout models; at least 60 pages a minute on one worker | R1 |
| PDF (layout-aware, the designed default) | See [Layout-aware PDF](#layout-aware-pdf) | R2 |
| DOCX | Heading levels from styles, lists, tables as HTML with merged cells, images, footnotes; headers and footers removable; comments excluded by default | R1 |
| XLSX, CSV, TSV | Each sheet as a table, or one record per row; header detection; merged cells resolved; formulas as their cached values | R1 |
| XLS, DOC, PPT | Legacy Office, read in the parser host: DOC as paragraphs, tables and footnotes (heading levels are not read); XLS as XLSX is; PPT as one section per slide with its title, text and notes. A file the readers cannot read (Word 6, for example) goes to the [office converter](#the-office-converter) when one is configured; a file protected by a password is refused | R2 |
| PPTX | One section per slide, headed `Slide n: title`; the text of its shapes read by their places (top to bottom, then left to right), tables, pictures as images, and the notes unless `notes` is `false`. Rendering whole slides for a vision description is not built yet | R2 |
| HTML | Main content extracted; boilerplate (navigation, footer) removed when the option is on; headings, lists, tables, code and links kept as text; scripts and styles removed | R1 |
| Markdown, text | Structure kept (headings, code fences, tables); fenced code is never split mid-fence; character set detected | R1 |
| JSON, XML | Arrays of objects as rows; otherwise structured text | R1 |
| EPUB | Chapters in spine order through the HTML parser; the table of contents (EPUB 3 navigation or EPUB 2 NCX) becomes the outline | R2 |
| EML, MSG | The subject as a heading; from, to, cc and date as one paragraph; the HTML body (else the plain one); inline images as images; each attachment under its own heading, parsed by the first in-process parser of its format, up to three messages deep. An attachment whose parser runs in the parser host (a DOC, a layout-aware PDF) or that no parser reads is skipped with a warning | R2 |
| PNG, JPEG, TIFF, BMP, WEBP, GIF, SVG | OCR (on by default) and/or a vision description; at least one must be on | R2 |
| WAV, MP3, AAC, FLAC, OGG, M4A | Transcribed by a speech-to-text model, with timestamps when the model gives them | R2 |
| MP4, MOV | Audio transcribed; optional key frames described by a vision model (P2) | R4 |
| Source code | Common source-code extensions as text (P1) | R2 |

FR-PARSE-024 gives EPUB priority P0 (release R1), but the plan delivers the EPUB parser with the e-book parsers of WP-5.4 (R2).

Text formats are decoded with character-set detection, so a Windows-1252 file does not come out garbled; malformed input degrades gracefully with a warning (FR-PARSE-002).

### The office converter

A legacy file the readers cannot read can be converted to its OpenXML form by a converter sidecar (a headless office suite behind a small HTTP front) and then read as DOCX, XLSX or PPTX. Set `PrismRag:Plugins:Catalogue:parsing.office:ConverterEndpoint` to its address; `ConverterTimeout` bounds a conversion (two minutes by default). The sidecar takes a `POST` of the file as `multipart/form-data` (the part `file`) with the query `?to=docx` (or `xlsx`, `pptx`) and answers with the converted file. A document read this way carries the warning `parse.converted`.

### PDF options

| Option | Effect | Release |
|---|---|---|
| Mode | Plain text, layout-aware, vision model, or a remote service (when its plugin is configured) | R1 (plain) · R2 (others) |
| Page ranges | Several allowed, written like `1-5,8,10-`; blocks come only from those pages | R1 |
| Outline as headings | PDF bookmarks become headings | R1 |
| Multi-column recognition | On or off | R2 |
| Remove table of contents | Drops leading contents pages | R2 |
| Remove repeated headers and footers | Drops page headers, footers and text repeated at the same place on most pages | R2 |

### Layout-aware PDF

*Available from WP-5.2 and WP-5.3 (R2).* For complex layouts, scans, tables and figures. Per page: classify the page as digital or scanned, render it, detect layout regions, read text lines (OCR where there is no embedded text), recognise table structure into HTML tables, rebuild the reading order (columns found automatically when multi-column recognition is on), merge lines into paragraphs, and attach captions to figures and tables. Across pages: merge paragraphs and tables that continue on the next page, and remove headers, footers and contents pages when those options are on. Quality targets on the fixture set: reading-order accuracy ≥ 0.95 and table cell F1 ≥ 0.90 (FR-PARSE-010); they are met on the generated page set, and real pages are still to be labelled.

To use it, a deployment enables the plugin `layout.onnx` beside `parsing.pdf`, installs the model pack, and a dataset or document sets the PDF parser's settings:

```json
{ "mode": "layout", "dpi": 200, "multiColumn": true, "removeContents": true }
```

`dpi` is from 150 to 300. Without a layout analyser the mode is not offered, and the plain-text mode reads the file. The layout-aware parser runs in the parser host.

The models come as a **model pack**, installed with `prismrag admin models install [pack] --dir <models folder>` (or `--bundle <folder>` from an offline copy) and verified by checksum; `admin models list` and `admin models verify` report on them. The pack is replaceable without code changes, and lies in the folder `PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory` names. The default pack, `c-balanced`, is about 300 MB. See [Ingestion pipeline](../architecture/ingestion-pipeline.md) for the steps and thresholds.

**On the Standard Compose profile**, the `layout` profile does all of this: its one-off job installs the pack into the `models` volume before the worker starts, and the worker's parser host reads it from there (WP-5.14; see [Deployment profiles](../operate/deployment-profiles.md#run-the-standard-profile)). A dataset then asks for the layout-aware parser by name, `"parser": {"parserId": "pdf.layout"}`, or through a template that prefers it. On a machine of your own:

```powershell
prismrag admin models install c-balanced --dir ./models     # download and check every file
prismrag admin models verify c-balanced --dir ./models      # check them again later
$env:PrismRag__Plugins__Catalogue__layout.onnx__ModelsDirectory = "$PWD/models"
```

### Alternative parsers

*Built — WP-5.6 (R2).* A dataset names a parser of the catalogue in its parser settings (`"parser": {"parserId": "vision.pdf"}`) to read its files with it instead of the one each format selects (FR-PARSE-013); a format the parser does not read keeps its own.

| Parser | Plugin | Settings (`PrismRag:Plugins:Catalogue:{plugin}`) | Reads |
|---|---|---|---|
| `vision.pdf` | `parsing.vision` | Dataset settings `model`, `prompt`, `dpi` (150), `concurrency` (2) | Each PDF page, rendered in the parser host, transcribed as Markdown by the vision model (the workspace's default vision model unless `model` names one); a page the model refuses is skipped with the warning `parse.page-skipped` |
| `document-intelligence.layout` | `parsing.document-intelligence` | `Endpoint`, `ApiKey`, `Model` (`prebuilt-layout`), `ApiVersion`, `Timeout` | The cloud document-analysis service: paragraphs by role, tables with spans, figure captions, positions in points |
| `docling.remote` | `parsing.docling` | `Endpoint`, `Protocol` (`docling-serve`, or `prismrag` for the remote parser protocol), `ApiKey`, `Formats`, `Timeout` | A parsing service over HTTP: docling-serve's Markdown, or the common model as the remote parser protocol returns it |
| `markitdown.reader` | `parsing.markitdown` | `ExecutablePath` or `McpEndpoint`, `Formats`, `ExtractImages` | The MarkItDown reader of `Microsoft.Extensions.DataIngestion` (a preview library, so the plugin is not compiled into the hosts: a deployment adds it to the dynamic plugin folder) |

The **remote parser protocol**: `POST {endpoint}/parse` with the file (part `file`) and its options as JSON (part `options`) answers `{"jobId": "…"}`; `GET {endpoint}/jobs/{id}` answers `{"status": "queued" | "running" | "succeeded" | "failed", "error": "…", "result": {…}}`, the result being the parsed document as the common model's JSON.

`GET /api/v1/catalog/parsers` lists every parser with its formats, settings schema and whether it can be used now, and why not: a service not configured, no parser host process, or no default model of the kind it needs (FR-PARSE-014). The selection passes over a parser that is unavailable.

### Vision enhancement and images

*Built — WP-5.5 (R2).*

- **Vision enhancement**: with the dataset's parser setting `vision` (`{"enabled": true, "model": "…", "prompt": "…", "tables": false}`), a vision model describes each figure and, with `tables`, each table; the description is attached to the block and joins the chunk's text for retrieval (FR-PARSE-030). Without `model`, the workspace's default vision model is used; without `prompt`, the platform's. Descriptions are cached by image, prompt and model, so a re-parse asks nothing; a model that fails leaves the block as it was, with the warning `parse.vision-failed`.
- **Images**: the images a parser extracts are stored under the document and referenced from their blocks and chunks; a figure chunk carries `imageId`, served at `GET …/datasets/{dataset}/documents/{document}/images/{imageId}` with cache headers (FR-PARSE-031). An embed token reads the images of the datasets of its assistant at `GET /api/v1/public/documents/{document}/images/{imageId}`.
- **Limits** (FR-ING-013, `PrismRag:Ingestion:Images`): at most 1,024 images a run (`MaximumImages`), 32 MiB an image (`MaximumImageBytes`) and 1 GiB in all (`MaximumRunBytes`). The excess is skipped, its figures kept as their captions and text, with one warning `parse.images-skipped` giving the counts.
- **Thumbnails**: a document's thumbnail (the first page of a PDF, or the image itself, at most 256 pixels on its longest side) is made at upload, before parsing ends, and served at `GET …/documents/{document}/thumbnail`; other formats show a placeholder naming their type (FR-PARSE-032). Rendering whole slides is not built yet.
- **Image files** are one figure each: their text is recognised by the layout analyser (`ocr`, on by default) and the figure described by vision enhancement when it is on; at least one of the two must be. **Audio** is transcribed by the speech-to-text model (`speechModel`, or the workspace's default), each timed part a segment with its start and end; a long WAV is cut at its quietest moment before each ten minutes.

### Crash isolation

Heavy native parsing (PDF rendering, layout models, legacy Office) runs in a supervised child process, the **parser host**. A crash or runaway memory fails only that document, and the worker keeps running (FR-PARSE-040, WP-5.1, R2). A document that crashes the parser twice fails permanently.

## Chunking

### The token chunker (General template)

*Designed — WP-3.9 (R1).*

1. Walk the blocks in order. Tables, figures, formulas and code are kept whole; other text can be split.
2. Split text at the **delimiters**, in order. Each delimiter stays with the piece before it.
3. Merge pieces into a chunk while it stays within the **chunk size**; then start the next chunk.
4. With **overlap**, each chunk starts with the tail of the previous one.
5. A table or figure becomes its own chunk. With a **context window**, nearby text is added to what is searched, not to what is shown.
6. A single piece larger than the chunk size stays one chunk; if it is also over the embedding model's input limit it is split at sentences, then at tokens, with a warning.

| Setting | Default | Range | Notes |
|---|---|---|---|
| Recommended chunk size | 512 tokens | 64–8,192 | A target: an indivisible piece may exceed it (FR-CHUNK-001) |
| Overlap | 0 % | 0–50 % | Of the chunk size; whole trailing pieces, at least one when above 0 (FR-CHUNK-002) |
| Delimiters | Newline, plus sentence-ending punctuation for Latin and CJK scripts | Ordered, editable list | Custom strings allowed; a multi-character delimiter is written between back-quotes, such as `` `##` `` (FR-CHUNK-003) |
| Table context window | 0 tokens | — | Tokens of text before and after a table added to its indexed text (FR-CHUNK-004, R2) |
| Image context window | 0 tokens | — | The same for figures (FR-CHUNK-004, R2) |

Token counts use the embedding model's tokenizer when known, otherwise the fallback (see [Model providers](model-providers.md#token-counting)).

### The title chunker (Manual, Paper, Book, Laws)

*Built — WP-5.7 (R2), the chunker `title` of a custom pipeline's chunker node; the Manual, Paper, Book and Laws templates that use it, WP-5.8.* It builds a tree of sections from headings — the parser's headings, or headings found by **rule sets** of regular expressions for levels H1 to H5 (built-in sets `markdown`, `decimal`, `roman` and `structure`, the last for "Part / Chapter / Section / Article" in English, German, French, Spanish, Italian and Chinese, plus your own under `customRuleSets`, one to five expressions each). With several rule sets, the one with the most matches is chosen per document, provided it has at least `minimumMatches` (3); `forceRules` applies them even when the parser found headings (FR-CHUNK-008).

| Mode | Behaviour | Options |
|---|---|---|
| **Hierarchy** (FR-CHUNK-006) | Each section at the chosen level becomes a chunk (split further if over the token limit, the path starting every part); its text starts with the full heading path joined by ` > ` | `level` (2), `chunkSize`, `separateParentContent`, `globalContext` and `globalContextTokens` (256) |
| **Group** (FR-CHUNK-007) | Sections at the chosen or automatic level are emitted in order, and adjacent small sections under the same parent are merged up to the token limit; the path is recorded but not prefixed | `level` (or `auto`: the coarsest level whose median section fits the limit), `chunkSize` |

### Parent-child chunks

*Built — WP-5.7 (R2), the setting `childDelimiters` of the token and title chunkers, and a dataset's `chunker.childDelimiters` (WP-5.8); the parent returned for its children with WP-5.10.* An optional second split of each chunk into smaller **children** by a child delimiter. Children are embedded and matched; the parent is kept for display, not searched itself, and is returned as context, once, however many of its children matched (FR-CHUNK-005, FR-RET-014). Use it when you want precise matching but fuller context in answers.

### Table template column roles

*Built — WP-5.8 (R2).* For each column, named in the dataset's `chunker.columnRoles` (FR-CHUNK-010):

| Role | The column's value is |
|---|---|
| *Indexing* | In the chunk text, searchable |
| *Metadata* | Only a filter field, absent from the chunk text |
| *Both* | Both |
| *Auto* (default) | Both, for every column |

Column types are inferred per document (whole numbers, decimals, dates, true or false, otherwise text: the first type every value of the column reads as), so that filters and [SQL question answering](retrieval-and-search.md#structured-and-web-retrieval) can compare numbers and dates. Every row, all its columns typed, is also kept in the dataset's relational projection, for SQL question answering (WP-7.10). A sheet or CSV gives its rows; a document of tables gives the rows below each table's header row.

## Inspecting and editing chunks

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| **Chunk list** | A document's chunks in reading order, with search, paging and an availability filter (FR-CHK-001) | WP-3.13 (R1) |
| **Chunk viewer** | The original (PDF pages, or the parsed text with the chosen chunk marked for formats without positions) beside the chunk list; selecting a chunk scrolls to and highlights its source region, and clicking a region selects its chunk (FR-CHK-002); a long PDF opens at once, its pages drawn as they come into view | Available (WP-5.12, R2) |
| **Edit** | Change a chunk's text, keywords, questions and tags; the chunk is re-embedded and re-indexed, searchable within 5 seconds (FR-CHK-003): `PATCH …/chunks/{chunkId}` | Available (WP-5.11, WP-5.12, R2) |
| **Add, delete** | Add a chunk by hand, after the last or at the place given; delete singly or in bulk (FR-CHK-004): `POST …/chunks`, `DELETE …/chunks/{chunkId}`, `POST …/chunks:batch` with `delete`, which reports each chunk it could not delete | Available (WP-5.11, WP-5.12, R2) |
| **Enable, disable** | Singly or in bulk; a disabled chunk is excluded from retrieval and listed with `?available=false` (FR-CHK-005) | Available (WP-5.11, WP-5.12, R2) |
| **Manual edits and re-parse** | Edits survive until the next re-parse, and an index rebuild applies them again; `GET …/edits` counts them, for the warning before re-parsing a document with manual edits (FR-CHK-006) | Available (WP-5.11, WP-5.12, R2) |
| **Parsed view** | The blocks before chunking, with kind and position, for debugging a parse (FR-CHK-007): `GET …/parsed` | Available (WP-5.11, WP-5.12, R2) |

A typical repair, from journey J2: a scanned two-column report retrieves badly; the parsed view shows garbled reading order; switch the dataset's PDF mode to layout-aware with multi-column recognition and header removal, and re-parse. Search keeps returning the old version until the new one is ready.

## Reference

### What every chunk records

Text; source document; order; page numbers and bounding boxes (when available); heading path; the kinds of block it contains; token count; image reference; and its parent, when it is a child (FR-CHUNK-020). Chunk kinds: `Text`, `Table`, `Figure`, `Child`, `QuestionAnswer`, `Record`, `Slide`, `Whole`. A chunk has a shown **text** and, where it differs, an **indexed text** (with heading path, context window or global context) that is what gets embedded and searched.

### Deterministic ids

A chunk's id is computed from the document id, its kind, its position and a hash of its text, so re-parsing unchanged content with unchanged settings yields identical ids (FR-CHUNK-021).

### Block kinds of the parsed document

`heading`, `paragraph`, `listItem`, `table`, `figure`, `formula`, `code`, `headerFooter`, `mediaSegment`, `record`. Positions are a page index and a bounding box in page points; flow formats such as DOCX have order only. The parsed document is versioned JSON (`schemaVersion` 1).

### Parser selection

For each file, the first rule that applies: an explicit parser in the document override or the dataset's parser settings for that format; the template's preferred parser; the default parser for the media type, detected from the content rather than trusted from the extension.

### Designed routes

`GET /catalog/parsers` (parsers and their availability, WP-3.7 and WP-5.6), `GET /catalog/templates` (template descriptions, WP-5.8), `GET /datasets/{id}/documents/{docId}/chunks` (WP-3.13), `PATCH`/`DELETE …/chunks/{id}`, `POST …/chunks`, `POST …/chunks:batch`, `GET …/documents/{id}/parsed` (WP-5.11).

## Related

- [Datasets and documents](datasets-and-documents.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Retrieval and search](retrieval-and-search.md) · [Ingestion pipeline](../architecture/ingestion-pipeline.md) · [Port reference](../extending/port-reference.md)
- Requirements: [FR-PARSE](../../../product/02-functional-requirements.md#6-parsing-fr-parse), [FR-CHUNK](../../../product/02-functional-requirements.md#7-chunking-fr-chunk), [FR-CHK](../../../product/02-functional-requirements.md#10-chunk-management-fr-chk)
- Design: [parsing](../../../design/05-ingestion-and-document-intelligence.md#6-pdf-parsing), [other parsers](../../../design/05-ingestion-and-document-intelligence.md#7-other-parsers), [chunking](../../../design/05-ingestion-and-document-intelligence.md#8-chunking)
- Work packages: WP-3.7 to 3.9 in [Phase 3](../../../implementation/04-phase-3-knowledge-and-ingestion.md); WP-5.1 to 5.12 in [Phase 5](../../../implementation/06-phase-5-document-intelligence.md)
