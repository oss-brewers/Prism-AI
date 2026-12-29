# L05 — Ingestion

The Ingestion module after the change: the stage runner that replaces the canvas pipeline, the key of each stage, what each stage does, the worker around it, and synchronisation with sources. Parsers, chunkers, enrichers and the indexer's protocol are the existing code and are referred to, not restated.

## 1. From a document to a configuration

```csharp
internal sealed record EffectiveConfiguration(ResolvedTemplate Template, JsonElement Stages, ModelTargets Models, Budgets Budgets)   // the design; as built below
{
    public string ConfigHash { get; }      // SHA-256 of the canonical JSON of: the template's identity, the document's overrides, TemplateDefaults.Version
}
```

```
Resolve(document, dataset):
    pinned = document.template_version_id is set
           ? [that version]
           : the dataset's dataset_templates, in order
    template = first of pinned whose `match` accepts the document          // media type, path, metadata; no match → the last one
    stages   = TemplateDefaults.Apply(template.stages) merged with document.overrides
    models   = template.models, then Prism:Rag:Models, then defaults
    budgets  = min(template.budgets, the deployment's)
```

`match` is evaluated against the document's media type, its folder path and name, and its metadata as they are when the run is created. The chosen version is stored on the run, so that a retry uses the same one even if the dataset's pins changed.

As built in C7.1, the sketch's record is simpler:

```csharp
public sealed record IngestionConfiguration(string Template, ParserSettings Parser, ChunkerSettings Chunker, IndexerSettings Indexer, EnrichmentSettings? Enrichment = null);   // Knowledge.Contracts; was ParsingMode

internal sealed record EffectiveConfiguration(IngestionConfiguration Mode)   // Ingestion
{
    public IReadOnlyList<string> Extractions { get; init; }   // the extraction templates the ingestion template names, pinned
    public string? Compilation { get; init; }                 // the compilation template it names in stages.compile, pinned; null when none
    public string ConfigHash { get; }                         // of the canonical JSON of Mode, with extract and compile added when there are any
}
```

| Step | As built |
|---|---|
| Which template | `IngestionTemplates.EffectiveAsync` in the Knowledge module: the document's own pin (`documents.template_version_id`); else the first of the dataset's pins whose `match` accepts the document's media type, name and metadata; else the last pin. A dataset whose pinned versions cannot all be read ingests with the defaults of `general` |
| The stage settings | `IngestionConfiguration`, mapped from the chosen template's `stages` (`IngestionTemplateMapping`). `ParsingMode` left the contracts in C7.1: a dataset holds no stage settings |
| The dataset's settings | Its `DatasetSettings` replace the template's metadata fields, built-in metadata and tag source in the enrichment settings (`WithDataset`), for every document whichever template ingests it |
| The document's own settings | Its parser, chunker and indexer settings replace the template's (`DocumentOverrides`) |
| What travels with the document | `IngestibleDocument.Configuration`, `.Extractions` and `.Compilation` |
| The hash | Unchanged for a configuration without extractions or compilation, so that such documents keep their stage results |

A change of a dataset's pins or settings counts the documents whose effective configuration it changes (`affectedDocuments`), by comparing the configuration, the extractions and the compilation before and after.

## 2. The stage runner

```csharp
internal sealed class StageRunner(IReadOnlyDictionary<string, IIngestionStage> stages, StageResultStore results, IRunRecorder recorder, TimeProvider clock)
{
    public async Task<RunOutcome> RunAsync(IngestionRunContext run, CancellationToken ct)
    {
        var handoff = StageHandoff.Start(run);
        foreach (var name in StageOrder.All)                                   // parse, chunk, enrich, extract, compile, embed, index
        {
            if (!run.Configuration.Has(name)) continue;
            if (await recorder.CancelRequestedAsync(run, ct)) return await AbandonAsync(run, handoff, ct);

            var stage = stages[name];
            var key = stage.Key(handoff, run.Configuration);
            if (stage.IsCacheable && await results.TryReadAsync(run, name, key, ct) is { } stored)
            {
                handoff = handoff.With(name, stored);
                await recorder.StageAsync(run, name, key, StageStatus.Skipped, stored.Summary, ct);
                continue;
            }

            await recorder.StageAsync(run, name, key, StageStatus.Running, null, ct);
            var outcome = await Retry.TransientAsync(run.RetryPolicy, attempt => stage.ExecuteAsync(new StageInput(run, handoff, key, attempt), ct), ct);
            if (outcome.Failure is { } failure)
            {
                await recorder.StageAsync(run, name, key, StageStatus.Failed, failure.Summary, ct);
                return failure.Transient ? RunOutcome.Redeliver(failure) : await FailAsync(run, name, failure, handoff, ct);
            }
            if (stage.IsCacheable) await results.WriteAsync(run, name, key, outcome.Result, ct);
            handoff = handoff.With(name, outcome.Result);
            await recorder.StageAsync(run, name, key, StageStatus.Succeeded, outcome.Result.Summary, ct);
        }
        return RunOutcome.Succeeded(handoff);
    }
}

internal interface IIngestionStage
{
    string Name { get; }
    bool IsCacheable { get; }                                                  // false for index, whose result is the generation itself
    string Key(StageHandoff handoff, EffectiveConfiguration configuration);
    Task<StageOutcome> ExecuteAsync(StageInput input, CancellationToken ct);
}
```

| Stage | Key = SHA-256 of | Result blob | Cacheable |
|---|---|---|---|
| `parse` | The blob's hash; the parser's id and version; the hash of its options; the layout pack's version where used | `parsed.json.br`; images | Yes |
| `chunk` | The parsed hash; the chunker's id and version; the hash of its options; each `apply` function's reference | `chunks.jsonl.br` | Yes |
| `enrich` | The chunks hash; for each enricher its id, options hash, skill version and resolved model | `chunks.jsonl.br` | Yes |
| `extract` | The enriched chunks hash; for each extraction template its identity and resolved model; each function's reference; reference-data generation keys | `items.jsonl.br` | Yes |
| `compile` | The enriched chunks hash; the extract result's hash; the compilation template's identity; the resolved model | A list of artifact keys and extra records | Yes |
| `embed` | The hash of the texts to embed, in order; the resolved embedding model; the title blend's weight | `vectors.bin` | Yes |
| `index` | — | — | No |

The hand-off is not stored anywhere. On a resumed run it is rebuilt by reading each completed stage's result summary, which is why every cacheable stage's result carries its own hashes and counters.

`StageResultStore` is the existing class. Its keys were computed by pipeline nodes; they are now computed by the stages, with the same ingredients for `parse` and `chunk`, so that stage results written by the platform are found by the runner.

## 3. The worker

*Stays*: `IngestionWorker`, role `ingestion`. What changes is step 4.

```
for each leased job { runId, tenant, traceParent } of the queue 'ingestion' (fair key: the tenant; concurrency: Prism:Rag:Host:Concurrency:ingestion):
  1. open KnowledgeScope.BeginSystem(tenant, "ingestion"); restore the trace
  2. load the run, the document, the dataset; if the run is terminal: complete the job
  3. on the first attempt: target_generation = active_generation + 1; status 'running'
     resolve the configuration (section 1) unless the run has one; store template_version_id and config_hash
  4. outcome = StageRunner.RunAsync(run)                   // was: IWorkflowRunService.RunAsync(compiled canvas)
     meanwhile: renew the job's lease every third of its length; poll cancel_requested every 5 s and cancel the token
  5. Succeeded            -> run 'succeeded'; complete the job; publish ingestion.document_ingested
     Failed (permanent)   -> run 'failed' with stage, code and message; abandon the generation; complete the job; publish ingestion.document_failed
     Redeliver (transient)-> job.AbandonAsync(delay by backoff); after the job's max attempts (5): dead-letter, run 'failed'
     Cancelled            -> run 'cancelled'; abandon the generation; complete the job
```

| Topic | Rule | State |
|---|---|---|
| A stage's own retry | A `TransientPortException` or a timeout: 3 attempts, backoff from 2 seconds, doubling, with jitter. A model refusal that the gateway marks as not retryable (a spent quota) is permanent at once | Stays; the gateway's flag is new |
| The job's retry | 5 attempts, 5 seconds to 5 minutes, jitter 0.2 | Stays |
| A lost worker | The lease expires; the job is leased again; step 2 finds the run `running` and step 4 skips completed stages | Changed: no workflow to resume |
| `index` on a resume | Idempotent by record identifier. If the document's `indexing_generation` already equals the target, the upsert repeats; if the generation is already active, the stage completes the protocol from where the document's row says it is | Stays |
| Shutdown | The worker stops leasing, cancels running stages after the grace period, and releases its jobs without counting an attempt | Stays |

## 4. The stages

### 4.1 `parse`

Selects the parser (`parser: auto` tries each registered parser's `CanParse` in the catalogue's order), and runs it in its isolation mode. Unchanged, including the parser host protocol: length-prefixed JSON (a 4-byte big-endian length, at most 4 MiB a message) over the child's standard streams; requests `parse`, `analyze-page`, `thumbnail`, `render-pages`, `ping`, `cancel`, `shutdown`; replies `progress`, `result`, `error`; a pool of 2, a time limit of 10 minutes and a memory limit of 2,048 MiB for each child, recycled after 50 documents; a second crash on the same input fails the run.

Budgets from the template (`pages`, `images`) are passed as `ParserOptions`, where the platform read them from settings alone.

### 4.2 `chunk`

Runs the chunker with `ChunkerOptions` bound from the stage's section, and the token counter of the dataset's embedding model from `IModelResolver.DescribeAsync`. Then, for each function under `apply`, in order, calls it on each chunk's text (`{ "text": … }` in, `{ "text": … }` out) and recomputes the chunk's identifier if the text changed. Chunk identity, parent and child chunks, and every chunker's algorithm are unchanged.

### 4.3 `enrich`

For each entry of `stages.enrich`, in the order written, runs the `IChunkEnricher` of that id over batches of 16 chunks (fewer when their text passes 24,000 characters), four batches at a time. The `EnrichmentContext` carries the instructions of the entry's skill, or of the enricher's built-in skill, in place of a stored prompt; the placeholders `{{ topn }}`, `{{ chunks }}`, `{{ chunk }}`, `{{ summary }}`, `{{ outline }}`, `{{ text }}` are unchanged. Each call is cached per chunk. A failure is a warning unless the entry is `required`.

The model comes from `IModelResolver.ChatAsync(new ModelUse($"ingestion.enrich.{enricher}") { Lane = Background, ResourceId = document }, entry.model)`.

### 4.4 `extract`

L06.

### 4.5 `compile`

Resolves the compilation template. For each compiler of document scope, calls `IDocumentCompilation.CompileAsync` with the chunks, the extract stage's contributions for that compiler (`artifact:<kind>` and `graph` targets), and the template version. Records it returns (`summary`, `tree_node`, `claim`) join the generation. For each compiler of dataset scope, upserts a `compile_backlog` row for (dataset, kind, document) with the template version and the reason.

As built in C7.1: the stage is planned before `index` when the document's ingestion template names a compilation template in `stages.compile` (`CompileStagePlanTests`). It passes the reference, pinned, as `DocumentCompilationRequest.Template` (a string); the Compilation module resolves it (`CompilationTemplates`), runs its document-scope compilers with each entry's settings and the template's `model`, and queues its dataset-scope compilers with the template version (`CompilationTemplatePlanTests`). A template test compiles nothing: its sample belongs to no dataset. Compilation template groups, their tables and their routes are gone.

### 4.6 `embed`

```
texts = for each record to index (chunks, extracted records, compile records) where available:
            the fields of stages.embed.fields that the record has, joined by newlines; else its text (warning embed.field-missing, counted)
batches by the model's maximum inputs and tokens for a request, order kept
for each batch: look up embedding_cache; request only the misses from the generator; store them
title vector = embed(document name), once
vector = normalize((1 - w) · v_text + w · v_title)        // w = filenameWeight
a text over the model's limit is truncated, with a warning
```

The generator is `IModelResolver.EmbeddingAsync(new ModelUse("ingestion.embed") { Lane = Background }, models.embedding ?? dataset.embedding_model)`. The stage checks that the generator's dimension equals the dataset's and fails permanently if not.

### 4.7 `index`

Builds an `IndexRecord` for each record with its vector, the document's metadata under each record's own, the document's `access_principals` as `acl_principals`, the dataset's priority; then runs the generation protocol of L03, section 5. For a table template, writes the rows of `dataset_rows` before activation.

## 5. Progress and the log

*Stays.*

| Topic | Design |
|---|---|
| A change of a run | Takes the next value of `ingestion_progress_sequence` as its `version`, in the transaction that makes the change, and publishes `ingestion.progress` on the event bus after commit |
| The stream | `GET /datasets/{id}/events`: on connecting, the runs of the dataset with `version` above `Last-Event-ID`, in order; then each change as it is published; a comment every 15 seconds |
| Across instances | Each API host subscribes to the bus and relays to the streams open on it |
| The log | `ingestion_messages`: level, stage, text of at most 2,000 characters. Stage warnings are written here and summarised on the stage row |
| Counters | Pages, blocks, chunks, tokens, cache hits, items extracted, items dropped, records indexed: on the stage row, and summed on the run |

## 6. Cancel, retry, reapply

| Operation | Does |
|---|---|
| Cancel | Sets `cancel_requested`. A queued run is cancelled at once. A running one stops at the next check and abandons its generation |
| Retry | A failed or cancelled run's document gets a new run with the same `template_version_id` and `config_hash`, so that completed stages are found. `attempt` rises |
| Reapply | `POST /datasets/{id}/documents:reapply` with `{ "documents": […] | "all", "dryRun": true }`. Computes each document's effective configuration under the dataset's current pins, and counts those whose `config_hash` differs from their active generation's. Without `dryRun`, starts a run for each of them, trigger `reapply` |
| Rebuild | Trigger `rebuild`: `parse` to `compile` are found by key and skipped; `embed` is found unless the model changed; `index` runs, applying `chunk_overrides` |
| Re-embed | Trigger `reembed`, for a dataset whose embedding model changes: `embed` and `index` into the collection of the new dimension, with the dataset switched at the end by `IDocumentLifecycle.SwitchEmbeddingModelAsync` |

## 7. Limits

| Limit | Default | Where | State |
|---|---|---|---|
| Pages a document | 5,000 | The parser host; a template's `budgets.pages` may lower it | Stays |
| Pixels a page | 40 million | The parser host | Stays |
| Images a document | 500 | `parse` | Stays |
| Tokens a run may send to models | 2 million | Summed by the runner from each stage's usage; a stage that would exceed it stops with a warning and the run continues with what it has | New |
| Minutes a run | 30 of active time | The runner's deadline | Changed: was the workflow's |
| Parallel runs for a worker | 1 | Configuration | Stays |
| Parallel runs for a tenant | The tenant's `concurrent_ingestion` limit | At lease time: the queue's fair key, and a count of the tenant's running runs | Stays |

## 8. Synchronisation

*Stays*: the Connectors module, queues `connectors` with jobs `connectors.sync` and `connectors.prune`.

```
Sync(link):                                                     // one running sync for a link, by the unique index on sync_runs
    config  = the source's settings with its credential revealed from the secret store
    cursor  = link.cursor, or the run's checkpoint when resuming
    await foreach batch in connector.SyncAsync(new SyncRequest(config, link.scope, cursor)):
        for each item in batch.Items:
            known = source_items[link, item.ExternalId]
            if known.fingerprint == item.Fingerprint: continue                      // unchanged
            stream = connector.FetchAsync(config, item)                             // through the guarded client
            scan, store the blob by hash
            principals = connector has Permissions ? item.AllowedPrincipals : null
            document = IDocumentSink.UpsertAsync(dataset, known?.document_id ?? new, source document, link.auto_parse)
            update = IDocumentSink.SetAccessAsync(dataset, document, principals)          // DocumentAcl maps them (below)
            run.counters.unmapped += update.Unmapped                                    // SyncCounters.Unmapped
            upsert source_items (fingerprint, document_id, permissions)
        save batch.Cursor as the run's checkpoint                                   // after the batch's documents
    link.cursor = last cursor; link.last_sync_at = now; link.next_sync_at = next by schedule
    publish connectors.sync_completed

Prune(link):
    snapshot = new id
    complete = true
    await foreach item in connector.EnumerateAsync(new SnapshotRequest(config, link.scope)):
        mark source_items[link, item.ExternalId].last_seen_snapshot = snapshot
    if the enumeration ended early or reported itself incomplete: complete = false
    if not complete: finish, removing nothing
    gone = source_items of the link whose last_seen_snapshot != snapshot
    if gone is more than 30 % of the link's items and not link.allow_large_deletions:
        run status 'awaiting_confirmation'; link status 'awaiting_confirmation'; stop          // POST …/links/{id}:confirm-prune continues
    IDocumentSink.RemoveAsync(dataset, gone.documents); delete those source_items
```

| Topic | Rule |
|---|---|
| A fingerprint | What the connector reports: `v:{version}`, or `m:{ticks}:{length}` |
| Principals a source reports | `user:<email>`, `group:<id or name>`, `domain:<domain>`, `anyone`. `DocumentAcl` maps them when the access is set: `anyone` opens the document; `domain:<d>` opens it when `d` is one of the tenant's own domains (`tenants.own_domains`, through `ITenantDirectory.OwnDomainsAsync`), and any other domain grants nobody and is counted unmapped; `user:` and `group:` go through `IPrincipalDirectory`, and the first `user:<subject>` or `group:<group>` of the principal's kind that it returns is admitted. The default directory passes the source's own names through, so that they match where the identity provider's subjects and groups are the source's. Groups are strings. A principal for which nothing is returned is unmapped and grants nobody |
| What a sync run reports | `IDocumentSink.SetAccessAsync` returns `DocumentAccessUpdate(Changed, Unmapped)`. The run's counters carry `unmapped`, the sum over its items (`SyncCounters.Unmapped`) |
| A permissions-only run | `sync_runs.kind = permissions`: re-reads access for items without fetching content, and patches the records of documents whose access changed |
| OAuth | `IOAuthConnector`: the API starts the flow, the callback exchanges the code, tokens are stored as the source's secret, and refreshed by the worker before a sync when they are near expiry. A source whose refresh fails becomes `needs_authorization` |
| The scheduler | Under a lease, every 30 seconds: links with `next_sync_at` or `next_prune_at` due get a job, deduplicated by link |

## 9. Performance

| Requirement | How it is met | State |
|---|---|---|
| RAG-PERF-3, parsing throughput | Managed parsers in process; layout analysis with 2 pages in parallel for a worker and inference threads divided among them | Stays |
| RAG-PERF-4, upload memory | Streaming to the blob store with a hashing stream; no buffer beyond a part | Stays |
| RAG-PERF-5, embedding throughput | Batches sized to the provider's limits; the gateway's background lane keeps its limiter saturated while a backlog exists; cache lookups in one query for a batch | Stays; the limiter is the gateway's |
| RAG-SCALE-3, fairness | The queue leases by turn across fair keys; a tenant's cap on concurrent runs | Stays |
| A re-run of unchanged content | Every stage but `index` is found by key; no model is called | Stays, and now also for `extract` |
