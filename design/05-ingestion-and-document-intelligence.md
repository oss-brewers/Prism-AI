# 05 — Ingestion and Document Intelligence

How a file becomes searchable knowledge: the run model, pipeline execution, parsing (including layout analysis), chunking, enrichment, embedding, indexing, knowledge compilation and connector synchronisation.

## 1. Stages at a glance

```mermaid
flowchart LR
    SRC[Source file\nblob handle] --> P[Parse]
    P -->|ParsedDocument handle| C[Chunk]
    C -->|ChunkSet handle| E[Enrich\noptional]
    E --> K[Compile\noptional, document level]
    K --> M[Embed]
    M --> I[Index\nnew generation]
    I --> A[Activate\natomic switch]
    A --> G[Retire old generation]
    A -.event.-> DS[Dataset-level compilation\nbackground]
```

| Stage | Input → output | Idempotency key | Result location |
|---|---|---|---|
| Parse | blob → `ParsedDocument` | blob hash + parser id and version + options hash | `…/doc/{document}/stage/parse/{key}/parsed.json`; images where the parser put them |
| Chunk | `ParsedDocument` → chunks | parsed hash + chunker id and version + options hash | `…/doc/{document}/stage/chunk/{key}/chunks.jsonl` |
| Enrich | chunks → chunks with fields | per chunk: content hash + enricher + prompt hash + model | Same file, rewritten; per-item cache |
| Compile (document) | chunks → artifacts, extra chunks | chunks hash + template hash + model | `artifacts` rows, extra records |
| Embed | chunks → vectors | per text: model key + text hash | `embedding_cache` |
| Index | chunks + vectors → records | record id (deterministic) | Search index, generation *n* |
| Activate / Retire | switch generation | (document, generation) | `documents` row |

Because each stage is keyed by its inputs and stores its result durably, a retry or a resumed run skips completed stages, and re-parsing unchanged content with unchanged settings does no model work (FR-ING-012).

## 2. Run model

### 2.1 Triggers

| Trigger | Starts a run for |
|---|---|
| Upload with auto-parse; manual *Parse*; *Apply configuration to documents* | Selected documents |
| Connector sync | New and changed source items |
| Chunk-affecting configuration change + reapply | Affected documents |
| `prismrag admin search rebuild` | All documents, Embed and Index stages only |

`IIngestionService.StartAsync(dataset, documentIds, trigger)` creates one `ingestion_runs` row per document (rejecting documents that already have a non-terminal run with `document.run_in_progress`) and enqueues one job per run — the rows and the jobs through the outbox in one transaction — then sets the documents `Queued`. The Ingestion module reads documents and mirrors their state through `IDocumentLifecycle` of the Knowledge contracts, since Knowledge cannot depend on Ingestion. An upload with automatic parsing starts its runs from the `DocumentsUploaded` event; deleting documents cancels theirs.

### 2.2 State machine

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running: worker leases job
    Running --> Running: stage completes → next stage
    Running --> Succeeded: generation activated
    Running --> Failed: stage failed after retries
    Running --> Cancelled: cancel requested
    Queued --> Cancelled: cancel requested
    Failed --> Queued: retry (resumes at failed stage)
    Running --> Queued: worker lost, lease expired
    Succeeded --> [*]
    Cancelled --> [*]
```

The document's `status` mirrors its latest run. A failed or cancelled run leaves the previous active generation untouched and searchable (FR-ING-004).

### 2.3 Worker execution

`IngestionWorker` (role `ingestion`) leases jobs from queue `ingestion` with a fair-share key of the workspace, up to `Concurrency:ingestion` at a time. For each job it:

1. Opens the workspace scope from the job envelope and restores the trace context.
2. Loads the run, document, dataset and the effective configuration (dataset parsing mode merged with document overrides); computes `config_hash`.
3. Resolves the pipeline: a built-in pipeline parameterised by the configuration, or the pinned `pipeline_versions` row.
4. Runs it through `IWorkflowRunService` in this process, which compiles it (document 04, sections 5 and 6.2); the workflow run id is stored on the ingestion run. A run whose previous worker was lost follows its workflow run to its end, which the workflow host carries on from its last checkpoint, rather than starting another.
5. Projects workflow events to stage rows, progress, counters and `ingestion_messages`; pushes progress to subscribers.
6. Renews the job lease on a timer; on cancellation request stops the workflow. A cancel stops the workflow run at once through the run service, and the worker also looks at the run's flag every 5 seconds (`PrismRag:Ingestion:Cancellation:CheckInterval`).
7. Completes the job, or gives it back to the retry policy when a node failed for a reason that may pass (`node.transient`, from a `TransientPortException`) and attempts remain; any other failure fails the run, with its stage and message, and completes the job.

**Progress.** Every change of a run takes a new `version` and is published as `ingestion.progress` on the event bus; each API host relays the events of every host to the streams open on it. `GET /datasets/{id}/events` is a server-sent event stream: on connecting it sends the dataset's runs that changed after `Last-Event-ID`, then each change as it happens, with the version as the event id, and a comment every 15 seconds when quiet. The log keeps messages for 30 days unless a workspace sets `ingestion.log_retention_days`.

### 2.4 Concurrency and fairness

| Control | Default | Scope |
|---|---|---|
| Parallel ingestion runs | 1 per worker process | `Concurrency:ingestion` |
| Parallel pages in layout analysis | 2 per worker process | Shared by all runs in the process |
| Inference threads | CPU budget ÷ parallel pages | Parser host |
| Embedding concurrency | Bounded by the model instance's rate limit | Model gateway |
| Enrichment concurrency | 4 batches per run, bounded by the rate limit | Run |
| Fairness | Round-robin across workspaces with ready jobs | Queue lease query |

## 3. Pipelines as workflows

A pipeline is a canvas document of kind `pipeline` (document 04, section 4) compiled to a framework workflow. The nodes activate one another as any canvas does; what the stages hand one another carries handles, never content, and is kept in the workflow state (`run/handoff`), so that every checkpoint holds it. The pipeline nodes are part of the Ingestion module (`PrismRag.Ingestion.Pipeline`), since they select parsers through the infrastructure, derive from `NodeExecutor` in `PrismRag.AI` and call the Knowledge contracts, none of which a plugin may reference.

```csharp
internal sealed record StageHandoff
{
    public required DocumentId Document { get; init; }
    public required int Generation { get; init; }
    public required string ConfigHash { get; init; }
    public required string Source { get; init; }               // blob key of the content; with file name, media type, size and SHA-256
    public string? Parsed { get; init; }                       // blob key of the parsed document's stage result
    public string? ParsedHash { get; init; }
    public string? Chunks { get; init; }                       // blob key of the chunks' stage result
    public string? ChunksHash { get; init; }
    public StageCounters Counters { get; init; } = new();      // pages, blocks, chunks, tokens
    public IReadOnlyList<StageWarning> Warnings { get; init; } = [];
}
```

| Pipeline node | Executor | Plugin port used |
|---|---|---|
| Begin | Loads the source blob reference; creates the target generation (`building`) | — |
| Parser | Selects a parser by format and options; runs it in the declared isolation mode | `IDocumentParser`, `ILayoutAnalyzer` |
| Token chunker / Title chunker (or a template chunker) | Reads the parsed document, streams chunks to the chunk file | `IChunker` |
| Transformer | Runs enabled enrichers over chunk batches | `IChunkEnricher` |
| Compiler | Runs document-scope compilers; enqueues dataset-scope work | `IKnowledgeCompiler` |
| Indexer | Embeds, upserts the new generation, activates it, retires the old one | `IEmbeddingGenerator`, `ISearchIndex` |

**Built-in pipelines.** One per template (`general`, `qa`, `manual`, `table`, `paper`, `book`, `laws`, `presentation`, `picture`, `one`, `audio`, `email`), stored as embedded canvas documents whose node configuration is filled from the dataset's parsing settings by `BuiltInPipelineResolver`. They are read-only and versioned with the product. `general` and `one` arrive first (WP-3.11); each of the others arrives with its chunker. A pipeline run's definition is named by its ingestion run (`ingestion:{runId}`), so that any replica resolves it again from the database.

**Custom pipelines.** A workspace builds its own pipelines on the canvas (`IngestionPipeline`, table `pipelines`), and publishes them as immutable numbered versions (`pipeline_versions`). A dataset's parsing mode pins a version by its id (FR-DS-006): the Knowledge module asks `IPipelineVersionDirectory`, which the Ingestion module implements, whether the caller may select it, and its runs name the pipeline `pipeline:{versionId}`. The version's nodes keep the settings they were published with; a node without settings takes the dataset's, as a built-in pipeline's node does.

**Test runs.** A test run executes the same workflow on a sample file, its canvas kept in memory for an hour under `pipeline-test:{hash}`: Begin is given the sample instead of a document, under a document id no dataset has, and the `Indexer` is a sink that leaves the hand-off in a temporary blob instead of writing records. The stages' outputs (the parsed blocks, the chunks, the enrichment) are read back from the stage results the run made and returned to the caller, and the sample, the stage results and the hand-off are removed when the run ends; nothing touches the dataset (FR-ING-031).

## 4. The parsed document model

```csharp
public sealed record ParsedDocument
{
    public required DocumentInfo Info { get; init; }           // title, author, language, page count, source format, parser id + version
    public required IReadOnlyList<Block> Blocks { get; init; } // reading order
    public IReadOnlyList<OutlineEntry> Outline { get; init; } = [];
    public IReadOnlyList<ImageAsset> Images { get; init; } = [];
    public IReadOnlyList<StageWarning> Warnings { get; init; } = [];
}

public abstract record Block
{
    public required int Order { get; init; }
    public Position? Position { get; init; }                   // page index + bounding box in page points; null for flow formats
    public string? Language { get; init; }
}

public sealed record HeadingBlock(int Level, string Text) : Block;
public sealed record ParagraphBlock(string Text) : Block;
public sealed record ListItemBlock(int Depth, bool Ordered, string Text) : Block;
public sealed record TableBlock(string Html, IReadOnlyList<TableCell> Cells, string? Caption) : Block;
public sealed record FigureBlock(string ImageId, string? Caption, string? Description, string? OcrText) : Block;
public sealed record FormulaBlock(string Latex, string? Text) : Block;
public sealed record CodeBlock(string CodeLanguage, string Text) : Block;         // the programming language; Language on the base is the natural one
public sealed record HeaderFooterBlock(bool IsHeader, string Text) : Block;      // dropped by default; kept when removal is off
public sealed record MediaSegmentBlock(TimeSpan Start, TimeSpan End, string? Speaker, string Text) : Block;
public sealed record RecordBlock(IReadOnlyDictionary<string, string?> Fields, int RowIndex) : Block;   // one spreadsheet or JSON row
```

The model is serialised as JSON with a `schemaVersion` and a type discriminator; it is what every parser returns, what chunkers consume, and what the parsed view shows. `ParsedDocumentSerializer` is the one place that writes and reads that form: `schemaVersion` (currently 1) is the first property, each block carries a `type` (`heading`, `paragraph`, `listItem`, `table`, `figure`, `formula`, `code`, `headerFooter`, `mediaSegment`, `record`), and reading fails with a message that names the cause when a block has an unknown or missing type or the document has a schema version this host does not read. The JSON metadata is generated at build time, so the contract assembly stays usable from a trimmed host.

## 5. Parser selection and isolation

### 5.1 Selection

For a file, the parser stage picks the first applicable rule:

1. An explicit parser id in the document override or dataset parser configuration for that format.
2. The template's preferred parser for the format.
3. The default parser registered for the media type (sniffed from content, not trusted from the extension).

`GET /catalog/parsers` returns each parser's descriptor and availability so that the UI offers only usable options (FR-PARSE-014).

### 5.2 Isolation modes

| Mode | Used by | Mechanism |
|---|---|---|
| `InProcess` | Pure managed parsers: text, Markdown, HTML, JSON, CSV, OpenXML, email, EPUB | Direct call with time limit |
| `ParserHost` | PDF rendering, ONNX layout analysis, legacy Office through native or heavy libraries | Supervised child process (below) |
| `Remote` | Document-intelligence services, vision-model parsing | HTTP through the resilience pipeline |

### 5.3 Parser host

`PrismRag.ParserHost` is a console host that compiles in the parsing plugins and loads the ones the worker names. It is installed next to every host that can have the ingestion role. The worker keeps a pool of processes (`PrismRag:ParserHost:PoolSize`, default 2) and runs every parser whose descriptor asks for `ParserHost` isolation through it; any other parser runs in the worker.

| Aspect | Design |
|---|---|
| Protocol | JSON messages over the child's standard input and output, each preceded by its length as a four-byte big-endian integer, at most 4 MiB. The child first announces itself with `ready`, carrying the protocol version, which the worker checks. Requests: `parse`, `analyze-page`, `thumbnail` (a document's thumbnail by a renderer that asks for isolation), `render-pages` (pages as images for a parser in the worker, WP-5.6), `ping`, `cancel` (of the running operation) and `shutdown`. Replies: `progress`, `result`, `error` (transient, permanent or cancelled). One operation runs at a time; `ping` and `cancel` are answered while it runs. Standard output carries the protocol alone: what a library writes to the console goes to standard error, which is captured as diagnostics and logged. |
| Data exchange | The worker copies the source to a private temporary directory (readable by its user alone) and passes paths. Results are written to the same directory: the parsed document, and every blob the parser stores, because the child's blob store writes to files there and names them in the result. The worker uploads them under the same keys, refusing a key outside the document. No large payload crosses the pipe. |
| Settings | The child is given only what it needs: its limits, the plugins to load (those of the isolated parsers and the layout analysers, with the plugins they require) and their settings, the dynamic plugin folder and allow-list, and the log levels. The platform's settings and connection strings in the worker's environment are withheld; the child reaches no database or store. |
| Limits | Per-request time limit; process memory limit (runtime hard heap limit plus a resident-set watchdog); maximum pages and pixels per page. |
| Fault handling | A crash, hang or limit breach kills the process, fails the request with `TransientPortException` on the first occurrence and `PermanentPortException` on the second for the same input, and starts a fresh process (FR-PARSE-040). |
| Hygiene | Processes are recycled after a configurable number of documents; temporary directories are removed after each request. |
| Model loading | Inference sessions load on first use and unload after an idle period to return memory. |
| Platforms | Native assets come from NuGet runtime packages for Linux x64/arm64, Windows x64 and macOS arm64; the worker image carries only the Linux assets. |

## 6. PDF parsing

### 6.1 Modes

| Mode | Engine | When |
|---|---|---|
| **Plain text** | PdfPig text extraction with glyph positions; paragraph and heading heuristics; outline from bookmarks | Digital PDFs with simple layout; fastest; no native code |
| **Layout-aware** | Pipeline in 6.2 | Complex layouts, scans, tables, figures |
| **Vision model** | Each page is rendered in the parser host (`ParseRequest.Pages`, an `IPageRenderer`), sent to a vision chat model (`ParseRequest.Models`) with a transcription prompt; Markdown is mapped to blocks, positions are page-level | When a strong vision model is available and cost is acceptable |
| **Remote service** | A document-intelligence plugin returns its layout, or a parsing service its result through the remote parser protocol (or docling-serve's), mapped to the common model | When an external service is preferred |

### 6.2 Layout-aware pipeline

Per page unless noted; pages are processed in parallel up to the page-concurrency limit.

| # | Step | Detail |
|---|---|---|
| 1 | Open and classify | PdfPig for embedded text, PDFium for rendering. Embedded text is normalised on reading: radical code points become their unified ideographs. A page is *digital* when the text regions found by layout detection that hold an embedded word cover ≥ 70 % of the area of its text regions, otherwise *scanned*, and is then read from its image. |
| 2 | Render | Rasterise at 200 DPI (configurable 150–300), capped at 4,000 px on the long side. |
| 3 | Layout detection | The model pack's layout model returns regions with class and confidence: title, text, list, table, figure, caption, header, footer, formula, code. Regions below 0.4 confidence are dropped; overlapping regions are resolved by non-maximum suppression (IoU 0.5, or a region lying 90 % inside a kept one), preferring the more specific class by 0.05; a model's list items within 14 pt of each other are merged into lists; a manifest may ask for the paper to be made white before detection. |
| 4 | Text lines | Digital pages: words from embedded text, their boxes built from baselines and point sizes (not glyph boxes), grouped into lines by baseline. Scanned pages: text detection then recognition (batched), with rotation correction. |
| 5 | Region assignment | A recognised line belongs to the region containing ≥ 50 % of its area; an embedded word to the region that holds its centre, or else to a region it is level with and within 1.5 line heights of. Unassigned lines form paragraph regions by proximity. |
| 6 | Tables | For each table region the structure model returns rows, columns, header rows and spanning cells; lines are placed into cells by overlap; the result is an HTML table plus a cell list. Without a structure result the region degrades to row-wise text. |
| 7 | Reading order | With multi-column recognition on, the order keeps two rules for every pair of regions (finding 4 of WP-0.9): a region comes before one below it when the two share width; a region comes before one to its right, when the two stand in columns, unless a region between them in height lies across both, as a full-width region does. Among the regions the rules allow next, the topmost goes. With it off, simple top-to-bottom, left-to-right order is used. |
| 8 | Paragraphs | Consecutive lines in a text region merge into paragraphs by vertical gap (≤ 1.5 × line height), indentation and font size. |
| 9 | Figures and captions | Figure regions are cropped and stored as images; text inside a figure stays with it as its recognised text, unless it covers a quarter or more of the region, which is then not a figure. A caption region is attached to the nearest figure or table within 1.5 × caption height, preferring below for figures and above for tables. |
| 10 | Cross-page merging (document level) | A paragraph that ends without terminal punctuation and is followed, at the top of the next page, by a paragraph starting in lower case or continuing a hyphenated word is merged. A table at the bottom of a page and one at the top of the next with the same column count and no new header are merged. |
| 11 | Header and footer removal (document level) | Regions classed header or footer, plus text that recurs at the same normalised position on ≥ 50 % of pages (ignoring digits), are removed when the option is on. |
| 12 | Table-of-contents removal (document level) | Leading pages where ≥ 60 % of lines match a contents pattern (text, leader, page number) are dropped when the option is on. |
| 13 | Headings | Title-class regions become headings. Levels come from the PDF outline when present, otherwise from font-size ranking and numbering patterns. |
| 14 | Emit | Blocks in reading order with page index and bounding boxes in page points. |

Thresholds above are defaults in `PdfLayoutOptions`; each is covered by a golden test so that a change is deliberate.

The pipeline was prototyped and measured in WP-0.9. [Its report](../Prism-RAG/spikes/layout/REPORT.md) gives the parameters of every model, the results per candidate pack, and, in its section 7.5, amendments to steps 1, 3, 4, 5, 7 and 9 and to section 6.3; WP-5.2 and WP-5.3 made them, as written above. The table model per kind of page (finding 13) is not made: it waits for the hand-labelled pages.

### 6.3 Model pack

`ILayoutAnalyzer` is implemented by `layout.onnx`, which loads a **model pack**: a directory with a manifest naming its ONNX models (layout detection, text detection, one or more text recognisers, table structure) and, for each, its kind (which fixes its input layout, normalisation and decoding), its input size, its labels with a map to the region kinds of section 6.2, its dictionary (a file, the model's configuration file, or inside the model), its source, its licence and its SHA-256. This is the form the spike WP-0.9 proposed (section 7.2 of [its report](../Prism-RAG/spikes/layout/REPORT.md)): a pack needs several recognisers because no small model reads every script, each naming the languages it serves and one serving `*`.

The analyser takes a page image and returns its regions (step 3), the text lines it read when asked (step 4), each line's text in the region that holds it (step 5) and the cells of every table with their text and boxes (step 6), all in page points; the regions come in the order of their tops, and reading order (step 7) is the parser's.

| Aspect | Design |
|---|---|
| Distribution | Not in the repository. `prismrag admin models install [pack]` downloads a pack from the sources of its manifest, or copies it from an offline bundle (`--bundle`), into `{models}/{pack}/`, checking every file against its SHA-256 before it takes its place; `list` and `verify` report on what is installed. The models folder is a folder of the machine that runs the parser host, `PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory` (a volume in containers), because the parser host reaches no store. |
| Default pack | `c-balanced` (WP-0.9): docling-layout-heron, the PP-OCRv5 mobile text models, the Table Transformer; all permissively licensed. The pack is replaceable without code change; quality targets (NFR-QUAL-007) are verified per pack. |
| Execution | ONNX Runtime CPU provider by default; GPU providers selectable by configuration where the runtime package supports them. The pack is loaded, and its checksums verified, on the first page. |
| Session management | A bounded pool of inference sessions per model, opened on first use and released after an idle period; intra-op threads = CPU budget ÷ sessions per model. The runtime's memory arena is a setting (finding 7 of WP-0.9). |
| Pre- and post-processing | Implemented in managed code with SkiaSharp and span-based tensor code; no image-processing native dependency beyond the renderer. |

## 7. Other parsers

| Format | Parser | Notes |
|---|---|---|
| DOCX | OpenXML: paragraphs with style-derived heading levels, numbering, tables to HTML with merged cells, images, footnotes; headers/footers optional | Positions are not available; `Order` only |
| DOC, XLS, PPT | Readers of the platform's own on its compound-file reader (DOC: piece table, paragraphs, tables, footnotes; PPT: slide list, placeholders, text boxes, notes); XLS through ExcelDataReader as XLSX is read; where a reader fails, the optional converter (headless office suite in a sidecar) converts to OpenXML first; a file protected by a password is refused | Runs in the parser host |
| XLSX, XLS, CSV, TSV | Sheets as `TableBlock` or as `RecordBlock` rows (row mode for the Table and Q&A templates); header detection; merged-cell expansion; formula cached values; type inference per column | Streaming reader for large sheets |
| PPTX | Per slide: title, body text by position (top to bottom, then left to right, the order on the slide breaking ties), group text, tables, notes, images; optional slide rendering for vision description (not built yet) | One heading per slide |
| HTML | AngleSharp DOM; main-content extraction by text-density scoring; boilerplate tags removed; headings, lists, tables, code preserved; relative links resolved | Sanitised; scripts never executed |
| Markdown, text | Markdig AST → blocks; plain text split into paragraphs; optional heading detection by pattern | Charset detected |
| JSON, XML | Arrays of objects → `RecordBlock`s; otherwise pretty-printed text with path headings | |
| EPUB | Spine order; each content document through the HTML parser; the table of contents (navigation document or NCX) → outline | |
| EML, MSG | EML through MimeKit, MSG through the platform's own reader on its compound-file reader. Headers as a metadata paragraph; body HTML → text; inline images as images; attachments parsed recursively by the first in-process parser of their format and appended under a heading per attachment; an attachment whose parser needs isolation is skipped with a warning | Depth limit 3 |
| Images | One figure per image: its text recognised by the layout analyser (`ocr`, on by default, in the parser host), and a description by vision enhancement when `vision.enabled` is on; TIFF and SVG, which the decoder does not read, go to vision only | At least one must be enabled |
| Audio | Speech-to-text model, which the parser stage hands the parser through `ParseRequest.Models`; segments with timestamps → `MediaSegmentBlock`, offset by where their piece starts | WAV is split at the quietest moment before each limit; other formats are sent whole, up to 25 MiB |
| Video | Audio track transcribed; optional key-frame sampling described by a vision model | P2 |

**Image assets and vision enhancement** are post-parse steps of the parser stage, in the worker, shared by all parsers, before the parsed result is stored: first the images are kept within the run's limits (FR-ING-013: 1,024 images, 32 MiB each, 1 GiB in all, `PrismRag:Ingestion:Images`), an image stored twice kept once, a skipped image's figure becoming a paragraph of its caption and text, with one warning; then, with the parser setting `vision.enabled`, for each `FigureBlock` (and each `TableBlock` with `vision.tables`, as its HTML) the configured vision model (`vision.model`, or the workspace's default vision model) is asked with the configured prompt; the description is stored on the block and joins the chunk text used for retrieval. Calls are cached under the document by image (or table) hash, prompt hash and model; a failure leaves the block as it was, with a warning.

**Thumbnails** (FR-PARSE-032) are made by a job queued at upload, so that they show before parsing ends: the first `IThumbnailRenderer` of the format renders the first page (PDF) or the image made small, in the parser host, at most 256 pixels on its longest side, stored under the document's images and recorded on `documents.thumbnail_blob`. A format without a renderer gets a placeholder from the thumbnail route.

## 8. Chunking

All chunkers consume `ParsedDocument` and emit a stream of `Chunk`s:

```csharp
public sealed record Chunk
{
    public required string Id { get; init; }                  // deterministic
    public required ChunkKind Kind { get; init; }             // Text, Table, Figure, Child, QuestionAnswer, Record, Slide, Whole
    public required int Ordinal { get; init; }
    public required string Text { get; init; }                // what is shown and cited
    public string? IndexText { get; init; }                   // what is embedded/searched when it differs (heading path, context window, global context)
    public string? ParentId { get; init; }
    public IReadOnlyList<string> HeadingPath { get; init; } = [];
    public IReadOnlyList<Position> Positions { get; init; } = [];
    public IReadOnlyList<int> Pages { get; init; } = [];
    public string? ImageId { get; init; }
    public int TokenCount { get; init; }
    public Dictionary<string, object?> Fields { get; init; } = [];   // keywords, questions, tags, summary, metadata, record fields
}
```

### 8.1 Token chunker

1. **Linearise.** Walk blocks in order. Text-like blocks become splittable segments tagged with their positions; tables, figures, formulas and code blocks are atomic segments.
2. **Split.** Split text segments at the configured delimiters, in order. A delimiter written between back-quotes is a literal multi-character string; others are single characters. Delimiters stay attached to the preceding piece.
3. **Merge.** Accumulate pieces into the current chunk while `tokens(current) + tokens(piece) ≤ chunkSize`. Otherwise emit the chunk and start a new one. Headings that would end the chunk start the new one instead, beside the text they head, unless they are all the chunk holds or would not fit beside the next piece.
4. **Overlap.** When overlap is *p* %, the new chunk starts with the trailing pieces of the previous chunk totalling at most `p × chunkSize` tokens (whole pieces; at least one when *p* > 0 and that piece is no larger than half the chunk size). The repeat is left out when the next piece would not fit beside it, so that no chunk is a repeat alone. No overlap crosses a table or figure.
5. **Atomic segments.** A table or figure closes the current chunk and is emitted alone as `Table` or `Figure`. A table's `Text` is its caption and cells (a tab between cells, a line break between rows) and its HTML goes to `Fields.html`; a figure's `Text` is its caption, description and recognised text, and a figure without any is not a chunk. Code and formulas are never split but share chunks with the text around them. With a context window *W* > 0, up to *W* tokens of the preceding text and *W* of the following text are added to `IndexText`, not to `Text`.
6. **Oversized pieces.** A single piece larger than `chunkSize` is emitted as one chunk. If it also exceeds the embedding model's input limit (`ChunkerOptions.EmbeddingInputLimit`, 8,192 tokens when not given) it is hard-split at sentence boundaries, then at token boundaries, and the chunks made from it carry the code `chunk.oversize-split` in `Fields.warnings`. The chunk size never exceeds that limit.
7. **Children.** With `childDelimiters` set (the delimiters of step 2, in the same notation), each text chunk is split at them into `Child` chunks carrying `ParentId`; a chunk they do not split has one child with its text. The parent is stored for display and marked non-searchable (`Fields.searchable` false, so its index record has `available` false and is read by id when a child is found); the children are embedded and searched.
8. **Identity.** `Id = base32(sha256(documentId | kind | ordinal | sha256(text)))[0..26]`, computed by `Chunk.ComputeId`. The kind enters the hash under a fixed name (`text`, `table`, `figure`, `child`, `qa`, `record`, `slide`, `whole`), so renaming a member of `ChunkKind` never changes an id.

Token counts use the embedding model's tokenizer when known, otherwise the fallback tokenizer; the ingestion stage passes the counter as `ChunkerOptions.CountTokens`, and a chunker given none estimates one token for every three characters. Every chunk records the block types it holds in `Fields.blockTypes` (FR-CHUNK-020).

### 8.2 Title chunker

1. **Find headings.** Use `HeadingBlock`s from the parser. If the document has none (or `forceRules` is set), test each rule set — ordered regular expressions for H1…H5 — against the first line of every paragraph of at most 200 characters, and choose the set with the most matches, requiring `minimumMatches` hits (3 by default); a matched paragraph becomes a heading of the level its expression gives. The built-in sets are `markdown` (whose headings lose their hashes), `decimal` (1, 1.1, 1.1.1 …), `roman` (Roman numerals, capital letters, numbers, then lower-case letters) and `structure` (Part, Chapter, Section and Article in English, German, French, Spanish, Italian and Chinese); `ruleSets` names the ones to try (all by default) and `customRuleSets` adds named sets of one to five expressions.
2. **Build the tree** of sections from heading levels. A skipped level (H1 then H3) nests the deeper section directly; content before the first heading is a preface section of its own.
3. **Hierarchy mode.** Choose the target level *L* (2 by default). Each section at level *L* (with its descendants) becomes one chunk, split further with the token chunker if it exceeds the token limit, every part starting with the path. `Text` starts with the heading path joined by ` > `; the headings of the path are not repeated below it. Text directly under headings above *L* goes with the first chunk after it, or, with *separate parent heading content*, becomes its own chunk. With *first chunk as global context*, the first chunk's text, trimmed to `globalContextTokens` (256 by default), is prepended to the `IndexText` of every other chunk.
4. **Group mode.** Choose *L* (given, or automatically: the coarsest level whose median section size, with what lies within each section, does not exceed the limit; the finest level when none does). Sections at level *L* are emitted in order; adjacent sections under the same parent are merged while the sum stays within the token limit. The heading path is recorded in `HeadingPath` but not prefixed to `Text`.

### 8.3 Template chunkers

Each template has its built-in pipeline (parser, the template's chunker, indexer), and its chunker is a plugin of `chunking.builtin` named after it (`token` for General). The dataset's chunker settings reach every template's chunker: the chunk size, the overlap and the delimiters, the child delimiters (section 8.1, step 7) and, for Table, the column roles.

| Template | Chunker | Chunking logic |
|---|---|---|
| General | `token` | Token chunker |
| One | `one` | All text blocks concatenated into one `Whole` chunk; warning when it exceeds the embedding input limit (the embedding uses a truncated prefix) |
| Q&A | `qa` | Row mode for records, or for the rows of the tables of a document without headings below their header row, as sheets and delimited files give them (first column the question, second the answer); heading mode for documents with headings, such as Markdown and Word (heading = question, what follows until the next heading = answer); otherwise lines of plain text split at `qaDelimiter` (a tab by default), a line without it continuing the answer before it. `Text` = "Question: … Answer: …"; the question is also written to `questions`. A question without an answer is left out, and the next chunk carries the warning `chunk.qa-empty-answer` |
| Table | `table` | One `Record` chunk per row, of the records, or else of the rows of the tables below their header row (marked, or detected: a first row of distinct text cells). `Text` = `column: value` lines for columns with role *Indexing*, *Both* or *Auto*; columns with role *Metadata*, *Both* or *Auto* go to `Fields.metadata`, typed, which the index record's `metadata` takes. Column types are inferred per document (integer, decimal, date, Boolean, text: the first every value reads as); every column, typed, goes to `Fields.record`, which the indexer writes to the dataset's relational projection (design 06, section 15) |
| Manual | `manual` | Title chunker, Group mode, automatic level; tables and figures are chunks of their own under the heading path of their section, in its order |
| Paper | `paper` | Title, authors and abstract as one chunk (through the abstract, a heading or a paragraph that starts with the word; without one, up to the second heading); the sections by the Title chunker in Hierarchy mode at the level of the first section heading; the chunks under a references heading carry `Fields.priority` 0.2, which the index record keeps as its `priority_share` and ranking multiplies the dataset's current priority by (design 02, section 5.2) |
| Book | `book` | Contents removal on (a Contents heading or paragraph and the entries after it whose lines end with page numbers); Title chunker in Group mode at the automatic level, whose rule sets find "Chapter n" and numbered chapters |
| Laws | `laws` | Headings found by the rule sets `structure`, `decimal` and `roman` (two matches suffice), then the Title chunker in Hierarchy mode at the deepest level found, so that each article is a chunk whose text starts with its full path; an article of one line is its path |
| Presentation | `presentation` | One `Slide` chunk per slide (from one level-1 heading to the next, as the presentation parsers write them) or per page of a paged document, its text all of the slide's, its image the slide's first picture and its page the slide's number |
| Picture | `picture` | One `Figure` chunk per image from its caption, vision description and OCR text, with the document's other text after the image it follows; an image without text is no chunk |
| Audio | `audio` | Token chunker over transcript segments; each chunk keeps the start and end time of the segments it covers, in seconds, as `Fields.start` and `Fields.end` |
| Email | `email` | A chunk of the headers (the subject and the lines of sender, recipients and date); the body through the token chunker; each attachment, under its "Attachment: name" heading, through the token chunker, its chunks under the subject in `HeadingPath` and searched with the subject before their text |

`GET /catalog/templates` describes each template for the help panel beside the template selector (FR-CHUNK-011): its name, what it does, the formats it suits and an example.

## 9. Enrichment

The Transformer stage reads chunks in batches (default 16 chunks, fewer when their text passes 24,000 characters, up to 4 batches at a time) and applies the enabled enrichers, in the order keywords, questions, summary, metadata. Each enricher is an `IChunkEnricher` (plugin `enrichment.builtin`) that writes into `Chunk.Fields`; the summary and the metadata read the whole document and are given every chunk at once. Only the chunks that are searched are enriched: a parent of child chunks is not. Every built-in pipeline has the stage between the chunker and the indexer, configured from the dataset's `EnrichmentSettings`; with nothing turned on it passes the chunks through. Its result is a new chunk file, beside the chunker's, both kept with the generation.

| Enricher | Method | Output field |
|---|---|---|
| Keywords | One structured-output call per batch: the chunks are numbered in the prompt and the model answers a JSON object of numbers to lists of up to *N* keywords in each chunk's language; an answer that is not JSON is sent back once for repair, then warned of | `keywords` (joining any it has) |
| Questions | As keywords: up to *N* questions each chunk answers | `questions` (joining any it has, such as a Q&A chunk's) |
| Contextual summary | One call per chunk with the document's summary (computed once per document from its outline and opening chunks) as shared context | `summary` |
| Tags | Retrieve the nearest tagged examples from the referenced tag-set dataset; assign tags by weighted vote; fall back to a model call restricted to the tag list | `tags`, `tag_features` |
| Metadata | One structured-output call per document over up to 8 chunks spread through it, with a JSON Schema built from the configured fields (types and allowed values); each value is read as its field's type and kept only if allowed, else left out with a warning; the built-in `file_name` and `update_time` (when the document's generation began) take no model | `metadata` of every chunk of the document |

Rules: prompts are stored templates with the placeholders `{{ topn }}`, `{{ chunks }}`, `{{ chunk }}`, `{{ summary }}`, `{{ outline }}`, `{{ text }}` and `{{ schema }}`, which a dataset may replace with its own; every call is cached by (content hash, prompt hash, model) in `enrichment_cache`, and the stage's result by the chunks and its settings; a failed enrichment is recorded as a warning and the chunk continues without the field unless the stage is marked required (FR-ENR-007); cost is metered per enricher, under the feature `ingestion.enrichment.<enricher>` with the document as its resource.

## 10. Embedding

1. Choose the embedded text per chunk from the indexer settings: `IndexText ?? Text` (default), the questions, the summary, or a combination (joined with newlines). A chunk without any of the fields named is embedded by its text, and the run warns how many (`embed.field-missing`).
2. Batch by token budget (provider maximum inputs and tokens per request), preserving order.
3. Look up each text in the embedding cache; request only misses; store results.
4. Compute the document title vector once.
5. Blend: `vector = normalize((1 − w) · v_text + w · v_title)` with filename weight *w* (default 0.1).
6. Over-length text is truncated to the model limit with a warning.

Throughput follows the instance's rate limit: the gateway's limiter admits batches at the allowed token rate, and the stage keeps the limiter saturated while a backlog exists (NFR-PERF-013).

## 11. Indexing

The Indexer stage follows the generation protocol in document 02, section 5.3:

1. Mark the document as indexing generation *n* (joins the transition set); wait the guard delay.
2. On an index rebuild (a run whose trigger is `rebuild`), apply the document's `chunk_overrides` to its chunks: a deleted chunk is left out, an edited one takes its text, keywords, questions and tags, a disabled one is not searched, and one added by hand joins the others at its place. On every run, merge the metadata the parse generated (the values every searched chunk carries alike) into the document's `metadata`, a generated value replacing the document's; every record carries the document's metadata under its own values.
3. Upsert records in batches (default 500).
4. In one transaction: set `active_generation = n`, mark generation *n* `active` (with its chunk count and the stage results it was made from) and *n − 1* `retiring`, update document and dataset statistics. The Ingestion module publishes `DocumentIngested` when the run succeeds, just after.
   Just after, the document's `chunk_overrides` are settled: a rebuild keeps them, now as changes of *n*; any other run drops them, as the chunks were made afresh (FR-CHK-006).
5. Wait the guard delay, so that every cached transition set knows *n* is active; delete the records of every other generation of the document.
6. Wait the guard delay; clear the indexing marker, mark *n − 1* `removed`, and delete the stage-result blobs that no remaining generation refers to.

A cancellation or failure before step 4 deletes the partial generation and leaves the active one untouched.

A manual change to a chunk (FR-CHK-003…005) is made outside a run, to the active generation, through `IChunkIndexer`, a contract of the Knowledge module that the Ingestion module implements (so that the module graph keeps one direction): the changed or added record is embedded as this stage embeds (the dataset's embedded fields and filename weight, through the embedding cache) and upserted at once; enabling, disabling and deleting patch or delete the records by id. The Knowledge module records each change in `chunk_overrides`, which step 2 reads.

## 12. Limits and failure handling

| Condition | Behaviour |
|---|---|
| Transient provider or store error | Stage retried with exponential backoff (3 attempts by default), then the job is abandoned for redelivery, then dead-lettered |
| Permanent error (corrupt file, unsupported content, parser crash twice) | Run fails with a user-readable message naming the stage; no retry |
| Image, page or size budgets exceeded | Excess skipped, warning recorded, run continues (FR-ING-013) |
| Rate limiting | Waits governed by the gateway; counted in stage timing, not as failure |
| Worker lost | Lease expires; another worker resumes from the last workflow checkpoint and the stage's durable result |
| Document deleted mid-run | Run cancelled; partial generation removed |
| Quota exceeded | Run fails before work starts with a quota problem code |

## 13. Knowledge compilation

### 13.1 Scopes and scheduling

| Scope | When it runs | How |
|---|---|---|
| **Document** | Inside the ingestion run (Compiler stage) | Compilers produce per-document artifacts (tree, page index, mind map, document graph, timeline, claims) and, where configured, extra records (`summary`, `tree_node`, `claim`) written to the same generation |
| **Dataset** | In the background (role `compilation`) | Queued in `compile_backlog` by the Compiler stage, for the dataset-scope kinds of its template group, by the `DocumentsDeleted` event and by a regeneration |

**Dataset scheduler.** The system of record is the `compile_backlog` table. The Compiler stage, which alone knows the pipeline's template group and model, inserts one item per (dataset, kind, document) changed; the handler of `DocumentsDeleted` one per dataset-scope kind for each removed document; a regeneration one per kind, for a document or the whole dataset. A change already waiting is brought up to date, not queued twice. The scheduler (leased per dataset and kind):

1. Waits for a quiet period (default 60 s since the last change) to batch bursts.
2. Claims the backlog items, builds a `CompilationPlan` (added, changed and removed documents; template; model), and runs the compilation as a compile run, renewing its lease while it runs.
3. On success deletes the claimed items, except those that changed again meanwhile; on failure releases them with a backoff that doubles with each failure.

A compile run is not a durable workflow: a run that a worker loses gives its items back when its lease runs out, and the next run compiles them from the start, which the content-hash cache makes cheap.

A bounded pool (default 2 per worker, 1 per workspace) limits concurrent compile runs. Status for the UI is derived from backlog and run rows (FR-KC-021).

### 13.2 Compilers

Every compiler is a workflow of map and reduce steps over chunk batches, using structured output. All extraction results keep source chunk ids.

| Kind | Algorithm |
|---|---|
| **Tree** | Embed chunks (reusing index vectors); cluster with a similarity threshold and target ratio into groups; summarise each group within the token limit; repeat on the summaries until one root or the maximum depth. Optional claim extraction per leaf group: atomic statements with a verbatim quote and chunk id. Optional re-chunk by leaves. Output: tree nodes with summaries → `artifacts` + `summary`/`tree_node`/`claim` records |
| **Page index** | Build the section tree from headings and outline; summarise bottom-up; each node records its page range and chunk ids |
| **Mind map** | Map: extract topics and sub-topics per section; reduce: merge into a single-root hierarchy with de-duplication by normalised label and embedding similarity |
| **Graph** | Map: extract entities and relations under the entity and relation specifications. Resolve: canonicalise entities by normalised name, type and embedding similarity, merging descriptions. Dataset level: merge document graphs incrementally; removed documents subtract their contributions. Output: `artifacts` (entities) and `artifact_edges` |
| **Timeline** | Map: extract events with date expressions; normalise dates to ISO ranges with granularity; reduce: order, merge duplicates |
| **Wiki** | (1) Per document: extract concepts, entities and claims (cached contribution). (2) Blueprint: propose or update the page hierarchy from all contributions. (3) Mark pages *dirty* whose contributions changed. (4) Rewrite dirty pages from their contributions with citations; update links. (5) Remove pages with no remaining contributions. Manual pages are skipped unless regeneration is requested |
| **Skills** | Build a directory tree over documents (by folder, metadata and topic clustering); write a summary for every directory describing its content and children; leaves point to documents and their page indexes |

### 13.3 Use at retrieval time

Summary, wiki and claim records are searchable like chunks, distinguished by `kind` (and can be excluded per request). Trees, structure and claims back the `navigate_tree` and `navigate_structure` tools. The graph supports query expansion: entities matched in the query bring in their neighbours' source chunks as extra candidates.

## 14. Connector synchronisation

### 14.1 Sync run

```mermaid
sequenceDiagram
    autonumber
    participant SCH as Scheduler
    participant W as Sync worker
    participant C as Connector plugin
    participant K as Knowledge
    participant I as Ingestion
    SCH->>W: enqueue sync job for link (dedup: one per link)
    W->>W: open the run (one running per link), load cursor
    W->>C: SyncAsync(cursor, scope)
    loop each batch
        C-->>W: items (id, fingerprint, metadata) + checkpoint
        W->>W: read the batch's source_items in one query
        W->>W: keep the new items' source_items rows first, with their document ids
        W->>C: FetchAsync for new or changed items
        W->>K: IDocumentSink: store blob, update the document or make it under that id (source metadata, auto-parse starts ingestion)
        W->>W: save the batch's fingerprints and checkpoint after its documents
    end
    W->>W: finish run with counters, schedule next
```

| Aspect | Design |
|---|---|
| Change detection | Fingerprint supplied by the connector (ETag, version, modified time + size, or content hash). Unchanged items are skipped without download. |
| Checkpointing | A batch's `source_items` rows are read in one query, and the rows of its new items are kept first, in one save, with the ids their documents will have and no fingerprint; each document is then updated or made under its id, and the batch's fingerprints are saved after its documents with the connector's opaque checkpoint, so a resumed run continues after the last committed batch (FR-CON-006). A connector without a change cursor lists everything on each sync, its checkpoints being the listing's continuation; its last batch has none, so the next sync lists from the start and the fingerprints tell what changed. The document and the item row are in two modules' stores, which share no transaction: a stop between them leaves an item without a fingerprint, which the next run fetches again into the same document. A run lets go of each batch's rows once they are saved, and the sink of each document it writes, so its cost per item does not grow with the run (WP-8.11). |
| Prune | A separate run (`connectors.prune`) calls `EnumerateAsync` for a slim, complete listing under a new snapshot id, marks items seen, then removes documents for items not seen. An incomplete or failed enumeration deletes nothing; one that failed on what may pass (a transient or time-out failure) ends the run `failed` and the job tries again, as a sync's does. The removal itself reads the dataset and its documents again when ingestion changed them meanwhile, as a batch of the API does, rather than failing the run. If more than 30 % of a link's items would be removed, the run ends `awaiting_confirmation` and the link waits (it still syncs) until its owner confirms (`…:confirm-prune`), unless the link allows unattended large deletions. |
| Scheduling | The sync scheduler (role `scheduler`) looks every 30 seconds under the lease `connectors.scheduler`: the links of active sources whose `next_sync_at` or `next_prune_at` has come get their job, and the times move on by the link's schedule, each link changed under its row version so that two schedulers schedule it once. A paused source is skipped until it is resumed. |
| Rebuild | Clears the cursor and every item's fingerprint, then runs a full sync; the item rows keep their documents, so each item is fetched again into the same document. |
| Credentials | Resolved through `ISecretStore`; the data source keeps the reference only. The OAuth flow is the authorisation code flow with a random state and a proof key (S256); the client id is a setting of the data source; the callback (`/oauth/callback/{connector}`, anonymous) finds its flow by the state, which is good once for ten minutes, and returns the browser to a path of the web client only. OAuth tokens are renewed through the connector's `RefreshAsync` within five minutes of their expiry and once when the source refuses one (401), one caller at a time under a lock of the data source's row; a revoked grant marks the source `needs_authorization`. |
| Throttling | `ThrottledPortException` ends the run as `throttled` and schedules its sequel for the indicated time (one minute when the source gave none), under a key of its own since the running job holds the link's; no retry is used. Connectors call their sources through `ConnectorHttp`: a guarded client named for the connector, and 429 or 503 with `Retry-After` as throttled, 401 and 403 as authentication, 408 and 5xx as transient failures. |
| Concurrency | The `connectors` queue's concurrency per worker (`PrismRag:Jobs:Queues:connectors:Concurrency`, 5 in the deployments); one waiting job per link by its deduplication key, and one running run per link by a unique index of the store. A run records its job: when a job is delivered again after its worker stopped, it ends the run it left and goes on from the checkpoint; a fault the run did not expect ends it as failed and the job retries. |
| Source metadata | URL, path, author, timestamps and connector-specific fields are written to document metadata and `source_url` (FR-CON-009). |

## 15. Telemetry

| Signal | Content |
|---|---|
| Trace | One trace per ingestion run: spans per stage, per parser-host request, per model batch, per index batch; linked to the upload request that triggered it |
| Metrics | Built (WP-9.8, the catalogue of design 07 §7.1): the duration of each stage as `prismrag.runs.node.duration` (by node type and outcome), the runs' `prismrag.runs.ended` and `prismrag.runs.duration` (by kind and status), the queue's `prismrag.jobs.queue.age`, the embedding calls' `gen_ai.client.*`. Designed beyond them: `prismrag.ingestion.pages`, `prismrag.ingestion.chunks`, `prismrag.parserhost.restarts`, `prismrag.embedding.cache.hit_ratio`, `prismrag.compile.backlog.size`, `prismrag.sync.items` (by outcome) |
| User-visible log | `ingestion_messages`: stage start and end, counts, warnings, errors — without content |
