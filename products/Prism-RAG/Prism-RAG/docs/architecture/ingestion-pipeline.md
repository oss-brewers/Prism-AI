# Ingestion pipeline

**Level:** Intermediate → Advanced · **Status:** Built (phases C3 and C4: the stage runner under templates, the `extract` and `embed` stages); a template's stored-document and blob test samples are deferred to C7

## In short

Getting a document in is a fixed line of **stages**: parse, chunk, enrich, extract, compile, embed, index. Which stages run, with which plugins and settings, is decided by an **ingestion template**, a versioned document that the dataset pins. A **stage runner** executes the stages of one document in order as a job on the queue. Each stage's result is stored under a key made of its inputs, so a stage that already ran with the same inputs is found and skipped: a lost worker's job resumes at the first stage without a result, and a change of settings re-runs only what it affects. The run writes a new **generation** of the document and switches to it in one transaction, so a reader never sees half a document and a failed run leaves the old one searchable.

There is no workflow engine on this path. The platform compiled a pipeline canvas to a workflow on a run host; the stage results already held everything a checkpoint would, so the context layer keeps only them ([ADR-R03](decisions.md)).

## Templates choose the stages

A dataset pins an ordered list of ingestion template versions (`PUT /rag/v1/datasets/{id}/templates`). A document takes the first template whose `match` accepts it (media types, a glob over its folder path and name, metadata conditions); the last pin has no `match`. The template's `stages` section names each stage's plugin and options, its `models` the model targets, and its `budgets` the pages, images, tokens and minutes a run may use.

```yaml
template: prism.rag/1.0
kind: ingestion
name: builtin/general
stages:
  parse: { parser: auto }
  chunk: { chunker: token, chunkSize: 512, overlapPercent: 0, delimiters: "\n。！？.!?" }
  embed: { fields: [text], filenameWeight: 0.1 }
  index: {}
```

Thirteen built-in ingestion templates ship (`builtin/general`, `paper`, `book`, `laws`, `manual`, `presentation`, `qa`, `table`, `picture`, `email`, `audio`, `one` and `enriched`), upserted by the migrator with stable version numbers. A tenant writes its own, usually extending a built-in one. Writing templates is described in [Templates and skills](../guide/templates-and-skills.md); the engine (canonical form, identity, inheritance, validation codes `TPL-nnn`) in [L04](../../../design/low-level-design/L04-template-engine.md).

Since work package C7.1 a dataset has no parsing mode: `ParsingMode` left the contracts, the route `/catalog/parsing-modes` went, and a dataset takes ordered template pins, `builtin/general` when it names none. A database made before the baseline is not upgraded in place, so no parsing mode reaches the pipeline.

## The stages

| Stage | Reads → writes | Key | Port |
|---|---|---|---|
| `parse` | The blob → `ParsedDocument`, images | Blob hash, parser id and version, options hash | `IDocumentParser`, `ILayoutAnalyzer` |
| `chunk` | `ParsedDocument` → chunks | Parsed hash, chunker id and version, options hash | `IChunker` |
| `enrich` | Chunks → chunks with fields (keywords, questions, summary, tags) | For each chunk: content hash, enricher, skill version, model | `IChunkEnricher` |
| `extract` | Chunks → metadata, records, graph contributions, claims | Selected-content hash, template identity, model | Extraction templates |
| `compile` | Chunks → document-scope artifacts and records; backlog items for the dataset | Chunks hash, template identity, model | `IKnowledgeCompiler` |
| `embed` | Chunks and records → vectors | For each text: model, text hash | `IEmbeddingGenerator` from Prism Gateway |
| `index` | Records and vectors → a new generation, activated | Record identifier | `ISearchIndex` |

`extract` runs after `enrich` so that an extraction can read enriched fields, and before `compile` so that a compiler can use what was extracted. `embed` is a stage of its own so that an index rebuild can skip it and a re-embedding can skip everything before it.

**Extraction.** An extraction template has a scope (`chunk`, `document`, `dataset`, `message`), a skill or inline instructions, an input selection (`all`, `spread`, `first`, `outline`, `search`), an output target (`metadata`, `record`, `graph`, `claims`, `memory`, `artifact:<kind>`) with a JSON Schema, `map` and `validate` steps of supporting functions, and the functions the model may call in a bounded number of rounds. The prompt is assembled in a fixed order — the skill's instructions and the schema before the content, the content in delimited source blocks — so a document's text can never precede or become an instruction. An invalid result is repaired once, dropped or failed, by `onInvalid`. One `ExtractionRunner` serves the extract stage, the compilers and memory ([L06](../../../design/low-level-design/L06-extraction-functions-and-skills.md)).

**Enrichment.** An enricher's prompt is the instructions of the skill its stage names, or its built-in skill. Datasets' metadata fields are filled by the built-in extraction `builtin/metadata-fields`.

## The stage runner

```
RunAsync(run):
    config  = the matched template, resolved, with the document's overrides  → config_hash
    for stage in [parse, chunk, enrich, extract, compile, embed, index] where the template has it:
        if run.cancel_requested: stop; abandon the generation
        key = StageKey(stage, handoff, config)
        if a result exists for key: take it; record the stage as skipped; continue
        record the stage as running; publish progress
        result = the stage's plugin (with the retry policy for transient port failures)
        store result under key; record the stage as succeeded, with duration, counters and warnings
    record the run as succeeded; publish ingestion.document_ingested
```

| Topic | Design |
|---|---|
| Where it runs | `IngestionWorker`, role `ingestion`, leasing jobs of the queue `ingestion` with the tenant as the fair-share key |
| Durability | The job's lease, renewed on a timer. A lost worker's job is delivered again, and the runner skips to the first stage without a result |
| Retry | A stage that fails with a transient port failure is retried with backoff, three times by default; then the job is abandoned for redelivery, up to five attempts, then dead-lettered (listed at `GET /rag/v1/admin/jobs`) |
| A permanent failure | The run fails with a message that names the stage. The previous generation stays active |
| Cancellation | The run's flag, read before each stage and every five seconds inside one |
| Progress | Each change of a run takes a new `version` and is published as `ingestion.progress`; `GET /rag/v1/datasets/{id}/events` is a resumable event stream of a dataset's runs, with `ingestion.stage` events (`running`, `succeeded`, `skipped`, `failed`) |
| Fairness | One run for each worker process by default; jobs are leased round-robin across tenants; a tenant's concurrent runs are capped by its limits |

## Triggers

| Trigger | Starts a run for |
|---|---|
| An upload with automatic parsing; a manual parse (`documents:parse`) | The documents |
| A connector sync | New and changed items |
| `documents:reapply`, after a change of pinned templates | The documents whose effective configuration hash changed |
| An index rebuild | Every document, `index` only; with a re-embedding, `embed` and `index` |
| A template test (`POST /rag/v1/templates:test`) | A sample, with a sink in place of `index`, whose results are deleted afterwards |

## The parser host

Native parsing runs in `PrismRag.ParserHost`, a child process addressed with length-prefixed JSON over its standard streams, with files passed through a private directory. A pool of two for each ingestion worker by default, each with a time limit of 10 minutes and a memory limit of 2 GiB, recycled after 50 documents. A crash or hang kills and restarts the child; a second crash on the same input is a permanent failure, so a hostile or broken file fails alone. Layout analysis (reading order, tables, recognition on ONNX models, on a CPU) needs the model pack, installed by `prism-rag admin models install` and verified by a manifest of hashes.

## Limits and failure

| Condition | Behaviour |
|---|---|
| A transient provider or store error | The stage is retried; then the job is redelivered; then dead-lettered |
| A corrupt file, unsupported content, a second parser crash | The run fails, with the stage named |
| A budget exceeded: pages, images, tokens, time | The excess is skipped with a warning |
| A rate limit in Prism Gateway | The gateway waits, on the background lane; counted as stage time, not as a failure |
| The tenant's model quota in Prism Gateway is spent | The stage fails with the gateway's code, which is not retried; the run can be retried later |
| A tenant limit in Prism-RAG: documents, storage, chunks | Refused before the run is created (`quota.exceeded`) |
| A document deleted in mid-run | The run is cancelled and its partial generation removed |

## Compilation

Document-scope compilers (`tree`, `page_index`, `mind_map`, `timeline`) run in the ingestion run at the `compile` stage. Dataset-scope compilers (`graph`, `communities`, `wiki`, the navigation directory) run in the background, role `compilation`: the `compile` stage adds items to `compile_backlog`, and the scheduler, after a quiet period of 60 seconds, claims them under a lease for each dataset and kind and runs one compile run. The graph's entities and relations come from an extraction with the target `graph`, optionally under a domain **ontology** that limits the entity and relation types; entities and community reports are indexed as records of kind `entity` and `community`, and carry the access of the documents they rest on ([ADR-R12](decisions.md)). See [Enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md) and [design 06](../../../design/design/06-compiled-knowledge-and-memory.md).

## Connector sync

A data source is a connector (thirteen ship: `google-drive`, `sharepoint`, `onedrive`, `confluence`, `notion`, `s3`, `azure-blob`, `gcs`, `webdav`, `sitemap`, `rss`, `rest`, `github`) with settings and a credential held by reference in the secret store. A link joins a source to a dataset with a scope and a schedule; the `scheduler` role enqueues due links, and the `sync` role runs `connectors.sync` jobs that upsert items as documents and save a cursor after each batch. A connector with the permissions capability reports each item's readers, which become the document's access list through the host's `IPrincipalDirectory` ([Security model](security-model.md#document-access-lists)). Every outbound call passes the outbound guard. See [Data sources](../guide/data-sources.md).

## Uploads

Uploads are streamed to the blob store, hashing as they go, and are resumable through upload sessions with parts. Limits: 1 GiB a file and 32 files a request by default; for an archive, 10,000 entries, 2 GiB expanded, a ratio of 200 and a nesting of 3; 100 million pixels an image. Where a scanner is configured, a file is scanned before it is kept, a threat is quarantined, and an unavailable scanner fails closed by default. A URL import fetches through the outbound guard, within 60 seconds and 5 redirects.

## Index maintenance

Operations of the Ingestion module, each resumable and reported as an operation resource: `search.migrate` (copy every record to another search provider, then switch), `search.verify`, `search.rebuild` (re-index from stage results, without parsing or model calls), `dataset.reembed` (embed with a new model into the collection of its dimension, then switch) and `storage.migrate`.

## Telemetry

A run is one trace: the job's span `rag.ingestion.run`, a span `rag.ingestion.stage` for each stage, `rag.extract` under the extract stage, and under each the model and store calls. Instruments include `prism.rag.ingestion.runs`, `prism.rag.ingestion.stage.duration`, `prism.rag.ingestion.stage.skipped`, `prism.rag.ingestion.lag`, `prism.rag.ingestion.cache.hits`, `prism.rag.extraction.invalid` and `prism.rag.parser.host.restarts`.

## Related

- [Domain and data](domain-and-data.md#the-search-index-and-its-generations) · [Retrieval pipeline](retrieval-pipeline.md) · [Models and strategies](models-and-strategies.md)
- Guides: [Datasets and documents](../guide/datasets-and-documents.md) · [Parsing and chunking](../guide/parsing-and-chunking.md) · [Templates and skills](../guide/templates-and-skills.md)
- Design: [design 04](../../../design/design/04-templates-skills-and-functions.md), [design 05](../../../design/design/05-sources-ingestion-and-document-intelligence.md), [L04](../../../design/low-level-design/L04-template-engine.md), [L05](../../../design/low-level-design/L05-ingestion.md), [L06](../../../design/low-level-design/L06-extraction-functions-and-skills.md)
