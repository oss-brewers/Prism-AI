# Phase 5 — Document Intelligence

**Goal.** Hard documents are parsed faithfully (layout, OCR, tables), every chunking template and enrichment is available, knowledge engineers can inspect and correct chunks against the source, and a second search store proves the plugin model.

**Milestone.** M5 — **R2** scope, an internal milestone: R2 ships in release 1.0 with R1 and R3. **Effort.** ≈ 30 engineer-weeks. Can run in parallel with Phase 6.

**Entry criteria.** R1 released; spike WP-0.9 outcome accepted.

**Exit criteria.** Product roadmap E2-1…E2-5:

1. Journey J2 passes end to end.
2. NFR-QUAL-007 (reading order ≥ 0.95, table cell F1 ≥ 0.90) is met on the parser golden set and NFR-PERF-011 on the reference worker.
3. Every chunking template has golden tests on at least three fixture documents.
4. A parser crash or memory blow-up fails one document and leaves the worker running.
5. `search.qdrant` passes `TCK-SEARCH` and the full end-to-end suite unchanged.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 5.1 | Parser host | L | 3.11 |
| 5.2 | Layout analyser and model pack | XL | 5.1, 0.9 |
| 5.3 | Layout-aware PDF parser | XL | 5.2, 3.8 |
| 5.4 | Remaining office, email and e-book parsers | L | 5.1 |
| 5.5 | Media parsing, image assets and vision enhancement | L | 5.2 |
| 5.6 | Alternative parser plugins | L | 5.1 |
| 5.7 | Title chunker and parent-child chunks | L | 3.9 |
| 5.8 | Template chunkers and built-in pipelines | XL | 5.7, 5.4, 5.5 |
| 5.9 | Enrichment stage | L | 3.11, 2.3 |
| 5.10 | Rerank, query expansion and metadata filtering | L | 4.3 |
| 5.11 | Chunk management, metadata and embedding-model change | L | 3.12 |
| 5.12 | Chunk viewer, configuration UI and file manager | XL | 5.11 |
| 5.13 | Qdrant search plugin and index migration tools | L | 3.3 |
| 5.14 | CJK analyser and R2 release checks | M | all |

---

### WP-5.1 — Parser host

**Requirements:** FR-PARSE-040; ADR-012; design 05 §5.3 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.ParserHost` | `Program`, `ParserHostApplication`, `HostLoop` | Reads length-prefixed JSON requests from standard input, runs one operation at a time while answering `ping` and `cancel`, writes replies; loads the plugins the worker names through the plugin host; logs to standard error, to which console output is redirected; exits with a fatal code after running out of memory |
| | `ParseRequestHandler`, `AnalyzePageRequestHandler`, `PingHandler` | Operations `parse`, `analyze-page`, `ping`; `cancel` and `shutdown` are handled by the loop |
| | `RequestBlobStore : IBlobStore` | What a parser stores during an operation is written to files of the operation's folder and named in the reply |
| `PrismRag.Infrastructure/ParserHosting` | `ParserHostProtocol` | Message records, framing reader and writer, version handshake |
| | `ParserHostProcess`, `ParserHostLaunch`, `ParserHostLaunchSettings` | Starts the child with a hard heap limit and the environment it needs (its plugins and their settings, the platform's settings withheld); monitors resident memory and wall time; kills on breach or on a cancellation it does not honour; captures diagnostics |
| | `ParserHostPool` | Bounded pool; lease/return; recycle after *N* documents; restart on fault; health (`ParserHostHealthCheck`, `parser-host`) |
| | `OutOfProcessParser : IDocumentParser` | Adapter that makes a `ParserHost`-isolated parser look like any other: copies the source to a private temporary directory, sends paths, uploads results; maps faults (first occurrence transient, second permanent per input hash) |
| | `PoisonInputTracker` | Remembers crashing input hashes for the retry decision |
| | `ParserHostOptions` | `PrismRag:ParserHost`: pool size, time limit, memory limit, recycle count, page and pixel limits |
| | `ParserExecution` | Gives the parser to call: an `OutOfProcessParser` for one that asks for the parser host, the parser itself otherwise |
| `PrismRag.Ingestion` (`Pipeline`) | `ParserNodeFactory` executor update | Chooses in-process, parser-host or remote execution from the descriptor's isolation mode, through `ParserExecution` |
| `PrismRag.Api`, `PrismRag.Worker` | project reference | Install the parser host next to the host; the build publishes its dependency file |
| `tests/fixtures/PrismRag.Fixtures.FaultyParser` | `MisbehavingParser` | The test parser plugin: succeeds, crashes, hangs, allocates or fails as the first line of its file says |

**Tests** — `PrismRag.Infrastructure.Tests/ParserHosting`, `PrismRag.ParserHost.Tests`, `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ParserHostProtocolTests` | Unit | frame round-trip · partial reads reassembled · oversized frame rejected · version mismatch rejected |
| `ParserHostLaunchTests`, `ParserExecutionTests`, `PoisonInputTrackerTests` | Unit | the child's environment, the platform's settings withheld · the parser host found where it is installed · isolated parsers wrapped once, others as they are · failures counted per input and forgotten |
| `HostLoopTests`, `RequestBlobStoreTests`, `ParserHostApplicationTests` | Unit (the child's code in the test process) | announcement · ping · parse with progress, document and blobs · failure kinds · cancel · one operation at a time · out of memory is fatal · shutdown and end of input · protocol errors · page analysis and its pixel limit · plugins that cannot be loaded |
| `ParserHostPoolTests` | Component (fake child process) | lease returns a healthy process · faulted process replaced · recycle after N documents · pool size respected under concurrency · shutdown terminates children |
| `ParserHostProcessTests` | Integration (real child with a test parser plugin) | successful parse round-trip with progress messages · child crash → transient error and new process · same input crashes twice → permanent error · hang beyond time limit → killed · allocation beyond memory limit → killed · temporary directory removed in every case · standard-error diagnostics captured · cancellation honoured and not honoured |
| `OutOfProcessParserTests` | Component | result uploaded with images · cancellation propagates to the child |
| `WorkerSurvivesParserCrashTests` | Integration | an ingestion run with a crashing fixture fails only that document; a second document in the same worker succeeds |

**Coverage:** core thresholds for `ParserHosting` · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** exit criterion 4 holds.

---

### WP-5.2 — Layout analyser and model pack

**Requirements:** FR-PARSE-010 (models); NFR-PORT-007; design 05 §6.3 · **Size:** XL

**Starting point:** [the report of WP-0.9](../Prism-RAG/spikes/layout/REPORT.md): the default pack and its manifest, the pre- and post-processing parameters every model needs, and fourteen findings, among them the Linux native-library pin, the reading of embedded text and the reading-order rules.

**Code** — `PrismRag.Plugins.Parsing.Layout.Onnx` (plugin `layout.onnx`)

| Type | Responsibility |
|---|---|
| `ModelPackManifest`, `ModelPackLoader` | Manifest schema in the form of WP-0.9 (models with their kinds, input sizes, labels and class map, recognisers by language, dictionaries, sources, licences, SHA-256); checks; built-in manifests (`packs/c-balanced.json`); load from `{models}/{pack}` with every checksum verified |
| `ModelPackInstaller` | Download from each file's source or copy from an offline bundle, each file checked before it takes its place; the manifest written last |
| `InferenceSessionPool<TSession>`, `InferenceSessions` | Bounded sessions per model; intra-op threads = CPU budget ÷ sessions per model; lazy load; idle unload |
| `LayoutDetector`, `RegionPostProcessing` | Preprocess (resize, normalise; the paper made white when the pack asks) → run → decode (`detr`, `gfl`) → threshold 0.4 → suppression at IoU 0.5 or 90 % containment, a specific class 0.05 ahead of text → list items merged |
| `TextDetector`, `DbPostProcessor` | Probability map → binarise → connected cores → rotated boxes along the principal axis → unclip |
| `TextRecognizer`, `CtcDecoder`, `RecognitionDictionary` | Line cut level, height-normalised, batched by width → CTC decode with the pack dictionary → confidence |
| `TableStructureRecognizer`, `TableGridBuilder` | Rows, columns, header and spanning cells (`objects`), or HTML tokens with cell boxes (`sequence`) → logical grid |
| `OnnxLayoutAnalyzer : ILayoutAnalyzer`, `LayoutAssembly` | Orchestrates per page: layout regions, text lines (when requested) given to the region that holds half of each, table structures with the lines placed in cells; returns `PageLayout` with its `Lines`, boxes in page points |
| `ImageOps`, `PixelBox` | Span-based tensor conversion and geometric helpers over SkiaSharp bitmaps |
| `OnnxLayoutOptions` | `PrismRag:Plugins:Catalogue:layout.onnx`: models folder and pack, CPU budget, sessions per model, idle unload, memory arena, thresholds |
| `PrismRag.Abstractions` | `LayoutLine` and `PageLayout.Lines`; `TableCell.Box` |
| `PrismRag.Cli` — `admin models install|list|verify` | Download or import a pack; checksum verification; offline bundle import |
| `tests/fixtures/PrismRag.Fixtures.LayoutGolden` | The generated page set of WP-0.9, drawn onto 200 DPI images, with the measures it is scored with |
| `build/targets/layout-assets.ps1` | Installs the default pack and the fonts of the page set in `.layout/` |

**Tests** — `PrismRag.Plugins.Parsing.Layout.Onnx.Tests`, `PrismRag.Cli.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ModelPackLoaderTests` | Unit | valid manifest loads · checksum mismatch rejected · missing file rejected · licence fields required |
| `ModelPackInstallerTests`, `ModelPackCommandTests` | Unit | download verified · a file of another checksum leaves nothing behind · existing files kept · offline bundle · `list` and `verify` |
| `NonMaximumSuppressionTests` | Unit | overlapping same-class boxes reduced to the best · different classes resolved by specificity rule · threshold boundary |
| `TextDetectorPostProcessTests` | Unit (synthetic probability maps) | single line → one box · two lines separated · rotated line box · unclip expands by the configured ratio |
| `CtcDecoderTests` | Unit | collapses repeats and blanks · dictionary mapping · confidence averaged |
| `TableGridBuilderTests` | Unit | simple grid · row span · column span · header rows flagged |
| `ImageOpsTests`, `LayoutAssemblyTests` | Unit | resize with padding preserves aspect · normalisation values · coordinate mapping back to page space · lines to regions and cells |
| `InferenceSessionPoolTests` | Component (tiny test model) | lazy load · bounded concurrency · idle unload and reload |
| `OnnxLayoutAnalyzerTests` | Component (the default pack) | a page's regions, lines and cells in page points · a missing pack named with the command that installs it |
| `LayoutAnalyzerGoldenTests` | Eval | on `tests/fixtures/layout-golden`: region F1, OCR character accuracy and table cell F1 meet the thresholds recorded by WP-0.9. The fixture has two parts: the generated page set of WP-0.9, drawn by its generator (`PrismRag.Fixtures.LayoutGolden`), and a hand-labelled set of 60 real pages, which WP-0.9 did not make and which a person must label before this test can stand for NFR-QUAL-007 |
| `LayoutThroughputBench` | Perf | pages per minute and peak memory per platform |

**Coverage:** ≥ 80 % line overall; post-processing classes ≥ 95 % · **Verify:** `test-unit`, `test-component`, `layout-assets` then `test-eval -Project layout`, `bench`

**Done when:** the default pack installs with one command, verifies its checksums, and meets the golden-set thresholds on Linux x64 and arm64.

---

### WP-5.3 — Layout-aware PDF parser

**Requirements:** FR-PARSE-010, 012; NFR-QUAL-007; NFR-PERF-011; design 05 §6.2 · **Size:** XL

**Code** — `PrismRag.Plugins.Parsing.Pdf` (the rules in `Layout/`)

| Type | Responsibility (design 05 §6.2 step) |
|---|---|
| `PdfLayoutParser : IDocumentParser` (`pdf.layout`, `IsolationMode.ParserHost`) | Chosen with `"mode": "layout"` when the deployment has a layout analyser; orchestrates steps 1–14 with progress per page; a page with embedded words is analysed without reading text, and again with it when it turns out scanned |
| `PdfPageRenderer` | PDFium rasterisation at the configured DPI with pixel cap (2) |
| `PageClassifier` | Digital vs scanned by embedded-text coverage ≥ 70 % (1) |
| `EmbeddedTextExtractor`, `Radicals` | PdfPig words with boxes from baselines and point sizes, radicals read as ideographs (1, 4) |
| `RegionAssigner` | Words and lines to regions (≥ 50 % area; words by centre or level and near); lines by baseline; figure text kept or the figure dropped; orphan lines → paragraph regions (4, 5, 9) |
| `TableAssembler` | Structure + words → HTML table and cell list; degraded row-wise fallback with a warning (6) |
| `ReadingOrderResolver` | The two ordering rules of finding 4 of WP-0.9; simple order when multi-column is off (7) |
| `ParagraphMerger` | Line merging by gap ≤ 1.5 × line height, indentation, font size; hyphenated words joined (8) |
| `CaptionLinker` | Caption-to-figure/table association within 1.5 × caption height with direction preference (9) |
| `CrossPageMerger` | Paragraph and table continuation rules (10) |
| `HeaderFooterRemover` | Class-based and recurrence-based (≥ 50 % of pages, digits ignored) (11) |
| `ContentsPageRemover` | ≥ 60 % contents-pattern lines on leading pages (12) |
| `HeadingLevelAssigner` | Outline mapping, else numbering patterns, else font-size ranking (13) |
| `FigureExtractor` | Crop and store figure images |
| `PdfLayoutOptions` | Every threshold above with defaults; `dpi`, `multiColumn` and `removeContents` settable and checked |
| `tests/fixtures/PrismRag.Fixtures.LayoutGolden` | `GoldenPdf` (the page set as PDFs, and slides), `TruthAnalyzer` (the truth standing for a perfect model), `DocumentScore` (reading order and table cells of a parsed document) |

**Tests** — `PrismRag.Plugins.Parsing.Pdf.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `PageClassifierTests` | Unit | digital page · scanned page · mixed page read from its image · boundary at 70 % |
| `RegionAssignerTests` | Unit | line inside region assigned · line straddling two regions goes to the larger overlap · orphan lines grouped · words snapped · figure text kept or the figure dropped |
| `ReadingOrderResolverTests` | Unit (synthetic layouts) | single column · two columns · three columns · full-width heading splits column groups · sidebar · centred title above a left heading · multi-column off gives simple order |
| `ParagraphMergerTests` | Unit | lines within gap merged · larger gap splits · indentation starts a paragraph · font-size change splits |
| `TableAssemblerTests` | Unit | cells filled from words · spans rendered in HTML · empty cells kept · missing structure → no table |
| `CaptionLinkerTests` | Unit | caption below figure linked · caption above table linked · distant caption not linked · two figures, nearest wins |
| `CrossPageMergerTests` | Unit | sentence continues across pages merged · new paragraph not merged · table continuation merged when column counts match and no new header · different column count not merged |
| `HeaderFooterRemoverTests` | Unit | recurring header with changing page number removed · text on fewer than 50 % of pages kept · option off keeps all |
| `ContentsPageRemoverTests` | Unit | contents page detected and removed · ordinary numbered list not removed |
| `HeadingLevelAssignerTests` | Unit | outline levels applied · font-size ranking fallback · numbering pattern `1.2.3` depth |
| `PdfLayoutParserTests` | Component (`TruthAnalyzer`) | true order kept on every page · digital pages analysed without reading text, scanned ones with it · tables into cells with captions · figures stored · headers and footers removed or kept · page ranges and limits · a table without structure warned |
| `PdfLayoutParserConformance` | Conformance | derives `TCK-PARSER` with golden files for six PDFs (two-column paper, scanned letter, report with tables, manual with figures, slide export, mixed-language), made from the generated page set when the tests start, with `TruthAnalyzer` standing for the models |
| `PdfLayoutQualityTests` | Eval | reading-order accuracy ≥ 0.95 and table cell F1 ≥ 0.90 on the golden set, with the default pack |
| `PdfLayoutThroughputBench` | Perf | ≥ 6 pages/min scanned, ≥ 20 pages/min digital on the reference worker |

**Coverage:** rule classes ≥ 95 % line, ≥ 90 % branch; plugin overall ≥ 80 % · **Verify:** `test-unit`, `test-conformance`, `layout-assets` then `test-eval -Project layout`, `bench`

**Done when:** exit criterion 2 holds and every threshold is an option pinned by a test.

---

### WP-5.4 — Remaining office, email and e-book parsers

**Requirements:** FR-PARSE-001 (P1 formats), 022, 024 (EPUB), 025 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Plugins.Parsing.Office` | `PptxParser` | Per slide: title, body by position (top to bottom, then left to right, the order on the slide breaking ties), group text, tables, notes (setting `notes`), images; slide number as heading |
| | `LegacyOfficeParser` (`IsolationMode.ParserHost`) | DOC and PPT through `WordBinaryReader` and `PowerPointBinaryReader`, XLS through `ExcelBinaryReader` (ExcelDataReader); on failure delegates to `IOfficeConverter` when configured, else a permanent error with guidance |
| | `IOfficeConverter`, `RemoteOfficeConverter`, `OfficeParsingOptions` | Converts legacy files to OpenXML through a converter sidecar (optional; `ConverterEndpoint`, `ConverterTimeout`) |
| `PrismRag.Plugins.Parsing.Text` | `CompoundFile`, `CompoundStorage` | Reads compound files (MS-CFB), the container of DOC, XLS, PPT and MSG |
| `PrismRag.Plugins.Parsing.Email` | `EmailParserBase`, `EmlParser` (MimeKit), `MsgParser` (MS-OXMSG on `CompoundFile`) | Headers as metadata paragraph; HTML body through the HTML parser; inline images; attachments parsed recursively by the first in-process parser of their format (depth ≤ 3) under an attachment heading; those of isolated parsers skipped with a warning |
| `PrismRag.Plugins.Parsing.Web` | `EpubParser` | Spine order; content documents through `HtmlParser`; table of contents → outline |

**Tests** — respective `*.Tests` projects

| Test class | Tier | Cases |
|---|---|---|
| `PptxParserConformance`, `PptxParserTests` | Conformance, Unit | one section per slide with number · notes included when option on · table on a slide · reading order by position · images extracted |
| `WordBinaryReaderTests`, `RemoteOfficeConverterTests` | Unit | paragraphs, cells and rows, field results without codes · 8- and 16-bit pieces · converter request and its transient and permanent failures |
| `LegacyOfficeParserConformance`, `LegacyOfficeParserTests` | Conformance, Unit | DOC paragraphs and tables · XLS sheets · PPT slide text · unsupported legacy feature falls back to the converter when configured, otherwise a permanent error with guidance |
| `EmlParserConformance`, `MsgParserConformance`, `EmailParserTests` | Conformance, Unit | headers extracted · HTML and plain alternative bodies (HTML preferred) · PDF attachment parsed and nested · attachment depth limit · inline images extracted · malformed MIME tolerated |
| `EpubParserConformance` | Conformance | chapters in spine order with outline |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance`

**Done when:** every format in FR-PARSE-001 marked P1 has three fixtures with reviewed golden files.

---

### WP-5.5 — Media parsing, image assets and vision enhancement

**Requirements:** FR-PARSE-026, 027, 030, 031, 032; FR-ING-013 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `IParserModels` (on `ParseRequest.Models`), `IThumbnailRenderer`, `TableBlock.Description` | The models a parser may call, handed over by the parser stage; the thumbnail port; a table's vision description |
| `PrismRag.Plugins.Parsing.Media` | `ImageParser` (`IsolationMode.ParserHost`) | OCR through `ILayoutAnalyzer`; the image kept as a figure for vision enhancement; at least one of the two required (validated) |
| | `AudioParser` | `ISpeechToText` through `ParseRequest.Models`; WAV split at the quietest moment before each limit, other formats sent whole; `MediaSegmentBlock`s with timestamps |
| | `ImageThumbnailRenderer`; `PdfThumbnailRenderer` in `PrismRag.Plugins.Parsing.Pdf` | The thumbnail of an image and of a PDF's first page, in the parser host |
| `PrismRag.Infrastructure` | `ThumbnailMessage`, `OutOfProcessThumbnailRenderer`, `ParserExecution.For(IThumbnailRenderer)`; the child's `ThumbnailRequestHandler` | The parser host operation `thumbnail` |
| `PrismRag.Ingestion` | `VisionEnhancementStep`, `VisionSettings` | Post-parse, in the parser stage: for each figure (and optionally table) call the vision chat model with the configured prompt; cache by (image hash, prompt hash, model); write `Description` |
| | `IngestionParserModels` | `IParserModels` over the model gateway, on the background lane |
| | `ImageAssetStore`, `ImageLimits` | Applied to the images the parser stored under the document prefix: de-duplicates by key; enforces per-image (32 MiB) and per-run (1,024 images, 1 GiB) budgets with skip-and-warn (`PrismRag:Ingestion:Images`) |
| | `ThumbnailGenerator`, `ThumbnailJob`, `ThumbnailOnUpload` | First page thumbnail at upload (queued job); image thumbnails; stored and recorded on the document (`documents.thumbnail_blob`, migration `DocumentThumbnails`) |
| `PrismRag.Knowledge` | Endpoints `…/documents/{id}/images/{imageId}`, `…/thumbnail`, and `public/documents/{id}/images/{imageId}` for embed tokens | Streamed with cache headers; a placeholder thumbnail for a document without one; an embed token reads the images of the datasets of its resource, through `IEmbedResourceDatasets` (Identity contracts), which Conversations implements for assistants |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ImageParserTests` | Unit | OCR only · vision only · both combined · neither enabled → validation error |
| `AudioParserTests` | Unit (scripted speech-to-text) | segments carry start and end times · long file split and timestamps offset correctly · model without timestamps yields one segment |
| `VisionEnhancementStepTests` | Component (scripted vision model) | description attached to figure blocks · tables included when option on · cached on second run (no model call) · model failure → warning, block kept |
| `ImageAssetStoreTests` | Component | identical images stored once · image over 32 MiB skipped with warning · run exceeding 1,024 images skips the excess with a warning listing counts · budgets configurable |
| `ThumbnailGeneratorTests` | Component | PDF first page · image · unsupported type gets a placeholder |
| `ImageEndpointsTests` | Component | owner can read · foreign workspace 404 · embed token for an assistant can read images of its datasets only |
| `ImageThumbnailRendererTests`, `PdfThumbnailRendererTests`, `ThumbnailOperationTests`, `OutOfProcessThumbnailRendererTests`, `IngestionParserModelsTests` | Unit, Component | thumbnails fit the longest edge · the parser host operation and its failures · an isolated renderer runs in the parser host · the parser's model resolved on the background lane |

**Coverage:** core thresholds for Ingestion types; plugins ≥ 80 % · **Verify:** `test-unit`, `test-component`

**Done when:** a figure-heavy fixture produces chunks with image references and descriptions visible through the API.

---

### WP-5.6 — Alternative parser plugins

**Requirements:** FR-PARSE-013, 014 · **Size:** L · *Parallel track*

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `IPageImages` (on `ParseRequest.Pages`), `IPageRenderer`, `IParserModels.GetVisionChatClientAsync`, `IParserAvailability`, `ParserDescriptor.RequiredModels` | Pages rendered for a parser in the worker; the vision model; availability with a reason |
| `PrismRag.Plugins.Parsing.Pdf`, `PrismRag.Infrastructure`, `PrismRag.ParserHost` | `PdfPageImageRenderer`; `RenderPagesMessage`, `OutOfProcessPageRenderer`, `ParserHostCalls`; `RenderPagesRequestHandler` | The parser host operation `render-pages` |
| `PrismRag.Plugins.Parsing.Vision` | `VisionPdfParser` | Renders pages (parser host, through `ParseRequest.Pages`), sends each to a vision chat model with a transcription prompt, maps returned Markdown to blocks with page-level positions; at most `concurrency` pages with the model at once, the gateway's background lane waiting out its rate limit |
| `PrismRag.Plugins.Parsing.DocumentIntelligence` | `DocumentIntelligenceParser` | Calls the cloud document-analysis service; maps paragraphs, roles, tables, figures and bounding polygons to the common model; polling with resilience |
| `PrismRag.Plugins.Parsing.Docling` | `RemoteParser` + **remote parser protocol** | `POST /parse` (multipart file + options) → job id; `GET /jobs/{id}` → status; result as the `ParsedDocument` JSON; or docling-serve (`/v1/convert/file/async`, `/v1/status/poll`, `/v1/result`), its Markdown mapped as the Markdown parser maps a file |
| `PrismRag.Plugins.Parsing.MarkItDown` | `IngestionReaderAdapter`, `MarkItDownPlugin` | Adapts an ecosystem document reader to `IDocumentParser` (preview dependency confined to this project; listed in `PreviewAdapters.txt`); registered only when the `markitdown` program or an MCP server is configured; not compiled into the hosts (a dynamic plugin), so that no host resolves the preview library |
| `PrismRag.Knowledge` | `GET /catalog/parsers` (`ListParsersHandler`, `ParserCatalogItem`); `ParserSettings.ParserId` | Descriptors with availability and a reason (configuration valid, parser host up, a default model of the kind needed); a dataset names the parser it uses |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `VisionPdfParserConformance` | Conformance (scripted vision model) | Markdown mapped to headings, lists, tables · page numbers preserved · model refusal on a page → warning and continue |
| `DocumentIntelligenceParserConformance` | Conformance (recorded HTTP) | roles mapped to block kinds · table cells with spans · polygons converted to boxes · throttling surfaced as `ThrottledPortException` |
| `RemoteParserConformance` | Conformance (fake remote service) | job polling · timeout · service error mapping · result mapping |
| `ParserCatalogTests` | Component | unavailable back-end reported as unavailable with reason and not selectable |
| `DoclingServeParserConformance`, `IngestionReaderAdapterTests`, `RenderPagesOperationTests`, `OutOfProcessPageRendererTests`, `PdfPageImageRendererTests`, `AlternativeParserEndToEndTests` | Conformance, Unit, Component, Integration | the docling-serve adapter · the reader's elements mapped · the parser host operation and its failures · a dataset that names the remote parser has its files read by it |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance`

**Done when:** each alternative can be selected per dataset or document and returns the common model.

---

### WP-5.7 — Title chunker and parent-child chunks

**Requirements:** FR-CHUNK-005…008; design 05 §8.1 step 7, §8.2 · **Size:** L

**Code** — `PrismRag.Plugins.Chunking`

| Type | Responsibility |
|---|---|
| `HeadingDetector` | Uses `HeadingBlock`s; otherwise evaluates rule sets (ordered regular expressions H1–H5) on paragraph openings, choosing the set with most matches above a minimum |
| `HeadingRuleSets` | Built-in sets: Markdown, decimal numbering, Roman numerals, "Part/Chapter/Section/Article" in supported languages; user-defined sets from options |
| `SectionTreeBuilder` | Section tree from heading levels |
| `TitleChunker : IChunker` | Hierarchy mode (target level, heading path prefix joined by ` > `, separate parent content, first chunk as global context into `IndexText`) and Group mode (given or automatic level; merge adjacent sections within the token limit; path in `HeadingPath` only) |
| `AutoLevelSelector` | Coarsest level whose median section size ≤ limit; the finest level when none is |
| `ChildSplitter` | Splits text chunks by child delimiters into `Child` chunks with `ParentId`; marks parents non-searchable |
| `PrismRag.Ingestion` — `IndexRecordMapper` update | Parent/child fields; `kind` values; a parent's record not available to search |

**Tests** — `PrismRag.Plugins.Chunking.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `HeadingDetectorTests` | Unit | parser headings used as-is · Markdown rule set · decimal numbering depth · "Article N" set selected for a legal fixture · too few matches → no headings |
| `SectionTreeBuilderTests` | Unit | nested levels · skipped level (H1 → H3) handled · content before first heading kept as preface |
| `TitleChunkerHierarchyTests` | Unit | chunk per section at target level · path prefix in text · oversize section split by token chunker keeping the path on each part · separate parent content option · global context added to `IndexText` only |
| `TitleChunkerGroupTests` | Unit | adjacent small sections merged within limit · merge does not cross parents · automatic level selection · path not prefixed |
| `ChildSplitterTests` | Unit | children carry parent id · parent marked non-searchable · no child delimiter match → single child equals parent |
| `TitleChunkerConformance`, `GroupedTitleChunkerConformance` | Conformance | derive `TCK-CHUNKER` (hierarchy mode with the path prefixed; group mode with children) |
| `TitleChunkerGoldenTests` | Unit | three fixtures per mode |
| `IndexRecordMapperTests`, `IndexerStageTests` (`PrismRag.Ingestion.Tests`) | Unit, Component | a parent's record not available, as read back from the stage result · a parent and its children indexed through the pipeline |
| `TitleChunkerProperties` (CsCheck) | Unit | no content lost · token limit respected except indivisible blocks |

**Coverage:** core thresholds; mutation target ≥ 80 % · **Verify:** `test-unit`, `test-conformance`, `mutation`

**Done when:** parent-child records index and (with WP-5.10) retrieve as specified in FR-CHUNK-005.

---

### WP-5.8 — Template chunkers and built-in pipelines

**Requirements:** FR-CHUNK-010 (all templates), 011 · **Size:** XL

**Code** — `PrismRag.Plugins.Chunking`, `PrismRag.Ingestion`

| Type | Responsibility (design 05 §8.3) |
|---|---|
| `QaChunker` | Row mode (two-column sheets, delimited text) and heading mode (Markdown, Word); `Text` = "Question: … Answer: …"; question into `questions` |
| `TableRowChunker` | One `Record` chunk per row; column roles (Auto / Indexing / Metadata / Both); type inference per column; metadata fields |
| `ManualChunker`, `PaperChunker`, `BookChunker`, `LawsChunker` | Presets over `TitleChunker` with template-specific rules: paper front-matter grouping and references handling; book contents removal and chapter rules; legal numbering rule sets |
| `PresentationChunker` | One `Slide` chunk per slide or page with image reference |
| `PictureChunker`, `AudioChunker`, `EmailChunker` | As specified |
| `ColumnRoleSettings`, `ColumnTypeInference` | Table template configuration and inference |
| `BuiltInPipelines` | Embedded documents for all twelve templates; resolver maps dataset settings into node configuration, naming the template's chunker |
| `ChunkSequence`, `TemplateSettings` | Chunks of parts numbered in one sequence; a template's settings merged under the dataset's |
| `PrismRag.Knowledge` — `dataset_rows` projection writer | Rows of Table-template datasets written to the relational projection for SQL question answering (used in Phase 7), through `IDocumentLifecycle.WriteRowsAsync`, kept for the active generation only |
| `ChunkerSettings.ChildDelimiters`, `ChunkerSettings.ColumnRoles` | A dataset's child delimiters and the Table template's column roles |
| `GET /catalog/templates` | Template descriptors: supported formats, description, example |

**Tests** — `PrismRag.Plugins.Chunking.Tests`, `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `QaChunkerTests` | Unit | spreadsheet rows → pairs · delimited text · heading mode · empty answer skipped with warning · question indexed separately |
| `TableRowChunkerTests` | Unit | Auto: all columns in text and metadata · Indexing-only column absent from metadata · Metadata-only column absent from text and present as typed field · Both · type inference (integer, decimal, date, boolean, text) · header detection |
| `PaperChunkerTests` | Unit | title, authors and abstract in one chunk · sections chunked · references low priority |
| `BookChunkerTests`, `LawsChunkerTests`, `ManualChunkerTests` | Unit | chapter detection · contents removed · article path preserved · tables and figures stay with their section |
| `PresentationChunkerTests`, `PictureChunkerTests`, `AudioChunkerTests`, `EmailChunkerTests` | Unit | one chunk per slide with image · image chunk from OCR and description · transcript chunks keep time range · email header chunk and attachment context |
| `TemplateConformance` (one per chunker) | Conformance | derive `TCK-CHUNKER` |
| `TemplateGoldenTests` | Unit | three fixtures per template (36 golden files) |
| `BuiltInPipelinesTests` | Unit | all twelve documents validate and compile; settings mapping per template |
| `TemplateEndToEndTests` | Integration | one fixture per template ingests to Succeeded with expected chunk counts |
| `BuiltInPipelinesTests`, `IndexRecordMapperTests`, `IndexerStageTests`, `TemplateCatalogTests` (`PrismRag.Ingestion.Tests`); `GenerationTests` (`PrismRag.Knowledge.Tests`) | Unit, Component | each template's chunker with the dataset's settings · metadata and a chunk's priority in its record · the rows of record chunks written · the catalogue · rows kept for the active generation only |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-conformance`, `test-integration`

**Done when:** exit criterion 3 holds.

---

### WP-5.9 — Enrichment stage

**Requirements:** FR-ENR-001, 002, 004…007; FR-IDX-002; FR-DS-012 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Plugins.Enrichment` | `KeywordEnricher`, `QuestionEnricher` | One structured-output call per batch (chunk id → list); language follows the chunk; prompt templates with `{{ topn }}` |
| | `SummaryEnricher` | Document summary once (outline + opening chunks), then one call per chunk with it as shared context |
| | `MetadataEnricher` | JSON Schema built from configured fields (types, allowed values); one call per document over sampled chunks; built-in fields `file_name`, `update_time` without a model |
| | `EnrichmentPrompts` | Default prompt resources; per-dataset overrides |
| `PrismRag.Ingestion` | `EnrichmentCache` | Per (content hash, enricher id, prompt hash, model); table `enrichment_cache`, evicted by age with the embedding cache |
| | `IngestionEnrichmentContext` | The `EnrichmentContext` of one enricher on one document: resolved model, cache, progress sink, warnings; the usage tag is the model use's feature |
| `PrismRag.Ingestion` (`Pipeline`) | `TransformerNodeFactory` + `TransformerStageExecutor` | Batches (16 chunks or token budget), 4 concurrent batches, failure policy (warn and continue unless required), rewrites the chunk file |
| `PrismRag.Ingestion` — `ChunkEmbedder` update | Embedded field selection: text, questions, summary or combinations; a warning for chunks without the fields |
| `PrismRag.Knowledge.Contracts` | `EnrichmentSettings`, `MetadataFieldDefinition` on `ParsingMode` | A dataset's enrichment, checked; the resolver turns it into the transformer node's settings |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `KeywordEnricherTests`, `QuestionEnricherTests` | Unit (scripted model) | at most N per chunk · results keyed back to the right chunks · language instruction present · malformed model output repaired once then warned |
| `SummaryEnricherTests` | Unit | document summary computed once per document · each chunk call includes it · empty chunk skipped |
| `MetadataEnricherTests` | Unit | schema built from field definitions · value outside allowed values rejected and omitted with warning · types coerced (number, date, boolean, list) · built-in fields filled without a model call |
| `EnrichmentCacheTests` | Component | second run makes no model calls · prompt change invalidates · model change invalidates |
| `TransformerStageExecutorTests` | Component | enabled enrichers only · batch size and concurrency respected · one enricher failing leaves other fields and indexes the chunk · required enricher failure fails the stage · usage attributed to the run |
| `EmbeddedFieldTests` | Unit | questions-only embedding uses question text · combined fields joined · missing field falls back to text with a warning |
| `EnrichmentCassetteTests` | Component (replay) | default prompts against recorded model responses produce the expected fields for three fixtures |
| `EnrichmentEndToEndTests` (`PrismRag.Ingestion.Tests`) | Integration | the done-when: questions and summary turned on, the document parsed again, its records enriched and searched, the cost in the usage report |

**Coverage:** core thresholds for Ingestion types; plugin ≥ 80 % · **Verify:** `test-unit`, `test-component`

**Done when:** enabling auto-questions and summary on a dataset and re-applying produces enriched, searchable chunks with cost recorded.

---

### WP-5.10 — Rerank, query expansion and metadata filtering

**Requirements:** FR-RET-005, 010, 012…014; FR-CHAT-006; FR-MOD-017 (rerank) · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `RerankModelConformanceTests<TFixture>` (`TCK-MODEL-RERANK`) | One score per document, order independence, empty input, error mapping |
| `PrismRag.Plugins.Models.RerankHttp` | `HttpRerankProviderPlugin : IRerankModelFactory` | Dialects for common rerank HTTP APIs and text-embeddings-inference; score normalisation |
| `PrismRag.Retrieval` | `MultiTurnRewriteStep` (200) | Structured-output rewrite with last 6 turns; unchanged when self-contained; cached |
| | `ExpansionStep` (300) | Keyword analysis (up to 8 key terms) and cross-language translations as `QueryVariant`s, the two calls concurrent; graceful skip on failure; the terms join the lexical query in recall only |
| | `QueryModelCalls`, `QueryModelCache` | The model of the query steps (`queryModel` or the workspace default) under the feature `retrieval.<step>`; answers cached 10 minutes by model, prompt and input |
| | `MetadataFilterStep` (400) | Manual conditions → `Filter`; automatic and semi-automatic via structured output over the field catalogue; validation; push-down, or a post-filter over the candidates evaluated in memory by `FilterEvaluator` |
| | `MetadataConditionTranslator` | Operators and typed comparison |
| | `RankingStep` update | Uses `RerankInvoker` when a rerank model is set; the dataset's current priority times the record's `priority_share` |
| | `ParentExpansionStep` (1000) | Child → parent replacement with de-duplication and matched spans |
| `PrismRag.Retrieval.Contracts` | `RetrievalSettings`, `MetadataFilterSettings`, `MetadataCondition`, `RetrievalTurn`; `RetrievalRequest.History` | The settings of design 06 §1.1 with their checks; the conversation the multi-turn rewrite reads |
| `PrismRag.Knowledge` | `DatasetCatalog` update | `SearchableDataset.MetadataFields`: the dataset's generated metadata fields and the built-in ones its enrichment fills |
| `PrismRag.Ingestion` | Index mapper update | Writes `priority_share` when a chunk gives a share below 1 (design 02 §5.2) |
| `PrismRag.Conversations` | `CompletionService` update | Passes the last 6 turns as the history |
| `prismrag-web` | `RetrievalOptions` | The settings beyond the numbers on the retrieval-test page and in the assistant settings; conditions one a line as `key operator value` |

**Tests** — `PrismRag.Retrieval.Tests`, plugin tests

| Test class | Tier | Cases |
|---|---|---|
| `CohereRerankConformance`, `JinaRerankConformance`, `VoyageRerankConformance`, `TeiRerankConformance` | Conformance | derive the kit per dialect against a scripted HTTP server |
| `HttpRerankProviderTests` | Unit | the request carries the model, the key and the limits of its dialect · the instance is checked and lists no models · an answer not of the dialect fails for good · an unreachable server is transient |
| `MultiTurnRewriteStepTests` | Unit (scripted model) | follow-up rewritten using history · self-contained question unchanged · no history → skipped · model failure → skipped with trace note |
| `KeywordAnalysisStepTests`, `CrossLanguageStepTests` | Unit | terms added to the lexical query with boost · translations become variants OR-combined · failure degrades gracefully |
| `MetadataConditionTranslatorTests` | Unit | every operator for text, number, date, boolean and list fields · `and`/`or` logic · unknown field rejected |
| `MetadataFilterStepTests` | Component | manual `year ≥ 2024` excludes older documents · automatic extracts the same condition from "reports since 2024" (scripted) · semi-automatic restricted to chosen fields · invalid model output → no filter · push-down path and in-memory path return identical results · manual condition on an unknown field refused · datasets without fields skip the automatic filter |
| `RerankRankingTests` | Component (scripted reranker) | order follows `kw × keyword + (1 − kw) × rerank` · timeout or failure falls back to hybrid ranking · a record's share lowers its dataset's current priority |
| `ParentExpansionStepTests` | Unit | child hit returns parent once · several children of one parent collapse with highest score · matched spans kept |
| `RetrievalSettingsTests` | Unit | the new settings are checked |
| `RetrievalFullPipelineTests` | Integration (in `PrismRag.Ingestion.Tests`) | all steps on `search.postgres` with the fixture corpus |
| `RetrievalOptionsTests`, `RetrievalTestPageTests` (web) | Unit | conditions parsed with the longest operator · inputs to settings and back · the problems of the manual and semi-automatic modes · the controls change the settings, accessibly · the settings reach the request |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`, `test-integration`

**Done when:** every retrieval setting in design 06 §1.1 is live in the retrieval test page and assistant settings.

---

### WP-5.11 — Chunk management, metadata and embedding-model change

**Requirements:** FR-CHK-001, 003…007; FR-DS-003, 011, 012; FR-ING-008 · **Size:** L

**Code** — module `Knowledge` (with `Ingestion` contracts)

| Type | Responsibility |
|---|---|
| `ChunkOverride` (entity, table `chunk_overrides`, migration `ChunkOverrides`) | Kinds edit, add, disable, delete; one of each per chunk, keyed by the chunk's own id; per document generation |
| `ChunkEditor` | `UpdateAsync`: edit text, keywords, questions, tags, availability → record the override → re-embed the chunk → upsert its record (within 5 s); `AddAsync`: manual add (deterministic id from the document, place and text); `BatchAsync`: bulk delete and enable/disable via `DeleteAsync`/`PatchAsync` by record id, with per-item failures; `EditsAsync`: count of manual edits for the re-parse warning; `ParsedAsync`: parsed blocks for the parsed view (from the parse stage result of the active generation) |
| `IChunkIndexer` (Knowledge contract, implemented by Ingestion's `ChunkIndexer`) | A record embedded as the indexer embeds (embedded fields, filename weight, embedding cache) with the dataset's model or a candidate one, written to the active generation; the parsed stage result read back |
| `MetadataCatalog` | Union of fields with value counts per dataset; add, rename, change and delete fields (definitions in the dataset's enrichment settings); per-document and bulk value updates on `documents.metadata`, propagating to index records (`PatchAsync` on `metadata`, a record's own values kept) |
| `EmbeddingCompatibilityChecker` | Samples stored chunks, re-embeds them with the candidate model through `IChunkIndexer`, requires equal dimensions and mean cosine ≥ 0.90 (`Judge`) |
| Dataset update | A change of embedding model is free when the dataset is empty; otherwise it requires a passing compatibility check, and nothing is embedded again |
| Document overrides | Per-document parser settings and page ranges stored on `documents.overrides` (`UpdateDocumentRequest.Overrides`), merged over the dataset's in the parsing mode ingestion reads |
| Ingestion indexer | The index field `chunk_id`; on a run with the trigger `rebuild` the overrides are applied (`ChunkOverrideApplier`) and kept, on any other run dropped once its generation is active; the metadata every searched chunk carries alike is merged into `documents.metadata`, which every record carries |
| Endpoints | `PATCH/DELETE …/chunks/{id}`, `POST …/chunks`, `POST …/chunks:batch`, `GET …/chunks?available=`, `GET …/documents/{id}/edits`, `GET …/documents/{id}/parsed`, `/datasets/{id}/metadata` (GET summary, PATCH bulk), `/datasets/{id}/metadata/fields` (POST, PATCH and DELETE `{name}`), `POST /datasets/{id}/embedding-model:check` |

**Tests** — `PrismRag.Knowledge.Tests`; the indexer's in `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `UpdateChunkTests` | Component | edited text searchable within 5 s · override recorded, a later edit merged · keywords and questions updated · foreign chunk → 404 · empty or invalid change → 400 · document without chunks → 409 |
| `AddDeleteChunkTests` | Component | manual chunk retrievable, after the last · same text at the same place → 409 · deleted chunk not retrievable · a deleted manual chunk leaves no trace · bulk delete reports per-item failures |
| `AvailabilityTests` | Component | disabled chunk excluded from retrieval, still listed with filter · enabled again · bulk toggle |
| `ChunkOverrideApplierTests`, `DocumentMetadataTests` | Unit (Ingestion) | delete, edit, disable and add applied in reading order · the generated metadata is what every searched chunk carries alike · a record carries its chunk id and the document's metadata under its own |
| `IndexerOverrideTests` | Component (Ingestion) | a rebuild applies the overrides and keeps them · a parse drops them |
| `OverrideLifecycleTests` | Integration (Ingestion) | overrides re-applied on index rebuild · cleared on re-parse · re-parse warning count correct |
| `MetadataFieldCatalogTests` | Component | union with counts · bulk update changes all selected documents and their filterable fields · rename propagates to documents and index · delete removes values · unknown field → 404 |
| `EmbeddingCompatibilityCheckerTests` | Unit | equal dimensions and similarity ≥ 0.90 passes · different dimensions fails · similarity 0.85 fails · empty dataset passes trivially · cosine |
| `ChangeEmbeddingModelTests` | Component | incompatible change refused and previous value kept · compatible change saved without re-embedding |
| `ParsedViewTests` | Component | returns blocks with kinds and positions for the active generation |
| `DocumentOverrideTests` | Component | a document's own parser settings apply to it alone, are checked, and clear |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** all chunk and metadata operations pass the authorization matrix and isolation suite.

---

### WP-5.12 — Chunk viewer, configuration UI and file manager

**Requirements:** FR-CHK-002, 006, 007; FR-DS-002…007 (UI), 011, 012; FR-FILE-001…007; NFR-PERF-022 · **Size:** XL

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `prismrag-web/src/components` | `PdfViewer` (on `pdfjs-dist`) | Pages laid out from the first page's size and rendered lazily near the viewport, with the worker served from the same origin; highlight overlay layer drawn from bounding boxes (page points → rendered pixels, `scaleBox`); hit-testing (`hitTest`); imperative `scrollTo(page, box)` |
| `prismrag-web/src/features/datasets` | `ChunkViewerPage` | Source beside chunk list (the PDF with its regions, or the parsed text with the chosen chunk marked for a format without positions); chunk ↔ region two-way selection; search and availability filter; edit dialog (text, keywords, questions, tags); add chunk; enable/disable; delete; manual-edit badges; parsed view tab; re-parse with the manual-edit warning |
| | `DatasetSettingsPage` (full) | Template selector with the template help panel from the catalogue; Parser tab (page ranges, OCR, vision enhancement, parser); Chunker tab (size, overlap, delimiters, child delimiters, the Table template's column roles editor); Extractor tab (keyword and question counts, summaries, requirement, built-in and generated metadata fields); Indexer tab (embedded fields, filename weight); apply-to-existing action with the manual-edit warning |
| | `MetadataPage` | Field catalogue with counts; add, rename, delete fields; bulk edit of the documents chosen |
| Module `Knowledge` | `Folder`, `StoredFile` entities (tables `folders`, `files`, migration `Files`); `FileManager` | Folders, upload (a folder upload keeps its tree), rename, move, delete with reference rules; linking to datasets (one document per link sharing the blob, `documents.file_id`); search by name; `ContentStore`, the upload's storage shared with documents |
| | `PreviewRenderer` (FR-FILE-007) | PDF, images, text, audio and video served as they are; HTML, Office, e-book and mail converted once through the parsers to a page of escaped text, kept by the content's hash |
| | `UrlImporter` (FR-ING-001) | Fetches a URL through the SSRF-guarded client (`SsrfGuard`, redirects capped) with size and type limits, stores it content-addressed, and creates a file and documents |
| | Endpoints `/files` (list and search, upload), `/files/{id}` (read, rename, delete), `/files/{id}/content`, `/files/{id}/preview`, `/files:import`, `/files:move`, `/files:delete`, `/files:link`, `/folders`; `/datasets/{id}/edits`; `ChunkView.Positions` | |
| `prismrag-web/src/features/files` | `FileBrowserPage` | Breadcrumbs, folder list, drag-and-drop and folder upload, URL import, batch move and delete, link-to-datasets dialog, preview pane |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Knowledge.Tests` | `FileManagerTests` | Component | folder tree operations with breadcrumbs · move into own descendant rejected · folder upload keeps its tree · link to two datasets → two documents, one blob · delete file unlinks and deletes its documents · blob survives while referenced · name search · viewer reads but does not change |
| | `PreviewTests` | Component | text shown as it is · Office and HTML converted, without the HTML's markup, the conversion kept |
| | `ImportFromUrlTests` | Component | public URL imported as a file and a document · private, loopback and metadata addresses rejected · redirect to a private address rejected · oversize response aborted · disallowed content type rejected · failing server reported |
| `prismrag-web` (Vitest) | `PdfViewerTests` | Unit (PDF library mocked) | only pages near the viewport render · boxes scaled correctly at several zoom levels · click inside a box reports its chunk · `scrollTo` brings the page into view |
| | `SourceViewerTests` | Unit | selecting a chunk scrolls to its scaled box · region click selects the owning chunk · text-match fallback for formats without positions |
| | `ChunkViewerPageTests` | Unit | edit saves and updates the list · disable toggles · add and delete · re-parse warning lists edited count · parsed view |
| | `DatasetSettingsPageTests` (extended) | Unit | template help and options shown per template · turning OCR off requires vision enhancement · extractor switches independent · column roles editor · apply-to-existing warning |
| | `MetadataPageTests` | Unit | field catalogue · bulk set and remove · add, rename, delete |
| | `FileBrowserPageTests` | Unit | breadcrumb navigation · batch selection actions · link dialog · preview and import |
| `PrismRag.UI.E2E` | `JourneyJ2Tests` | UI | journey J2 with the host's parsers: parsed view, chunk edit, chunking change applied after the warning, the new chunks in place |
| | `ViewerPerformanceTests` | UI | 500-page PDF: first page and chunk list within 2 s (the median of five openings after one that warms up) |

**Coverage:** web group thresholds; Knowledge core thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 1 holds.

---

### WP-5.13 — Qdrant search plugin and index migration tools

**Requirements:** FR-EXT-003, 008; NFR-SCALE-003; E2-5 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Plugins.Search.Qdrant` | `QdrantSearchIndexProvider`, `QdrantSearchIndex` | Collection per dimension, its fields in the collection's metadata; workspace as tenant payload key with a graph per workspace; payload indexes for the scope fields and the keyword, number, boolean and date-time fields; dense vectors, and one sparse vector of the text fields analysed by the platform's analysers in the record's language, weighted as the PostgreSQL store ranks; a share of the terms matched by Qdrant within 10,000 combinations of it and counted by the plugin past them (D-R1-94); both legs fetched and fused by the plugin, as the reference fuses; rank features by the plugin; regex and highlighting by platform fallback; capability declaration accordingly (design 03 §6) |
| | `QdrantFilterTranslator`, `RecordFilter` | `Filter` → store filter conditions; a suffix or a range over text, which Qdrant cannot test, widened and tested again on the records read back |
| | `LexicalEncoder`, `PayloadCodec`, `CollectionLayout` | The sparse vectors and phrase checks; payload values typed by the fields; point ids, metadata and payload indexes |
| `PrismRag.Cli` + `PrismRag.Ingestion` | `admin search migrate --target`, `admin search verify`, `admin search rebuild`, `dataset reembed` | Design 03 §13.1: operations of `/api/v1/admin/search/…` and `/api/v1/datasets/{id}/reembed`, run by one maintenance job of the ingestion queue; collections from the same specs; a scan → upsert copy, resumable dataset by dataset (`search_migrations`); per-dataset counts and samples read back by id; a rebuild first removes, dataset by dataset, the records of documents that no longer exist and, of documents without a run, those of generations other than the active one (D-R1-06) |
| `PrismRag.Ingestion` | `SearchMaintenance.RebuildAsync` | Starts an ingestion run with the trigger `rebuild` for every document, which reads the stored stage results and the embedding cache and applies the manual changes again |
| | `SearchMaintenance.ReembedAsync` (FR-DS-004) | Rebuilds every vector of a dataset with a new embedding model as a tracked operation, from the chunks of each document's active generation; search keeps using the old vectors until the dataset's model and the documents switch, in one transaction (`IDocumentLifecycle.SwitchEmbeddingModelAsync`) |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `QdrantSearchIndexConformance` | Conformance (container) | derives `TCK-SEARCH`; capability-masked runs prove fallbacks |
| `QdrantFilterTranslatorTests`, `RecordFilterTests`, `PayloadCodecTests`, `LexicalEncoderTests`, `CollectionLayoutTests` | Unit | every operator; nested logic; the widened tests; the payload round trip; weights, forms and phrases |
| `QdrantStoreTests` | Integration (container) | the filters Qdrant cannot run, on every path · patches in place and by rewriting · a Euclidean collection · facets without an index · refusals · the plugin's registration and health check |
| `SearchMigrationTests` | Integration | PostgreSQL → Qdrant copy preserves record counts and vectors · interrupted migration resumes from cursor · verify detects a seeded mismatch, in the counts and in the samples · a target that is not another store is refused |
| `IndexRebuildTests` | Integration | dropped collection rebuilt from blobs and cache with zero embedding calls on cache hit · manual overrides re-applied · on Qdrant, the records a delete missed (a removed document's, a replaced or abandoned generation's) are removed and no longer retrieved (D-R1-06) |
| `ReembedDatasetTests` | Integration | search answers from old vectors throughout · every document and the dataset switch at once, to another width or the same · progress reported on the operation · the dataset parses nothing meanwhile · failure mid-way leaves a consistent, resumable state |
| `SearchCommandTests` | Component | the CLI follows the operations to their results · a target that is not another store is refused |
| `SearchMaintenanceUnitTests` | Unit | the sample comparison · the model and target checks |
| `EndToEndOnQdrantTests` | E2E (nightly) | the full end-to-end suite passes with `SearchIndex:Provider=qdrant` |
| `EvaluationOnQdrantTests` | Eval (nightly) | evaluation metrics within 0.02 of the PostgreSQL baseline |

**Coverage:** plugin ≥ 80 % line · **Verify:** `test-conformance`, `test-integration`, nightly: `test-e2e` and `test-eval -Project qdrant`

**Done when:** exit criterion 5 holds. *Parallel track:* `search.elasticsearch` and `search.opensearch` follow the same work package shape.

---

### WP-5.14 — CJK analyser and R2 release checks

**Requirements:** FR-IDX-006 (CJK); E2-1…E2-5 · **Size:** M

**Code**

| Item | Content |
|---|---|
| `PrismRag.Plugins.Analysis.Cjk` | `CjkTextAnalyzer` (plugin `analysis.cjk`): Chinese segmented along the most probable route through the words of the jieba dictionary (no model of unknown words), traditional-to-simplified folding from the OpenCC character table, Fine mode adding the two- and three-character words inside a longer one; overlapping character pairs for Japanese, Korean and kana or hangul runs; Latin words in the same text folded and kept. The two data files are compiled in; no segmentation package (design 01, section 10) |
| PostgreSQL pre-analysed tokens | `search.postgres` writes the tokens of an analyser that serves a record's language under `_prismrag_tokens` when PostgreSQL has no text-search configuration for it, and its text columns read them; plugin schema step `20261130_pre_analysed` (design 02, section 5.2) |
| Evaluation corpus extension | `tests/fixtures/corpus-cjk`: eight Chinese, traditional-Chinese and mixed-language documents and twelve retrieval cases; the suite `cjk` (`language` `zh`, PostgreSQL search store), nightly, with its baseline |
| `deploy/compose/standard/` (first version) | API and worker in containers of their own, PostgreSQL, a shared blob volume, the `layout` profile (the model pack's installation job) and the `qdrant` profile — document 13, section 4. Object storage is WP-8.11's `s3` profile, on the S3 plugin of WP-9.6 |
| Images and health | `prismrag/worker` and `prismrag/cli` in `./build.ps1 images`; `PrismRag.Worker --healthcheck` (`HealthCheckCommand` moved to `PrismRag.ServiceDefaults`); a container image carries the native libraries of its one platform only |
| R2 release check | `./build.ps1 release-check` checks that each R2 exit criterion has the tests that demonstrate it and that each of the twelve templates has three golden documents |
| R2 documentation | Parsing modes, model pack installation (with the Compose `layout` profile), template guide, chunk editing; CJK analysis in the retrieval guide; the deployment profiles page |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `CjkAnalyzerConformance`, `CjkTextAnalyzerTests` | Conformance, Unit | segmentation fixtures · traditional and simplified forms match · mixed Latin and CJK text · offsets · pairs for Japanese and Korean · Fine mode · the plugin's registration |
| `PreAnalysisTests` | Integration | a Chinese term matches the tokens of Chinese text, which are never returned, and a new text drops them · a collection made before the second schema step reads the tokens once the step has run |
| `CjkRetrievalTests` | Integration | a Chinese query without spaces matches Chinese content on each search plugin |
| `ComposeStandardSmokeTests` | E2E (nightly) | the standard profile with a separate worker reaches healthy; ingestion runs in the worker container; the `layout` job installs the pack, which the worker parses with; the `qdrant` profile serves search |
| Release checks | — | J2 journey; layout quality gate; template golden coverage; crash-isolation test; Qdrant conformance and end-to-end; all gates |

**Verify:** `./build.ps1 ci-pr`, `./build.ps1 ci-nightly`, `./build.ps1 release-check`

**Done when:** all R2 exit criteria in the product roadmap hold on the release commit.
