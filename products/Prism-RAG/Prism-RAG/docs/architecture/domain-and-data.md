# Domain and data

**Level:** Advanced · **Status:** Built (phases C0 to C6, C7.1 one migration baseline, relational schema 1.0, and C7.2 the index fields on every search provider); the tables do not live in the schema `prism_rag` yet (open item)

## In short

Prism-RAG keeps its data in three stores. **PostgreSQL** holds every record of the modules: datasets, documents, templates, skills, artifacts, memories, data sources, keys, grants, runs and jobs. The **search store** holds what is searched: chunks, summaries, claims, entities, community reports and memory items, each with its vector. The **blob store** holds the bytes: source files, parsed documents, stage results, images and skill files. Every tenant-owned row, record and blob carries its tenant, and three independent layers keep one tenant from reading another's.

There is no table of users, sessions or workspaces. A tenant is an opaque string that the caller's credential names, and a principal is a subject; both come from the deployment's identity provider or an API key ([Security model](security-model.md)).

## Aggregates

| Aggregate | Module | Invariants |
|---|---|---|
| `Dataset` | Knowledge | A name unique for its owner. One embedding model and dimension, fixed once a document is indexed and changed only by re-embedding. An ordered list of pinned ingestion template versions, of which the last has no `match` |
| `Document` | Knowledge | A blob. A status that follows its latest run. `active_generation`, 0 before the first. At most one run queued or running |
| `DocumentGeneration` | Knowledge | A number unique in its document; building, active, retiring, removed; the configuration hash and stage results it was made from |
| `File`, `Folder` | Knowledge | A name unique in its folder. A file is a reference to a blob |
| `Template`, `TemplateVersion` | Templates | A name unique in its tenant and kind. A published version is immutable and identified by the hash of its resolved content. Draft, published, retired |
| `Skill`, `SkillVersion` | Templates | A name unique in its tenant. A version is the hash of its files |
| `IngestionRun` | Ingestion | One document, one target generation, one configuration hash, one template version. Stages in order |
| `Artifact`, `ArtifactEdge` | Compilation | A key unique in its dataset, kind and document; sources are chunk identifiers; an access summary of its source documents |
| `Memory` | Memory | Its embedding model and types are fixed once it holds messages; a size limit; its extraction names a template |
| `DataSource`, `DataSourceLink` | Connectors | A link joins one source and one dataset, with a scope, a schedule and a cursor. One running sync for a link |
| `Grant` | Access | One role for a principal (`user:<subject>` or `group:<group>`) on a dataset, a memory, a template or a skill |
| `ApiKey` | Access | A hash with a lookup prefix (`prk_<prefix>_<secret>`), permissions, an optional dataset scope, an expiry; it acts as the subject that created it |

A resource that has an owner names it as `ownerSubject`, a string of 1 to 200 characters.

## Tables

[L02](../../../design/low-level-design/L02-database.md) gives every column.

| Module | Tables |
|---|---|
| Knowledge | `datasets`, `dataset_templates` (a dataset's ordered pins), `documents`, `document_generations`, `blobs`, `files`, `folders`, `upload_sessions`, `quarantined_uploads`, `dataset_rows`, `chunk_overrides` |
| Templates | `templates`, `template_versions`, `skills`, `skill_versions`, `skill_files` |
| Ingestion | `ingestion_runs`, `ingestion_stage_runs`, `ingestion_messages` (partitioned by month), `embedding_cache`, `enrichment_cache`, `search_operations`, `search_migrations` |
| Compilation | `artifacts`, `artifact_edges`, `compile_backlog`, `compile_runs`, `compilation_cache` |
| Retrieval | `evaluation_sets`, `evaluation_runs`, `saved_queries` |
| Memory | `memories`, `memory_messages`, `memory_items` |
| Connectors | `data_sources`, `data_source_links`, `sync_runs`, `source_items` |
| Access | `api_keys`, `grants` |
| Platform | `tenants`, `quotas`, `quota_usage`, `settings`, `tenant_settings`, `operations`, `webhook_subscriptions`, `webhook_deliveries` |
| Infrastructure | `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`; the PostgreSQL queue plugin's `jobs`, `job_dead_letters`, `job_fair_keys`, `leases` and `bus_*` |

The tables of the platform's run host, accounts and workspaces, model gateway, audit log, agents, conversations and channels are gone with those parts. The platform's compilation template groups went with the baseline (C7.1): the compile stage runs from the compilation template that an ingestion template names, and the backlog and runs record that template's version.

**Schema versions.** Work package C7.1 replaced the platform's migration history (137 migration files) with one `Baseline` migration per module context, with the application role, the partitions, check constraints on every enumeration (stored as lower-case text) and forced `tenant_isolation`. The relational schema is versioned in `schema_info`, which starts at 1.0 ([`SchemaVersion.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Persistence/SchemaVersion.cs)). A host refuses a schema older than it needs and accepts a newer minor version, for rolling upgrades. The migrator refuses a database made before the baseline: it is recreated, not upgraded in place. The tables stay in the connection's schema; moving them into the schema `prism_rag` is an open item.

## Tenancy in the data

| Layer | Mechanism |
|---|---|
| The tenant | `tenant_id character varying(64)`: the caller's tenant, opaque, 1 to 64 characters of `[A-Za-z0-9._-]`, compared ordinally. A row in `tenants` exists only when a limit, a setting or the tenant's own domains are stored for it, or for every tenant when only known tenants are admitted |
| The application | The tenant is ambient. Every tenant-owned entity (`ITenantOwned`) has a named query filter on it and a guard on save. No repository takes a tenant from its caller |
| The database | Forced row-level security, policy `tenant_isolation`, on every tenant-owned table. Each transaction sets the session settings `prism.tenant_id` and `prism.system_scope`, under an application role that owns no table, `prism_rag_app`. The in-process Prism Gateway refuses a role that can bypass row-level security |
| The stores | `IndexScope(tenant, datasets)` on every search call, the tenant a keyword string in every provider; every blob key starts with `t/{tenant}/`, and a key that does not is refused before the store is called |
| Crossing | Only maintenance work opens the system scope (`KnowledgeScope.BeginSystem`), with a reason. A request handler never does: an operator's request that acts on another tenant, such as an erasure, crosses through `TenantCrossing`, and an architecture rule holds it |

## The outbox and inbox

![Outbox and inbox](images/outbox-inbox.svg)

A command changes its aggregates and writes integration events to `outbox_messages` in the same transaction. The outbox dispatcher, in every host, is woken by `NOTIFY` on the channel `prismrag_outbox` and polls every second; it claims the oldest due row for each ordering key with `FOR UPDATE SKIP LOCKED`, publishes the event or enqueues the job, and marks the row dispatched in the claiming transaction. A consumer records `(consumer, message id)` in `inbox_messages` in the same transaction as its effect, so a message delivered twice has one effect.

| Event | When |
|---|---|
| `knowledge.dataset_created`, `_updated`, `_deleted`; `knowledge.documents_uploaded`, `_deleted` | — |
| `ingestion.document_ingested`, `ingestion.document_failed`, `ingestion.progress` | — |
| `connectors.sync_completed` | A sync run ends |
| `compilation.completed` | A dataset-scope compile run ends |
| `templates.published`, `templates.retired` | — |
| `memory.items_extracted` | — |

Subscribers are the modules, the API's event streams and outbound webhooks.

## The search index and its generations

![Search index and index generations](images/search-index-index-generations.svg)

| Topic | Design |
|---|---|
| Collections | `chunks_d{n}` and `memory_d{n}`, one for each embedding dimension, cosine similarity, shared by all tenants |
| A record's envelope | `id`, the tenant, `dataset_id`, `document_id`, `generation` |
| Fields | Keywords (`kind`, `parent_id`, `image_ref`, `lang`, `source_url`, `chunk_id`), keyword lists (`tags`, `heading_path`, `acl_principals`), text (`text`, `title`, `summary`, `keywords`, `questions`), numbers (`ordinal`, `token_count`, `pages`, `priority`), flags (`available`, `is_manual`), JSON (`tag_features`, `positions`, `metadata`), `updated_at`, `vector` |
| Kinds | `text`, `table`, `figure`, `child`, `qa`, `record`, `slide`, `whole`, `summary`, `tree_node`, `claim`, and for the context layer `wiki`, `entity`, `community` and the record kinds (`x_<kind>`) an extraction template declares |
| Access | `acl_principals`: absent for an open record; otherwise the marker `restricted` and the principals (`user:<subject>`, `group:<group>`) who may read it |

**Generations.** A run builds a new generation of a document beside the active one and switches in one transaction: set `indexing_generation`, wait the guard delay (3 seconds), upsert the new records in batches of 500, make the new generation active, wait, delete every other generation's records, wait, clear `indexing_generation`. A search drops a hit of a document in the transition set whose generation is not the active one, so a search sees one whole generation of a document, never two halves, and a failed run leaves the previous generation searchable. Compiled records of dataset scope carry the generation of the compile run that wrote them and are switched the same way, with the dataset as the unit.

The fields `acl_documents`, `entity_type`, `level` and `source_documents` of [L03](../../../design/low-level-design/L03-search-index-and-storage.md), section 2.1, are on every search provider since work package C7.2; `prism-rag admin search migrate --schema` brings an existing collection to them, in place or by a resumable rebuild. Nothing writes `acl_documents` on compiled records yet (open item); retrieval filters those by `source_documents`.

## The blob store

| Prefix under `t/{tenant}/` | Holds |
|---|---|
| `cas/{first two of the hash}/{hash}` | Content, addressed by its SHA-256 |
| `doc/{document}/stage/{stage}/{key}/{file}` | A stage's result (`parsed.json`, `chunks.jsonl`, compressed), under the key of its inputs |
| `doc/{document}/img/{hash}.{ext}` | Images a parser extracted |
| `artifact/…`, `preview/{hash}.{ext}`, `tmp/{id}`, `quarantine/{id}` | Artifacts' large bodies, previews, temporary files, quarantined uploads |
| `skill/{skill}/{version}/{path}` | A skill's files |

`platform/models/{pack}/{file}` holds the layout model pack, outside any tenant. A collector removes content nothing has referred to for 24 hours.

## Caches that save model calls

| Cache | Key | Kept |
|---|---|---|
| `embedding_cache` | Tenant, model, hash of the text | 90 days |
| `enrichment_cache` | Tenant; content hash, prompt hash and model. Also holds extraction results, keyed by content hash, template identity and model | 90 days |
| `compilation_cache` | Tenant, and a key of the contribution | 90 days |
| Query rewrites, translations, grades | Model, prompt, input; in the distributed cache | 10 minutes |

## Deletion and retention

| Record | When it goes |
|---|---|
| A document | On request: its records, stage results, rows, overrides and source item; then content whose reference count reaches zero, after the collector's grace period |
| A dataset | As its documents, then its artifacts, backlog, evaluation sets and pins |
| A template version | Never while something pins it. A retired version nothing pins goes after the tenant's retention |
| A skill version | Never while a published template names it |
| Ingestion messages | After 30 days, or the tenant's setting; by monthly partition |
| Cache rows, quarantined uploads | After 90 and 30 days |
| A user's memory | On request, in one call: `DELETE /rag/v1/memories/users/{subject}` removes the messages and items of that end user and their records |
| A tenant | On request, in one resumable operation: every row, every record of every collection, every blob under its prefix, with a report of counts and a completeness check ([Security model](security-model.md#erasure-and-export)) |

## Related

- [System overview](system-overview.md) · [Ingestion pipeline](ingestion-pipeline.md) · [Security model](security-model.md) · [Database and migrations](../operate/database-and-migrations.md)
- Design: [design 02](../../../design/design/02-domain-and-data-design.md), [L02](../../../design/low-level-design/L02-database.md), [L03](../../../design/low-level-design/L03-search-index-and-storage.md)
