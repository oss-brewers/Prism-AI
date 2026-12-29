# 02 — Domain and Data Design

What Prism-RAG stores, where, and the rules that keep it consistent. Three stores hold it: PostgreSQL (the schema `prism_rag` by design; the baseline's tables are in the connection's schema until the database tiers run, [L02](../low-level-design/L02-database.md), section 1.1), the search store, and the blob store. The model is the platform's, described in its domain and data design (`docs/design/02-domain-and-data-design.md` of the platform, at the tag `prism-rag-platform-fixed-point`); this document gives the model of the context layer and marks what changes.

## 1. The model in one page

![The main records. INDEX_RECORD lives in the search store, everything else in PostgreSQL](images/domain-model.svg)

*Figure 1. The main records. `INDEX_RECORD` lives in the search store, everything else in PostgreSQL.*

## 2. Tenancy in the data

| Topic | As built | Context layer |
|---|---|---|
| The tenant | `workspace_id uuid`, a row of the platform's own `workspaces` table | `tenant_id character varying(64)`: the caller's `tenant_id`, opaque, a `TenantId` of 1 to 64 characters of `[A-Za-z0-9._-]`, compared ordinally. Prism-RAG has no table of tenants. A row in `tenants` appears only when a limit, a setting or its own domains are stored for one, or for every tenant when only known tenants are admitted |
| In the application | A named query filter and a save guard on every tenant-owned entity | Stays, on `ITenantOwned` |
| In the database | Forced row-level security, policy `workspace_isolation`, on the session settings `prismrag.workspace_id` and `prismrag.scope` | Forced row-level security, policy `tenant_isolation`, on the session settings `prism.tenant_id` and `prism.system_scope`, named in one constant, under an application role that owns no table |
| In the search and blob stores | `IndexScope(workspace, datasets)` is mandatory on every call; blob keys start with `ws/{workspace}/` | `IndexScope(tenant, datasets)` on every call, the tenant a keyword string in every provider; blob keys start with `t/{tenant}/` |
| Crossing tenants | `SystemScope` with `AcrossWorkspaces()`, for maintenance only | Stays: `KnowledgeScope.BeginSystem`. A request handler that must act in another tenant (an operator's erasure) crosses through `TenantCrossing`: an architecture rule keeps the system scope out of request handlers |
| Owners and actors | `owner_user_id uuid`, a row of `users` | `owner_subject text`: a principal's subject, a string of 1 to 200 characters. A key acts as the subject that created it |

The tenant became a string in work package C6.1 and owners became subjects in C6.2. Both were done in place, by migrations that move every table's column without losing rows (schema 2.0, then 3.0; [L02](../low-level-design/L02-database.md), section 2.1): a tenant that was a workspace is its UUID's text, and its secrets still decrypt. The baseline that replaced the platform's migrations in C7.1 ([document 11](11-traceability-test-strategy-and-plan.md)) starts from this form, at schema version 1.0; a database made before it is refused by the migrator and recreated, its data brought across by the import tool.

## 3. Aggregates

| Aggregate | Module | Invariants | State |
|---|---|---|---|
| `Dataset` | Knowledge | A name unique for its owner. One embedding model and dimension, fixed once a document is indexed, changed only by re-embedding. An ordered list of pinned ingestion template versions, of which the last has no `match` | Changed: `parsing_mode` becomes the pinned list |
| `Document` | Knowledge | A blob. A status that follows its latest run. `active_generation`, 0 before the first. At most one run that is queued or running | Stays |
| `DocumentGeneration` | Knowledge | A number unique in its document. A state: building, active, retiring, removed. The configuration hash and the stage results it was made from | Stays |
| `File`, `Folder` | Knowledge | A name unique in its folder. A file is a reference to a blob | Stays |
| `Template`, `TemplateVersion` | Templates | A name unique in its tenant and kind. A version is immutable, identified by its content hash. States: draft, published, retired | New |
| `Skill`, `SkillVersion` | Templates | A name unique in its tenant. A version is the hash of its files | Changed: from the skill space index of the Agents module, with versions |
| `IngestionRun` | Ingestion | One document, one target generation, one configuration hash. Stages in order | Changed: `pipeline_ref` and `workflow_run_id` become `template_version_id`; the stage list gains `extract` and `embed` |
| `Artifact`, `ArtifactEdge` | Compilation | A key unique in its dataset, kind and document. Its sources are chunk identifiers of the dataset | Changed: gains an access summary; new kinds `entity`, `community` |
| `Memory` | Memory | Its embedding model and types are fixed once it holds messages. A size limit | Changed: `extraction` names a template |
| `DataSource`, `DataSourceLink` | Connectors | A link joins one source and one dataset, with a scope, a schedule and a cursor. One running sync for a link | Stays |
| `Grant` | Access | One role for a principal (a kind, `user` or `group`, and the subject or group as a string) on a resource | Changed: from `resource_grants`, with principals as strings |
| `ApiKey` | Access | A hash with a lookup prefix (`prk_<prefix>_<secret>`), permissions, an optional dataset scope, an expiry; it acts as the subject that created it | Changed: permissions in place of scopes, and its creator's subject |

## 4. Tables

[L02](../low-level-design/L02-database.md) gives the columns. *Leaves* tables are dropped from this schema.

| Module | Tables | State |
|---|---|---|
| Knowledge | `datasets`, `documents`, `document_generations`, `blobs`, `files`, `folders`, `upload_sessions`, `quarantined_uploads`, `dataset_rows`, `chunk_overrides` | Stays |
| Knowledge | `dataset_templates` | New: a dataset's ordered pins |
| Templates | `templates`, `template_versions`, `skills`, `skill_versions`, `skill_files` | New |
| Ingestion | `ingestion_runs`, `ingestion_stage_runs`, `ingestion_messages`, `embedding_cache`, `enrichment_cache`, `search_operations`, `search_migrations` | Stays |
| Ingestion | `pipelines`, `pipeline_versions` | Leaves: their content becomes templates |
| Compilation | `artifacts`, `artifact_edges`, `compile_backlog`, `compile_runs`, `compilation_cache` | Stays |
| Compilation | `compilation_template_groups`, `compilation_templates` | Left in C7.1, with their routes: compilation templates take their place. Nothing is converted, since a database made before the baseline is refused |
| Retrieval | `evaluation_sets`, `evaluation_runs`, `saved_queries` | Stays |
| Memory | `memories`, `memory_messages`, `memory_items` | Stays |
| Connectors | `data_sources`, `data_source_links`, `sync_runs`, `source_items` | Stays |
| Access | `api_keys`, `grants`, `host_data_protection_keys` | Changed, from the Identity module's `api_keys` and `resource_grants`; the hosts' key ring stays |
| Platform | `tenants`, `quotas`, `quota_usage`, `platform_settings`, `tenant_settings`, `operations`, `webhook_subscriptions`, `webhook_deliveries`, `host_heartbeats` | Changed |
| Infrastructure | `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`; the queue plugin's `jobs`, `job_dead_letters`, `job_fair_keys`, `leases`, `bus_*` | Stays |
| — | `runs`, `run_events`, `pending_requests`, `workflow_checkpoints`, `run_effects` | Leaves: no run host |
| — | The 15 other tables of Identity; the 6 of Models; `audit_events`; the tables of Agents, Conversations and Channels | Leaves |

Reading the code found places where the as-built design and the schema differ: enumerations are not held by check constraints, their stored casing is mixed, and four tables the design lists (`metadata_fields`, `tags`, `dataset_commits`, `dataset_commit_items`) do not exist. The baseline settles each: check constraints on every enumeration, lower case everywhere, and no table the code does not use. As built in C7.1, every enumeration property is checked lower-case text (`EnumColumnConvention`); columns the code keeps as strings with constants are not checked ([L02](../low-level-design/L02-database.md), section 1.1).

## 5. The search store

### 5.1 Collections and records

| Topic | Design | State |
|---|---|---|
| Collections | `chunks_d{n}` and `memory_d{n}`, one for each embedding dimension, cosine similarity, shared by all tenants | Stays |
| The envelope of a record | `id`, the tenant, `dataset_id`, `document_id`, `generation` | Stays |
| A record's identifier | A short hash of the chunk's identifier and its generation. A chunk's identifier is a short hash of the document, the kind, the ordinal and the hash of its text | Stays |
| Fields | Keyword: `kind`, `parent_id`, `image_ref`, `lang`, `source_url`, `chunk_id`; keyword lists: `tags`, `heading_path`, `acl_principals`; text: `text`, `title`, `summary`, `keywords`, `questions`; numbers: `ordinal`, `token_count`, `pages`, `priority`, `priority_share`; flags: `available`, `is_manual`; JSON: `tag_features`, `positions`, `metadata`; `updated_at`; `vector` | Stays |
| Kinds, as built | `text`, `table`, `figure`, `child`, `qa`, `record`, `slide`, `whole`, `summary`, `tree_node`, `claim` | Stays |
| Kinds, added | `wiki` (a wiki page: specified by the platform, and not indexed in its code), `entity`, `community`, and the record kinds an extraction template declares | New |
| Access | `acl_principals`: absent for an open record; otherwise `restricted` and the principals who may read it | Changed: principals are strings from the caller's token, not user and group UUIDs |

### 5.2 Generations

The protocol is the platform's and does not change.

| Step | Does |
|---|---|
| 1 | Set the document's `indexing_generation` to the new number. Wait the guard delay (3 seconds) |
| 2 | Upsert the new generation's records, in batches of 500 |
| 3 | In one transaction: `active_generation` becomes the new number, and `indexing_generation` the old |
| 4 | Wait the guard delay. Delete the records of every other generation of the document |
| 5 | Wait the guard delay. Clear `indexing_generation` |

A search drops a hit of a document that is in the transition set (those with `indexing_generation` set, cached for 2 seconds) when the hit's generation is not the document's active one. So a search sees one whole generation of a document, never two halves.

Compiled records (`summary`, `tree_node`, `claim`, and the new `entity` and `community`) of dataset scope are not of a document's generation. They carry the generation of the compile run that wrote them, and a run replaces its predecessor's records by the same switch, with the dataset as the unit.

## 6. The blob store

| Prefix under `t/{tenant}/` | Holds | State |
|---|---|---|
| `cas/{first two of the hash}/{hash}` | Content, addressed by its SHA-256 | Stays |
| `doc/{document}/stage/{stage}/{key}/{file}` | A stage's result: `parsed.json`, `chunks.jsonl`, compressed | Stays; `extract` joins the stages |
| `doc/{document}/img/{hash}.{ext}` | Images a parser extracted | Stays |
| `artifact/…`, `preview/{hash}.{ext}`, `tmp/{id}`, `quarantine/{id}` | Artifacts' large bodies, previews, temporary files, quarantined uploads | Stays |
| `skill/{skill}/{version}/{path}` | A skill's files | New |
| `avatar/…`, `run/…` | — | Leaves |

`platform/models/{pack}/{file}` holds the layout model pack, outside any tenant. A collector removes content that nothing has referred to for 24 hours.

## 7. Caches that save model calls

| Cache | Key | Kept | State |
|---|---|---|---|
| `embedding_cache` | Tenant, model, hash of the text | 90 days from creation | Stays |
| `enrichment_cache` | Tenant, and a key of content hash, prompt hash and model | The same | Stays; also holds extraction results, keyed by content hash, template identity and model |
| `compilation_cache` | Tenant, and a key of the contribution | The same | Stays |
| Query rewrites, translations, grades | Model, prompt, input; in the distributed cache | 10 minutes | Stays; grades are new |

## 8. Events

Integration events leave through the outbox, in the transaction that caused them.

| Event | When | State |
|---|---|---|
| `knowledge.dataset_created`, `_updated`, `_deleted`; `knowledge.documents_uploaded`, `_deleted` | — | Stays |
| `ingestion.document_ingested`, `ingestion.document_failed`, `ingestion.progress` | — | Stays |
| `connectors.sync_completed` | — | Stays |
| `compilation.completed` | A dataset-scope compile run ends | New |
| `templates.published`, `templates.retired` | — | New |
| `memory.items_extracted` | — | New |

Subscribers are the modules themselves, the event streams of the API, and outbound webhooks.

## 9. Deletion and retention

| Record | When it goes |
|---|---|
| A document | On request: its records, stage results, rows, overrides and source item; then content whose reference count reaches zero, after the collector's grace period |
| A dataset | As its documents, then its artifacts, backlog, evaluation sets and pins |
| A generation | When the switch after it completes |
| A template version | Never while a dataset pins it. A retired version that nothing pins goes after the tenant's retention |
| A skill version | Never while a published template names it |
| Ingestion messages | After 30 days, or the tenant's setting; by monthly partition |
| Cache rows | After 90 days |
| A quarantined upload | After 30 days |
| A user's memory | On request, in one call: messages and items with that user, and their records |
| A tenant | On request, in one operation: every row, every record of every collection with that tenant, every blob under its prefix. The operation reports counts and can be resumed |
