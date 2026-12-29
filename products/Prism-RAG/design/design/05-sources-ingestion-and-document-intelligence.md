# 05 — Sources, Ingestion and Document Intelligence

How content gets in and is understood. Parsing, layout analysis, chunking, enrichment, embedding and indexing are the platform's, specified in its ingestion design (`docs/design/05-ingestion-and-document-intelligence.md` of the platform, at the tag `prism-rag-platform-fixed-point`), and are not changed. What changes is what drives them: a stage runner under a template, in place of a canvas compiled to a workflow.

## 1. Stages

![The stages of ingestion](images/ingestion-stages.svg)

| Stage | Reads → writes | Key | Port | State |
|---|---|---|---|---|
| `parse` | The blob → `ParsedDocument`, images | Blob hash, parser id and version, options hash | `IDocumentParser`, `ILayoutAnalyzer` | Stays |
| `chunk` | `ParsedDocument` → chunks | Parsed hash, chunker id and version, options hash | `IChunker` | Stays |
| `enrich` | Chunks → chunks with fields | For each chunk: content hash, enricher, skill version, model | `IChunkEnricher` | Stays; the prompt comes from a skill |
| `extract` | Chunks → metadata, records, graph contributions, claims | Selected-content hash, template identity, model | — | New |
| `compile` | Chunks → document-scope artifacts and records; backlog items | Chunks hash, template identity, model | `IKnowledgeCompiler` | Stays |
| `embed` | Chunks and records → vectors | For each text: model, text hash | `IEmbeddingGenerator` from Prism Gateway | Changed: its own stage; it was inside the indexer |
| `index` | Records and vectors → a new generation, activated | Record identifier | `ISearchIndex` | Stays |

`extract` runs after `enrich` so that an extraction can read enriched fields, and before `compile` so that a compiler can use what was extracted. `embed` is split from `index` so that a rebuild of the index can skip it and a re-embedding can skip everything before it.

## 2. The stage runner

The platform runs a pipeline as a compiled canvas on a workflow host, and keeps each stage's result in the blob store under a key of its inputs. The second mechanism alone is enough, and the first is removed.

```
RunAsync(run):
    config  = effective configuration: the matched template, resolved, with the document's overrides   → config_hash
    handoff = { document, generation, config_hash, source }
    for stage in [parse, chunk, enrich, extract, compile, embed, index] where the template has it:
        if run.cancel_requested: stop, abandon the generation
        key = StageKey(stage, handoff, config)
        if a result exists for key:  handoff = handoff + that result;  record the stage as skipped;  continue
        record the stage as running;  publish progress
        result = stage plugin(handoff, config[stage])            // with the retry policy for transient port failures
        store result under key;  handoff = handoff + result
        record the stage as succeeded, with duration, counters and warnings;  publish progress
    record the run as succeeded;  publish ingestion.document_ingested
```

| Topic | Design | State |
|---|---|---|
| Where it runs | `IngestionWorker`, role `ingestion`, leases jobs of the queue `ingestion` with the tenant as the fair-share key | Stays |
| Durability | The job's lease, renewed on a timer. A lost worker's job is delivered again, and the runner skips to the first stage without a result | Changed: no checkpoint of a workflow |
| The hand-off | `StageHandoff`: the document, the generation, the configuration hash, the source, and the blob keys and hashes of the parsed document and the chunks, with counters and warnings. It is rebuilt from stage results on a resume, so it is not stored | Changed: it was workflow state |
| Retry | A stage that fails with a transient port failure is retried with backoff, three times by default. Then the job is abandoned for redelivery, up to five attempts, then dead-lettered | Stays |
| A permanent failure | The run fails with a message that names the stage. The previous generation stays active | Stays |
| Cancellation | The run's flag, read before each stage and every five seconds inside one, and the stage's cancellation token | Changed: no workflow to stop |
| Progress | Each change of a run takes a new `version` and is published as `ingestion.progress`. `GET /datasets/{id}/events` is a resumable event stream of a dataset's runs | Stays |
| Fairness and concurrency | One run for each worker process by default; parallel pages in layout analysis and enrichment batches are bounded; jobs are leased round-robin across tenants | Stays |
| What is deleted | `IWorkflowRunService` in ingestion, the pipeline node executors, the hand-off in workflow state, `ingestion_runs.workflow_run_id` | — |

A run's stages are visible in `ingestion_stage_runs`, as today. They are not visible in Prism AI Workflow's run list, which never showed an installation's ingestion in a released version.

## 3. Triggers

| Trigger | Starts a run for | State |
|---|---|---|
| An upload with automatic parsing; a manual parse | The documents | Stays |
| A connector sync | New and changed items | Stays |
| `documents:reapply`, after a change of pinned templates | The documents whose effective configuration hash changed | Changed: was "apply configuration to documents" |
| An index rebuild | Every document, `index` only; with a re-embedding, `embed` and `index` | Stays |
| A template test | A sample, with a sink in place of `index` | Changed: was a pipeline test |

`IIngestionService.StartAsync(dataset, documents, trigger)` creates one run for each document and one job for each run, through the outbox in one transaction. A document that already has a run in progress is refused.

## 4. Parsing

Unchanged. In brief, for a reader who starts here:

| Topic | Design |
|---|---|
| The model | `ParsedDocument`, schema version 1: information about the file, ordered blocks, an outline, images, warnings. A block has an order, a position (page and bounding box in page points) and a language. Block types: heading, paragraph, list item, table, figure, formula, code, header and footer, media segment, record |
| Selection | By the template's `parse.parser`, or `auto`: the first parser whose `CanParse` accepts the file and the options |
| Isolation | In process, for managed parsers; the parser host, for native ones; remote, for a parser service |
| The parser host | A child process, addressed with length-prefixed JSON over its standard streams, with files passed through a private directory. A pool of two by default, each with a time limit of 10 minutes and a memory limit of 2 GiB, recycled after 50 documents. A second crash on the same input is a permanent failure |
| PDF | Plain text; layout-aware (layout, reading order, tables and recognition on ONNX models, on a CPU); through a vision model; or a remote service |
| The model pack | Installed by `prism-rag admin models install`, verified by a manifest of hashes |
| Media and images | Audio and video through a transcription model; images through a chat model that accepts images, obtained from Prism Gateway. Transcription models are not served by the gateway yet, and are reached by the media parser's own factory |

## 5. Chunking, enrichment, embedding, indexing

Unchanged in algorithm. The as-built design, sections 8 to 11, is the reference for: the token and title chunkers; the template chunkers; chunk identity; parent and child chunks; the enrichers and their batching; the embedded text and the title blend; the generation protocol.

| What changes | How |
|---|---|
| Where settings come from | The stage's section of the resolved template, in place of the dataset's `ParsingMode` |
| An enricher's prompt | The instructions of the skill the stage names, or the built-in skill of that enricher. The placeholders of the stored prompts stay |
| The metadata enricher | Becomes the built-in extraction template `builtin/metadata-fields`, whose schema is built from the fields a dataset defines |
| Embedding | A stage of its own. It embeds chunks and the records that `extract` and `compile` added |
| The model | From Prism Gateway, with the feature `ingestion.embed` and the background lane. The gateway's rate limiter governs throughput |
| Records added by `extract` | Join the generation with the document's chunks, and are replaced with it |

## 6. Limits and failure

| Condition | Behaviour | State |
|---|---|---|
| A transient provider or store error | The stage is retried; then the job is redelivered; then dead-lettered | Stays |
| A corrupt file, unsupported content, a second parser crash | The run fails, with the stage named | Stays |
| A budget exceeded: pages, images, tokens, time | The excess is skipped with a warning | Stays; the budget may come from the template |
| A rate limit | The gateway waits, on the background lane. Counted in stage time, not as a failure | Stays |
| A quota of the tenant in Prism Gateway is spent | The stage fails with the gateway's code, which is not retried. The run fails and can be retried later | Changed |
| A limit of the tenant in Prism-RAG: documents, storage | Refused before the run is created | Stays |
| A document deleted in mid-run | The run is cancelled and its partial generation removed | Stays |
| An extraction that returns an invalid result | By the template's `onInvalid` | New |

## 7. Sources

The Connectors module is unchanged.

| Topic | Design |
|---|---|
| A data source | A connector identifier, settings, an authentication method (none, API key, basic, OAuth, service account) and a credential held by reference in the secret store |
| A link | Joins a source to a dataset, with a scope, a schedule (30 minutes by default, 5 at least), a prune schedule (a day by default), and whether new documents are parsed automatically |
| A sync run | `IDataSourceConnector.SyncAsync` yields batches. Each item is upserted as a document through `IDocumentSink`, its fingerprint is stored in `source_items`, and the cursor is saved as the run's checkpoint after each batch. A resumed sync starts at the checkpoint |
| Change detection | By the fingerprint a connector reports: a version, or a modification time and length |
| Prune | A full `EnumerateAsync` under a new snapshot identifier. An item not seen is removed. An incomplete listing removes nothing. A removal of more than 30 % of a link's documents waits for confirmation |
| Access lists | Where a connector has the `Permissions` capability, an item's allowed principals (`user:<email>`, `group:<id or name>`, `domain:<domain>`, `anyone`) are mapped to principals and stored on the document. `user:` and `group:` go through `IPrincipalDirectory`, a host interface whose default passes the source's own names through; `anyone` and the tenant's own domains open the document; any other domain, and a principal the directory returns nothing for, grants nobody and is counted on the sync run as unmapped |
| Connectors | Thirteen: `google-drive`, `sharepoint`, `onedrive`, `confluence`, `notion`, `s3`, `azure-blob`, `gcs`, `webdav`, `sitemap`, `rss`, `rest`, `github` |
| Outbound calls | Through the guarded HTTP client |
| The scheduler | Role `scheduler`, leased, polls every 30 seconds for links that are due |

## 8. Uploads

| Topic | Design | State |
|---|---|---|
| Streaming | To the blob store, hashing as it goes. Memory does not grow with the file | Stays |
| Resumable | An upload session with parts | Stays |
| Limits | 1 GiB a file and 32 files a request by default; for an archive, 10,000 entries, 2 GiB expanded, a ratio of 200 and a nesting of 3; 100 million pixels an image | Stays |
| Scanning | Where a scanner is configured, before a file is accepted. A threat quarantines the file. An unavailable scanner refuses or accepts by the configured failure mode, closed by default | Stays |
| URL import | Fetches through the outbound guard, with a time limit of 60 seconds and at most 5 redirects | Stays |

## 9. Index maintenance

Operations of the Ingestion module, each resumable and reported as an operation resource. Unchanged, but for `search.migrate_schema` (C7.2).

| Operation | Does |
|---|---|
| `search.migrate` | Copies every record to another search provider, dataset by dataset, then switches |
| `search.migrate_schema` | Brings every collection of the store the hosts use to the record schema of the build (`prism-rag admin search migrate --schema`): adds the fields in place where the store can, and otherwise rebuilds the collection from its own records through `next_{name}`; run with ingestion stopped. Its result names each collection with `altered`, `current` or `rebuilt` and the records copied ([L03](../low-level-design/L03-search-index-and-storage.md), section 3) |
| `search.verify` | Compares the store with the active generations, and reports what differs |
| `search.rebuild` | Re-indexes from stage results |
| `dataset.reembed` | Embeds with a new model into the collection of its dimension, then switches the dataset |
| `storage.migrate` | Copies blobs to another blob provider |

## 10. Telemetry

| Signal | Meaning |
|---|---|
| `prism.rag.ingestion.runs` | By outcome, trigger and template |
| `prism.rag.ingestion.stage.duration` | By stage and plugin |
| `prism.rag.ingestion.stage.skipped` | Stages found already done |
| `prism.rag.ingestion.lag` | Age of the oldest queued run |
| `prism.rag.ingestion.cache.hits` | By cache: embedding, enrichment, extraction |
| `prism.rag.extraction.invalid` | By template and what happened: repaired, dropped, failed |
| `prism.rag.parser.host.restarts` | Faults of the parser host |
| `prism.rag.sync.items` | By link and outcome |

A run is one trace: the job's span, a span for each stage, and under each the model and store calls. The trace context is in the job's envelope, so that a redelivered job continues the same trace.
