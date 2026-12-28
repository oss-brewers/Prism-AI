# L03 — Search Index and Storage

What Prism-RAG keeps outside PostgreSQL: the records of the search store, and the blobs. The search port, the record schema and the generation protocol are the existing code's; this document specifies them as they are, and the fields and kinds the context layer adds.

## 1. Collections

| Collection | Name | Holds | State |
|---|---|---|---|
| Chunks | `chunks_d{n}`, where *n* is the embedding dimension | Every searchable record of every dataset whose embedding model has that dimension | Stays |
| Memory | `memory_d{n}` | Memory messages and items | Stays |

```csharp
public sealed record CollectionSpec(CollectionName Name, int Dimensions, IReadOnlyList<FieldSpec> Fields)   // stays
{ public VectorMetric Metric { get; init; } = VectorMetric.Cosine; }
```

A collection is shared by all tenants. It is ensured when the first document of its dimension is indexed. A search over a dimension with no collection is an empty result, not an error.

Every call carries an `IndexScope(tenant, datasets)`. A provider must turn the tenant into a filter or a routing key, and may not return a record of another tenant whatever the filter says. `TCK-SEARCH` holds it.

| The tenant in a store | Rule |
|---|---|
| Its form | A keyword string, the `TenantId`'s value, in every provider. No provider parses it or assumes a Guid |
| Point identifiers that include it | Qdrant's point identifiers hash the tenant's bytes with the record's identifier |
| PostgreSQL collections partitioned by the tenant | Rebuilt by the plugin's own script `20261227_tenant` (L02, section 2.1), since a partition key cannot be altered in place; the database's routine that moves tenant columns leaves them alone |
| Indexes of the external stores made before C6.1 | Brought to the schema of the build by `prism-rag admin search migrate --schema` (section 3): these stores have no migration mechanism of their own |

## 2. The record

```csharp
public sealed record IndexRecord(string Id, TenantId Tenant, DatasetId Dataset, DocumentId? Document, int Generation)   // Document is null for a dataset-scope compiled record
{
    public IReadOnlyDictionary<string, object?> Fields { get; init; }
    public ReadOnlyMemory<float> Vector { get; init; }
}
```

### 2.1 Fields of `chunks_d{n}`

| Field | Type | Filter | Purpose | State |
|---|---|---|---|---|
| `kind` | Keyword | Yes | What the record is (section 2.2) | Changed: more values |
| `chunk_id` | Keyword | Yes | The chunk's identifier, stable across generations | Stays |
| `parent_id` | Keyword | Yes | The parent chunk, for a child | Stays |
| `text` | Text | — | What is shown and cited | Stays |
| `title` | Text | — | The document's name; an entity's name; a community's title | Stays |
| `summary` | Text | — | A contextual summary | Stays |
| `keywords`, `questions` | Text list | — | Enrichment | Stays |
| `heading_path` | Keyword list | Yes | The section path | Stays |
| `tags` | Keyword list | Yes | Assigned tags | Stays |
| `tag_features` | JSON | — | Tag to weight, a rank feature | Stays |
| `pages` | Integer list | Yes | Pages the chunk is on | Stays |
| `positions` | JSON | — | Bounding boxes, for the viewer and citations | Stays |
| `ordinal`, `token_count` | Integer | Yes | Order in the document; size | Stays |
| `metadata` | JSON, flattened | Yes, on each key | The document's and the chunk's metadata, including extracted fields | Stays |
| `lang`, `source_url`, `image_ref` | Keyword | Yes | — | Stays |
| `priority`, `priority_share` | Float | — | Rank features. `priority_share` is written only when below 1 | Stays |
| `available` | Boolean | Yes | False for a parent of children, and for a disabled chunk. A search filters on it unless it asks for unavailable records | Stays |
| `is_manual` | Boolean | Yes | Added or edited by hand | Stays |
| `acl_principals` | Keyword list | Yes | Absent: open. Otherwise `restricted` and principals `user:<subject>`, `group:<group>`, as the credential names them | Changed: subjects and groups are strings, not UUIDs. `TCK-SEARCH` holds the filter with string principals |
| `acl_documents` | Keyword list | Yes | For a compiled record whose access is by documents: the documents a caller must be able to read | New: declared in `ChunkCollection.Spec` and mapped by every provider since C7.2. Nothing writes it yet: retrieval keeps a compiled record by its `source_documents`, in memory (L07, section 1.4). Who writes it is open |
| `entity_type` | Keyword | Yes | For `kind = entity` | New |
| `level` | Integer | Yes | For `kind = community` | New |
| `source_documents` | Keyword list | Yes | For a compiled record: the documents it rests on | New |
| `updated_at` | DateTime | Yes | — | Stays |
| `vector` | Dense vector | — | — | Stays |

### 2.2 Kinds

| Kind | Written by | Searchable by default | State |
|---|---|---|---|
| `text`, `table`, `figure`, `qa`, `record`, `slide`, `whole` | The chunkers | Yes | Stays |
| `child` | The token chunker with child delimiters | Yes; its parent is returned | Stays |
| `summary`, `tree_node`, `claim` | The tree compiler; claim extraction | Yes | Stays |
| `wiki` | The wiki compiler, through the record sync after each wiki run (C5.8): title, text, `source_documents`; withheld whole from a caller who may not read every source document | Yes | New: designed by the platform and not written by its code |
| `entity` | The graph compiler | Only when a request's `kinds` names it | New |
| `community` | The communities compiler | Only when named | New |
| A kind an extraction template declares, prefixed `x_` | The extract stage, target `record` | As the template says | New |

`entity` and `community` are left out of a default search so that plain retrieval is unchanged. The `graph` strategy names them.

### 2.3 Identifiers

Unchanged.

```
chunk id  = base32(sha256(documentId | kindName | ordinal | sha256(text)))[0..26]        // Chunk.ComputeId
record id = base32(sha256(chunkId | generation))[0..26]                                   // IChunkIndexer.RecordId
```

`kindName` is the fixed name of the kind, so that renaming an enumeration member never changes an identifier. For a compiled record, the chunk identifier's place is taken by the artifact's key, and the generation is the compile generation of its dataset and kind.

### 2.4 Fields of `memory_d{n}`

`kind` (the memory type, or `raw`), `text`, `end_user`, `agent_id`, `session_id`, `at`, `valid_from`, `valid_to`, `forgotten`, `available`, `lang`, `updated_at`, `vector`. The memory's identifier is the record's dataset. Unchanged.

## 3. The port in use

| Operation | Used for |
|---|---|
| `UpsertAsync` | Writing a generation, in batches of 500 |
| `DeleteAsync(scope, filter)` | Removing a generation; removing a document; erasing a tenant under the system scope, by the scopes `CountScopesAsync` finds, so that records of a dataset whose rows are already gone are found and erased on every provider (`TenantSearchRecords`, C7.2; L09, section 9). A store that cannot count falls back to the datasets the rows name |
| `PatchAsync(scope, filter, patch)` | A change of `available`, of `acl_principals`, of tags or priority, without re-indexing |
| `GetAsync` | Reading a parent chunk; reading a named chunk |
| `SearchAsync` | Only by the retrieval pipeline, and by Memory on its own collections |
| `ScanAsync` | Reading chunks in order: the chunk reader's listing and grep; a rebuild; a migration |
| `FacetAsync` | Tag and metadata value counts |
| `ISearchIndexProvider.ListCollectionsAsync` | The collections the store holds, by the names the platform gave them, whichever datasets the rows still name: what a tenant's erasure, its completeness check and a migration of the schema look in. New in C7.2 |
| `CountScopesAsync(tenant?)` | The records of a collection counted by tenant and dataset, available or not, for one tenant or every tenant: the one read that names no datasets. Only the system scope asks it. New in C7.2 |

The two new members have defaults that refuse (`CapabilityNotSupportedException`), so that a plugin built before C7.2 still loads; the platform then falls back to the datasets its rows name. The six shipped search plugins and the in-memory store implement both. `CollectionName.TryCreate` reads a name a store lists without throwing on a foreign one.

| Capability | Without it |
|---|---|
| `Lexical` | Only the dense leg runs. Keyword similarity is still computed in ranking |
| `ServerSideFusion` | The two legs run in parallel and are fused by `IFusionStrategy` |
| `FilterPushdown` | The filter is evaluated in memory over the candidates, with the same typed comparison |
| `Regex` | The chunk reader's grep scans and matches in the application |
| `Facets` | Counts are computed by a scan, bounded |
| `Sparse` | Not used by the shipped pipeline. No collection declares a sparse field: the unused field constant was removed in C7.2 (decision logged), since two stores refuse such a field in the chunk collection; `SparseQuery` names its default field itself |
| `AddFields` | Fields other than vectors cannot be added to an existing collection in place. `prism-rag admin search migrate --schema` then rebuilds a collection of an older schema under its own name: it copies the collection's own records, with their vectors, to `next_{name}` with the new schema, drops and recreates the collection, and copies them back, resumable step by step through the cursors of `search_migrations`, with ingestion stopped. The port has no aliases, hence the copy back. The six shipped providers have the capability and never take that path. New in C7.2 |

**Migrating the schema.** `prism-rag admin search migrate --schema` (`POST /admin/search/migrate` with `{ "schema": true }`, `SearchMigrationRequest`) starts the operation `search.migrate_schema` over the store the hosts use, memory collections included. Its result, `SearchSchemaMigrationResult`, names the store and, for each collection, its mode (`altered`: the fields were added in place; `current`: it held them already; `rebuilt`) and the records a rebuild copied back. A rebuild copies records rather than running the pipelines from stage results: a new run would make a new generation and new record identifiers, and compiled records have no stage results. `search verify` shares its comparison with the migration and has no schema mode. `SearchSchemaMigrationTests` holds that every record keeps its identifier.

## 4. The filter model

`Filter` is a tree that every provider translates: `And`, `Or`, `Not`, and leaves `Equals`, `In`, `Range`, `Exists`, `Prefix`, `Contains` over a field and a typed `FilterValue`. Unchanged.

The filters the platform composes, in the order they are combined by `And`:

| Filter | From | Always |
|---|---|---|
| The tenant | The scope | Yes, by the provider |
| The datasets | The scope | Yes |
| `available = true` | The base filter | Unless asked otherwise |
| `kind IN (…)` | The request, or the default set | Yes |
| The access filter | Step 150 (L09, section 4) | Unless the caller sees every dataset of the scope whole |
| `document_id IN (…)` | The request | When given |
| The metadata filter | Step 400 | When given |
| A strategy's extra filter | `PipelineRequest.ExtraFilter` | It can only be added by `And` |

## 5. Generations

```
IndexGeneration(document, g, records):                         // g = active_generation + 1
  1. IDocumentLifecycle.BeginGenerationAsync(document, g, configHash)
        documents.indexing_generation = g; a document_generations row in state 'building'
     wait GuardDelay                                            // 3 s: longer than the transition set's cache lifetime of 2 s
  2. on a rebuild: apply chunk_overrides to the records
     merge generated metadata into the document's
     for each batch of 500: ISearchIndex.UpsertAsync
     for a table dataset: IDocumentLifecycle.WriteRowsAsync(document, g, rows)
  3. IDocumentLifecycle.ActivateGenerationAsync(document, g, stats, stageResults)      // one transaction:
        documents.active_generation = g; indexing_generation = g - 1
        generation g: 'active'; generation g - 1: 'retiring'; statistics of the document and the dataset
     publish ingestion.document_ingested
  4. wait GuardDelay
     ISearchIndex.DeleteAsync(scope, document_id = d AND generation <> g)
  5. wait GuardDelay
     IDocumentLifecycle.CompleteGenerationAsync(document)       // indexing_generation = null; g - 1: 'removed'; unreferenced stage results deleted
  on failure or cancellation before step 3:
     IDocumentLifecycle.AbandonGenerationAsync(document, g)     // delete the records of g; indexing_generation = null; g: 'removed'
```

**Reading during a switch.** `ITransitionSetProvider.GetAsync(datasets)` returns the documents with `indexing_generation` set, and for each its `active_generation`; the result is cached for 2 seconds. Step 700 of the pipeline drops a hit whose document is in the set and whose generation is not that document's active one, and fetches one more page if that leaves too few.

| Moment | The set says | A search keeps |
|---|---|---|
| Before step 1 | The document is not in it | Its only generation |
| Steps 1 to 3 | In it, active = *g* − 1 | Records of *g* − 1; records of *g* are dropped |
| Steps 3 to 5 | In it, active = *g* | Records of *g*; records of *g* − 1 are dropped until deleted |
| After step 5 | Not in it | Only *g* exists |

The guard delay after each change of the set makes sure every instance's cached set has seen the change before the index does something that depends on it.

**Compiled records of dataset scope** use the same protocol with the dataset and kind as the unit. A compile run writes its records with generation *c* + 1, switches `compile_runs`' active generation for that dataset and kind, and deletes generation *c*. The transition set carries those pairs too.

## 6. Blobs

```csharp
public readonly record struct BlobKey { /* stays: a validated path of at most 1,024 characters */ }
```

| Key | Content |
|---|---|
| `t/{tenant}/cas/{hh}/{sha256}` | A file's content. `hh` is the first two characters of the hash |
| `t/{tenant}/doc/{document}/stage/parse/{key}/parsed.json.br` | A parsed document, compressed |
| `t/{tenant}/doc/{document}/stage/chunk/{key}/chunks.jsonl.br` | Chunks, one a line |
| `t/{tenant}/doc/{document}/stage/enrich/{key}/chunks.jsonl.br` | Chunks with enrichment |
| `t/{tenant}/doc/{document}/stage/extract/{key}/items.jsonl.br` | Extracted items, with their target and sources |
| `t/{tenant}/doc/{document}/stage/embed/{key}/vectors.bin` | Vectors in record order, little-endian 32-bit floats, with a header of count and dimension |
| `t/{tenant}/doc/{document}/img/{hash}.{ext}` | Images a parser extracted |
| `t/{tenant}/skill/{skill}/{version}/{path}` | A skill's files |
| `t/{tenant}/artifact/{dataset}/{kind}/{key}` | A large artifact body |
| `t/{tenant}/preview/{sha256}.{ext}`, `tmp/{id}`, `quarantine/{id}` | Previews, temporary files, quarantined uploads |
| `platform/models/{pack}/{file}` | The layout model pack |

| Rule | Detail | State |
|---|---|---|
| The tenant prefix | A key is built by `BlobKey.ForTenant(tenant, …)`. The store wrapper refuses a key whose prefix is not the ambient tenant's, unless the system scope is open | Changed in C6.1: `ws/{workspace}` becomes `t/{tenant}`. Blobs written under `ws/` before it are not moved: they were development data |
| Content addressing | An upload is hashed as it streams, written to `tmp`, then moved to its `cas` key if it is not there. `blobs.ref_count` counts the documents, files and skill files that point at it | Stays |
| Collection | Content with `ref_count = 0` gets `unreferenced_since`. The collector, hourly, deletes what has been unreferenced for 24 hours. Stage results are deleted when no remaining generation lists them | Stays |
| Ranged reads | Where the store has the capability, the viewer and the parser read ranges. Otherwise the wrapper reads and discards | Stays |

## 7. Caches

| Cache | Key | Value | Eviction |
|---|---|---|---|
| `embedding_cache` | Tenant; the model key (the resolved connection and model, and the dimension); SHA-256 of the text | The vector, as bytes | Rows older than 90 days, daily |
| `enrichment_cache`, enrichment form | Tenant; `e:` and the hash of the chunk's content hash, the enricher, the skill version and the resolved model | The fields, as JSON | The same |
| `enrichment_cache`, extraction form | Tenant; `x:` and the hash of the selected content's hash, the template identity and the resolved model | The mapped and validated result | The same |
| `compilation_cache` | Tenant; the hash of a contribution's inputs | The contribution | The same |
| The distributed cache | `rw:` rewrites, `tr:` translations, `mf:` metadata filters, `gr:` grades; each keyed by model, prompt hash and input hash | The model's parsed answer | 10 minutes |
| The transition set | The datasets | Section 5 | 2 seconds |
| The query embedding | Model and text hash | The vector | 10 minutes |

The model key uses the model as resolved by Prism Gateway, not the target as written: a route that changes its first model must not serve vectors of the old one. `IModelResolver.DescribeAsync` gives the resolved reference.

A cache row belongs to a tenant and is erased with it. No cache is shared between tenants, even for identical text.
