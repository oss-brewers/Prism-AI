# Ingestion pipeline

**Level:** Intermediate → Advanced · **Status:** Designed — arrives with Phase 3 (WP-3.1 to WP-3.13, release R1), with layout-aware parsing and enrichment in Phase 5 (R2) and knowledge compilation in Phase 7 (R4). What exists today is the foundation it stands on: the parser, chunker, enricher and compiler contracts, the parsed-document model and its serialiser, deterministic chunk ids, the blob key layout, the PostgreSQL job queue and the job worker

## In short

Ingestion turns an uploaded file into searchable knowledge. The file is **parsed** into a structured document, **chunked** into passages, optionally **enriched** (keywords, questions, summaries), **embedded** as vectors and **indexed** into the search store under a new *generation*, which is then switched on in one step so a document is never half-indexed. Every stage is keyed by its inputs and stores its result durably, so a retry or a resumed run skips work already done. A pipeline is an Agent Framework workflow, just like an agent.

## The stages

```mermaid
flowchart LR
    SRC[Source file<br/>blob handle] --> P[Parse]
    P -->|ParsedDocument handle| C[Chunk]
    C -->|chunk set handle| E[Enrich<br/>optional]
    E --> K[Compile<br/>optional, document level]
    K --> M[Embed]
    M --> I[Index<br/>new generation]
    I --> A[Activate<br/>atomic switch]
    A --> G[Retire old generation]
    A -.DocumentIngested.-> DS[Dataset-level compilation<br/>in the background]
```

| Stage | Input → output | Idempotency key | Result |
|---|---|---|---|
| Parse | blob → `ParsedDocument` | blob hash + parser id and version + options hash | `ws/{ws}/doc/{doc}/gen/{n}/parsed.json.zst`, images |
| Chunk | `ParsedDocument` → chunks | parsed hash + chunker id and version + options hash | `…/gen/{n}/chunks.jsonl.zst` |
| Enrich | chunks → chunks with fields | per chunk: content hash + enricher + prompt hash + model | the same file, rewritten |
| Compile (document) | chunks → artefacts, extra records | chunks hash + template hash + model | `artifacts` rows, extra records |
| Embed | chunks → vectors | per text: model key + text hash | `embedding_cache` |
| Index | chunks + vectors → records | the deterministic record id | search index, generation *n* |
| Activate, retire | switch generation | (document, generation) | `documents` row |

Re-parsing unchanged content with unchanged settings therefore does no model work (FR-ING-012).

## Runs and workers

`IIngestionService.StartAsync(documentIds, options)` creates one `ingestion_runs` row per document (refusing a document that already has a non-terminal run), sets the document `Queued` and enqueues one job per run, all through the outbox in one transaction. Triggers are an upload with auto-parse, a manual *Parse*, *apply configuration to documents*, a connector sync, and `prismrag admin search rebuild` (embed and index stages only).

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running: worker leases job
    Running --> Running: stage completes, next stage
    Running --> Succeeded: generation activated
    Running --> Failed: stage failed after retries
    Running --> Cancelled: cancel requested
    Queued --> Cancelled: cancel requested
    Failed --> Queued: retry (resumes at the failed stage)
    Running --> Queued: worker lost, lease expired
```

A failed or cancelled run leaves the previous active generation untouched and searchable (FR-ING-004).

The `IngestionWorker` (host role `ingestion`) leases jobs from the queue `ingestion` with the workspace as fair-share key. For each job it opens the workspace scope from the envelope and restores the trace context, loads the effective configuration (dataset parsing settings merged with document overrides) and its `config_hash`, resolves the pipeline (a built-in one or a pinned `pipeline_versions` row), compiles it with `CanvasCompiler` and runs it through `IWorkflowRunService` with a checkpoint manager, projects workflow events to stage rows, progress and the user-visible log, renews its lease, checks for cancellation at least every 5 seconds, and finally completes, abandons with back-off, or dead-letters the job.

**Available now:** the queue (`queue.postgres`), the job worker framework in `PrismRag.Infrastructure/Jobs`, and the Development worker serving queue `ingestion` with concurrency 1. The ingestion module and its worker arrive with WP-3.10.

| Control | Default |
|---|---|
| Parallel ingestion runs | 1 per worker process (`Concurrency:ingestion`) |
| Parallel pages in layout analysis | 2 per worker process |
| Embedding concurrency | bounded by the model instance's rate limit |
| Enrichment concurrency | 4 batches per run |
| Fairness | round-robin across workspaces with ready jobs (the queue's fair-share lease) |

## Pipelines are workflows

A pipeline is a canvas document of kind `pipeline` compiled to an Agent Framework workflow by the same compiler as agents (ADR-009, ADR-010). Stage executors pass **handles**, never content, which keeps checkpoints small:

```csharp
// Design sketch (design 05 §3)
public sealed record StageHandoff(
    DocumentId Document, int Generation,
    BlobRef? Parsed, BlobRef? Chunks,
    StageCounters Counters, IReadOnlyList<StageWarning> Warnings);
```

| Pipeline node | Does | Port |
|---|---|---|
| Begin | Loads the source blob reference; creates the target generation (`building`) | — |
| Parser | Selects a parser and runs it in its isolation mode | `IDocumentParser`, `ILayoutAnalyzer` |
| Token chunker, Title chunker, template chunker | Streams chunks to the chunk file | `IChunker` |
| Transformer | Runs enabled enrichers over batches | `IChunkEnricher` |
| Compiler | Runs document-scope compilers; queues dataset-scope work | `IKnowledgeCompiler` |
| Indexer | Embeds, upserts the new generation, activates, retires the old | `IEmbeddingGenerator`, `ISearchIndex` |

Built-in pipelines exist per template (`general`, `qa`, `manual`, `table`, `paper`, `book`, `laws`, `presentation`, `picture`, `one`, `audio`, `email`), read-only and versioned with the product. A **test run** replaces the Indexer by a sink that returns stage outputs without touching the dataset. Custom pipelines arrive with WP-6.13 (R3).

## Parsing

### The parsed-document model

Every parser returns a `ParsedDocument`; every chunker consumes one (ADR-019). It exists in code today ([`ParsedDocument.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Documents/ParsedDocument.cs)):

| Part | Content |
|---|---|
| `Info` (`DocumentInfo`) | Title, author, language, page count, source format, parser id and version |
| `Blocks` | In reading order. Each `Block` has `Order`, an optional `Position` (page index and bounding box in page points; null for flow formats) and `Language`. Kinds: `HeadingBlock`, `ParagraphBlock`, `ListItemBlock`, `TableBlock` (HTML and cells), `FigureBlock`, `FormulaBlock`, `CodeBlock` (with `CodeLanguage`), `HeaderFooterBlock`, `MediaSegmentBlock`, `RecordBlock` |
| `Outline`, `Images`, `Warnings` | Navigation, extracted images, stage warnings |

`ParsedDocumentSerializer` is the one place that writes and reads the JSON form: `schemaVersion` (currently 1) first, a `type` discriminator per block (`heading`, `paragraph`, `listItem`, `table`, `figure`, `formula`, `code`, `headerFooter`, `mediaSegment`, `record`), source-generated metadata so it works in a trimmed host.

### Selection and isolation

A parser is chosen by the first rule that applies: an explicit parser id in the document override or dataset configuration; the template's preferred parser; the default for the media type, sniffed from content rather than trusted from the extension. `GET /catalog/parsers` lists descriptors and availability.

| `IsolationMode` | Used by | Mechanism |
|---|---|---|
| `InProcess` | Pure managed parsers: text, Markdown, HTML, JSON, CSV, OpenXML, email, EPUB | Direct call with a time limit |
| `ParserHost` | PDF rendering, ONNX layout analysis, legacy Office through native libraries | A supervised child process |
| `Remote` | Document-intelligence services, vision-model parsing | HTTP through the resilience pipeline |

### The parser host

*Designed — WP-5.1 (R2); ADR-012.* `PrismRag.ParserHost` is a console host that loads the same parser plugins. The worker keeps a pool of these processes.

| Aspect | Design |
|---|---|
| Protocol | Length-prefixed JSON over standard input and output. Requests `parse`, `analyze-page`, `ping`, `shutdown`; replies `progress`, `result`, `error`; standard error captured as diagnostics |
| Data | The worker downloads the blob to a private temporary directory and passes paths; results are written there and uploaded by the worker. No large payload crosses the pipe |
| Limits | Per-request time limit; memory limit (runtime hard heap limit plus a resident-set watchdog); maximum pages and pixels per page |
| Faults | A crash, hang or limit breach kills the process and fails the request: `TransientPortException` the first time, `PermanentPortException` the second time for the same input; a fresh process starts |
| Hygiene | Processes recycled after a number of documents; temporary directories removed after each request; inference sessions unloaded when idle |

### PDF

| Mode | Engine | Arrives with |
|---|---|---|
| Plain text | PdfPig text with glyph positions, heading heuristics, outline from bookmarks; no native code | WP-3.8 (R1) |
| Layout-aware | Render (PDFium, 200 DPI default), layout detection, text lines (embedded text or OCR), tables by a structure model, reading order across columns, paragraphs, figures and captions, cross-page merging, header, footer and contents removal, headings | WP-5.3 (R2) |
| Vision model | Each page image sent to a vision chat model | WP-5.6 |
| Remote service | A document-intelligence plugin | WP-5.6 |

The layout-aware mode runs on a replaceable **model pack** of four ONNX models (layout, text detection, text recognition, table structure) loaded by `layout.onnx` (`ILayoutAnalyzer`, WP-5.2), installed by `prismrag admin models install` into `platform/models/{pack}/` and verified by checksum. The pipeline was prototyped in WP-0.9, whose report is in review ([`spikes/layout`](../../spikes/layout)). The fourteen steps and their thresholds are in [design 05 §6.2](../../../design/05-ingestion-and-document-intelligence.md#62-layout-aware-pipeline).

## Chunking

Chunkers emit a stream of `Chunk`s ([`DocumentProcessing.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Documents/DocumentProcessing.cs)): `Id`, `Kind` (`ChunkKind`: text, table, figure, child, question-answer, record, slide, whole), `Ordinal`, `Text` (shown and cited), `IndexText` (embedded and searched when it differs), `ParentId`, `HeadingPath`, `Positions`, `Pages`, `ImageId`, `TokenCount`, `Fields`.

A chunk id is deterministic and exists in code: `Chunk.ComputeId(document, kind, ordinal, text)` = the first 26 characters of base32(SHA-256(document id | kind | ordinal | SHA-256(text))), with the kind under a fixed name (`text`, `table`, `figure`, `child`, `qa`, `record`, `slide`, `whole`) so that renaming an enum member never changes an id.

**Token chunker** (WP-3.9): linearise blocks (tables, figures, formulas and code are atomic); split text at the configured delimiters; merge pieces while `tokens(current) + tokens(piece) ≤ chunkSize`; overlap *p* % by carrying trailing whole pieces up to `p × chunkSize` tokens; emit an atomic block alone, adding up to *W* tokens of surrounding text to `IndexText` with a context window; emit an oversized piece alone, hard-splitting only beyond the embedding model's input limit; with parent-child, embed and search the children and keep the parent for display.

**Title chunker** (WP-5.7): find headings (from the parser, or by the best-matching rule set of regular expressions), build the section tree, then either *hierarchy* mode (each section at level *L* is a chunk, prefixed with its heading path joined by ` > `) or *group* mode (adjacent sections merged within the token limit).

**Template chunkers** (WP-5.8) map each template to a strategy: Q&A rows, one record chunk per table row with column roles, one slide chunk per page, transcript segments with times, and so on ([design 05 §8.3](../../../design/05-ingestion-and-document-intelligence.md#83-template-chunkers)).

## Enrichment, embedding and indexing

**Enrichment** (WP-5.9, R2) runs `IChunkEnricher`s over batches (default 16 chunks): keywords and questions by one structured-output call per batch, a contextual summary per chunk, tags by nearest tagged examples with a model fallback, document metadata by a schema built from the configured fields. Every call is cached by content hash, prompt hash and model; a failure is a warning unless the stage is required.

**Embedding** (WP-3.12): choose the text per chunk (`IndexText ?? Text` by default, or questions, summary or a combination), batch by token budget preserving order, look up the embedding cache, then blend with the title vector:

> `vector = normalize((1 − w) · v_text + w · v_title)` with filename weight *w* (default 0.1)

**Indexing** (WP-3.12) follows the generation protocol of [Domain and data](domain-and-data.md#search-index-and-index-generations): join the transition set and wait the guard delay; re-apply manual *add* overrides; upsert in batches of 500; in one transaction set `active_generation = n`, mark *n* active and *n − 1* retiring, update statistics and write `DocumentIngested` to the outbox; delete generation *n − 1*; wait and leave the transition set. A failure before the switch deletes the partial generation.

## Failure handling

| Condition | Behaviour |
|---|---|
| Transient provider or store error | Stage retried with exponential back-off (3 attempts), then the job is abandoned for redelivery, then dead-lettered |
| Permanent error (corrupt file, unsupported content, parser crash twice) | Run fails with a message naming the stage; no retry |
| Image, page or size budgets exceeded | Excess skipped, warning recorded, run continues |
| Rate limiting | Waits in the gateway; not a failure |
| Worker lost | Lease expires; another worker resumes from the last workflow checkpoint and the stage's durable result |
| Document deleted mid-run | Run cancelled; partial generation removed |
| Quota exceeded | Fails before work starts |

## Knowledge compilation and connector sync

**Compilation** (Phase 7, R4) builds artefacts over chunks: at document scope inside the run, at dataset scope in the background (host role `compilation`) from a `compile_backlog` filled by `DocumentIngested` and `DocumentDeleted` events, after a quiet period (60 s). Compilers (`compilation.builtin`): tree (clustering and summaries, optional claims), page index, mind map, graph (entities and relations, merged incrementally), timeline, wiki (pages rewritten from per-document contributions), skills. Summary, wiki and claim records are searchable like chunks, distinguished by `kind`.

**Connector sync** (Phase 8, R4): the scheduler enqueues one sync job per link (deduplicated); the sync worker takes a link lease, calls `SyncAsync` with the saved cursor, compares fingerprints with `source_items`, fetches only new or changed items, stores blobs, upserts documents, starts ingestion, and saves the checkpoint with the item rows after every batch. Pruning uses `EnumerateAsync` and refuses to delete when the listing is incomplete, pausing for confirmation above 30 % removal. `ThrottledPortException` pauses without spending a retry.

## Related

- [Domain and data](domain-and-data.md) (blob layout, index generations), [Retrieval pipeline](retrieval-pipeline.md), [AI runtime](ai-runtime.md) (canvas compilation, run service)
- [Extending: port reference](../extending/port-reference.md) (parser, layout analyser, chunker, enricher, compiler, connector ports)
- [Guide: datasets and documents](../guide/datasets-and-documents.md), [parsing and chunking](../guide/parsing-and-chunking.md), [enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md), [data sources and channels](../guide/data-sources-and-channels.md)
- Specification: [design 05 — Ingestion and document intelligence](../../../design/05-ingestion-and-document-intelligence.md); ADR-009, ADR-011, ADR-012, ADR-019, ADR-021; [implementation phase 3](../../../implementation/04-phase-3-knowledge-and-ingestion.md), [phase 5](../../../implementation/06-phase-5-document-intelligence.md)
