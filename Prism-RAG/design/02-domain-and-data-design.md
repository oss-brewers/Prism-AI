# 02 — Domain and Data Design

## 1. Bounded contexts

Each module in `01-architecture-overview.md` section 6 is a bounded context that owns its tables. No module reads another module's tables; it calls the owning module's contract or reacts to its events.

| Context | Aggregates (root → parts) | Key invariants |
|---|---|---|
| **Identity** | `User`; `Workspace` → `Membership`, `Invitation`; `ApiKey`; `EmbedToken` | One personal workspace per user. A workspace always has exactly one owner. Key and token secrets exist only as hashes. |
| **Models** | `ProviderInstance` → `InstanceModel`; `DefaultModels`; `ModelGroup` → members | Instance name unique per workspace and provider. A default model must be enabled and have the capability. A group's name is unique per workspace; its members are enabled chat models of the workspace's instances, never another group. |
| **Knowledge** | `Dataset`; `Document` → `DocumentGeneration`; `Folder`; `File`; `Blob`; `TagSet` | Dataset name unique per owner. A document has at most one active generation. A blob is deleted only at reference count zero. The embedding model is immutable while incompatible chunks exist. |
| **Ingestion** | `IngestionPipeline` → `IngestionPipelineVersion`; `IngestionRun` → `StageRun` | Published versions are immutable. At most one non-terminal run per document. |
| **Compilation** | `TemplateGroup` → `Template`; `Artifact`; `CompileBacklogItem` | Artifact identity is (dataset, kind, document, slug): a document-scope artifact's slug is its document's. Manual edits are flagged and survive unrelated compiles. |
| **Retrieval** | `EvaluationSet` → `EvaluationCase`; `EvaluationRun` | Stateless services otherwise. |
| **Conversations** | `Assistant`; `Conversation` → `Message` → `Reference`, `Feedback`; `SearchApp` | Messages are append-only except deletion of a whole exchange. |
| **Agents** | `Agent` → `AgentVersion`; `AgentSession`; `Run` → `RunEvent`, `PendingRequest`; `Webhook`; `Schedule`; `McpServer`; `ToolCredential` | Published versions are immutable. Run events are append-only with gap-free sequence per run. |
| **Memory** | `Memory` → `MemoryMessage`, `MemoryItem` | Embedding model and types are fixed once messages exist. Size limit enforced with FIFO eviction. |
| **Connectors** | `DataSource` → `Link`; `SyncRun`; `SourceItem` | One active sync per link. Source item identity is (link, external id). |
| **Channels** | `Channel`; `ChannelConversation` | One session per platform conversation, whose messages are answered one at a time. |
| **Platform** | `Setting`; `AuditEvent`; `Quota`; `WebhookSubscription` → `Delivery`; `Operation` | Audit events are append-only. |

## 2. Core entity relationships

```mermaid
erDiagram
    WORKSPACE ||--o{ MEMBERSHIP : has
    USER ||--o{ MEMBERSHIP : joins
    WORKSPACE ||--o{ PROVIDER_INSTANCE : configures
    WORKSPACE ||--o{ DATASET : owns
    DATASET ||--o{ DOCUMENT : contains
    DOCUMENT ||--o{ DOCUMENT_GENERATION : "indexed as"
    DOCUMENT }o--|| BLOB : "original"
    FILE }o--|| BLOB : "content"
    FILE ||--o{ DOCUMENT : "linked as"
    DATASET }o--o| PIPELINE_VERSION : "parses with"
    DOCUMENT ||--o{ INGESTION_RUN : "processed by"
    DATASET ||--o{ ARTIFACT : "compiled into"
    WORKSPACE ||--o{ ASSISTANT : owns
    ASSISTANT }o--o{ DATASET : searches
    ASSISTANT ||--o{ CONVERSATION : has
    CONVERSATION ||--o{ MESSAGE : contains
    MESSAGE ||--o{ REFERENCE : cites
    WORKSPACE ||--o{ AGENT : owns
    AGENT ||--o{ AGENT_VERSION : "published as"
    AGENT ||--o{ AGENT_SESSION : has
    AGENT_SESSION ||--o{ RUN : has
    RUN ||--o{ RUN_EVENT : emits
    RUN ||--o{ WORKFLOW_CHECKPOINT : "saved as"
    WORKSPACE ||--o{ MEMORY : owns
    WORKSPACE ||--o{ DATA_SOURCE : configures
    DATA_SOURCE ||--o{ LINK : "feeds"
    LINK }o--|| DATASET : into
    LINK ||--o{ SOURCE_ITEM : tracks
    SOURCE_ITEM }o--o| DOCUMENT : "materialised as"
```

Chunks are not a relational entity: they live in the search index (section 5) and, durably, as stage results in the blob store (section 6).

## 3. Conventions

| Topic | Rule |
|---|---|
| Naming | `snake_case` tables and columns (EF Core naming convention plugin); plural table names |
| Keys | `uuid` primary keys generated in the application as UUID version 7 (`Guid.CreateVersion7()`), giving time-ordered inserts. Wrapped in strongly typed identifiers (`DatasetId`, `DocumentId`, …) with EF value converters |
| Tenancy column | Every workspace-owned table has `workspace_id uuid not null`, first column of every secondary index |
| Timestamps | `timestamptz`; `created_at`, `updated_at` set by an interceptor from `TimeProvider` |
| Authorship | `created_by`, `updated_by` (user or service principal) set by the same interceptor |
| Concurrency | PostgreSQL `xmin` as the EF concurrency token, a shadow property of that name on every entity with a table, surfaced to the API as an entity tag; an append-only row (`[AppendOnlyRow]`, such as a usage event) has none, as nothing updates it and PostgreSQL cannot return a system column from an insert into a partitioned table |
| Foreign keys | Declared within a module with explicit delete behaviour. Across modules, identifiers are stored without a database foreign key and integrity is kept by events |
| Enumerations | Stored as short text values, validated by check constraints |
| Structured settings | `jsonb` columns mapped to typed owned objects with a `schema_version` property, their keys in snake case like the columns; never untyped dictionaries in code |
| Soft delete | Only where recovery or audit requires it (`datasets`, `documents`, `agents`, `assistants`): `deleted_at`, filtered by a global query filter, purged by a background job after the grace period |
| Text search on names | `citext` or lower-case functional indexes |
| Large or append-heavy tables | Declarative range partitioning by month (`run_events`, `usage_events`, `audit_events`, `ingestion_messages`, `webhook_calls`) with retention by dropping partitions |

## 4. Relational schema

Columns common to all tables (section 3) are omitted. `ws` marks workspace-owned tables.

### 4.1 Identity

| Table | Key columns | Notes |
|---|---|---|
| `users` | `email` (unique, case-insensitive), `display_name`, `password_hash`, `status` (active, disabled, deleted), `is_platform_admin`, `email_confirmed`, `locale`, `time_zone`, `theme`, `avatar_blob`, `failed_sign_ins`, `locked_until`, `created_at`, `last_sign_in_at`; `mfa_state` jsonb (FR-ID-005: the secret store's reference of the authenticator app's secret, never the secret; the last time step a code was accepted in; a secret being set up; the SHA-256 hashes of the unused recovery codes) | `password_hash` null for external-only accounts |
| `user_passkeys` | `user_id`, `credential_id` bytea (unique), `public_key` bytea (COSE), `name`, `sign_count`, `transports` text[], `is_user_verified`, `is_backup_eligible`, `is_backed_up`, `attestation_object`, `client_data_json`, `created_at`, `last_used_at` | WebAuthn credentials registered through ASP.NET Core Identity's passkey handler (FR-ID-005); only the public key is kept |
| `user_logins` | `user_id`, `provider`, `provider_subject` (unique pair) | External identities |
| `user_tokens` | `user_id`, `purpose` (password reset, email confirmation), `token_hash` (unique), `expires_at`, `used_at` | Single-use emailed tokens; only the SHA-256 of a token is kept |
| `user_sessions` | `id` (the SHA-256 of the cookie's key), `user_id`, `ticket` bytea, `created_at`, `last_seen_at`, `expires_at` (sliding), `absolute_expires_at`, `revoked_at` | Server-side cookie sessions; revocation ends them at once |
| `workspaces` | `name`, `owner_user_id`, `is_personal`, `created_at`, `deleted_at`; `settings` jsonb (`requireMfa` with FR-ID-005; default sharing and retention with the features that use them) | One personal workspace per user among those not deleted (a unique partial index). A deleted workspace has no members left; each module removes its rows on `identity.workspace_deletion_requested` (section 11) |
| `workspace_members` | `workspace_id`, `user_id` (unique pair), `role` (owner, admin, editor, viewer), `joined_at`, `source` (`Manual`, or `Group` for a membership a directory group grants, FR-ID-007) | Decides who enters a workspace, so it is read before any workspace scope exists: no row-level security, like the outbox (section 7) |
| `invitations` | `workspace_id`, `email`, `role`, `token_hash` (unique), `invited_by`, `created_at`, `expires_at`, `status` (pending, accepted, declined, revoked), `closed_at` | Only the SHA-256 of a token is kept; a pending invitation past `expires_at` is expired. Read by its token before any scope exists: no row-level security |
| `api_keys` | `workspace_id`, `user_id`, `name`, `prefix` (8 chars, unique), `key_hash`, `scopes` text[], `resource_scope` text[] (`kind:id`), `expires_at`, `last_used_at`, `revoked_at`, `created_at` | Lookup by prefix, constant-time hash compare. Found by its prefix before any workspace scope exists, so it carries no row-level security; its handlers filter by user and workspace |
| `embed_tokens` | `workspace_id`, `resource_kind`, `resource_id`, `token_hash` (unique), `allowed_origins` text[], `expires_at`, `revoked_at`, `created_by`, `created_at` | The token is sealed by the host's Data Protection and only its hash is kept; found by the id in its seal before any scope exists, so no row-level security |
| `scim_tokens` | `name`, `prefix` (8 chars, unique), `token_hash`, `created_by`, `created_at`, `expires_at`, `last_used_at`, `revoked_at` | Provisioning tokens of identity providers (FR-ID-007), of the platform, not a workspace; looked up by prefix, constant-time hash compare |
| `host_data_protection_keys` | `id`, `friendly_name`, `xml` (one key or revocation, encrypted with the key-encryption key), `created_at` | The hosts' own Data Protection key ring (session cookies, anti-forgery, embed tokens; design 07, section 4), shared by every host; system-wide, so no row-level security (D-R1-01, relational schema 1.18) |
| `scim_users` | `user_id` (key), `user_name`, `external_id`, `created_at`, `updated_at` | The identity provider's `userName` and id for an account it provisioned or took over (FR-ID-007) |
| `groups` | `display_name`, `external_id`, `created_at`, `updated_at` | Directory groups an identity provider provisions (FR-ID-007); of the platform, so that grants on resources can name them too (WP-10.2) |
| `group_members` | `group_id`, `user_id` (key pair) | |
| `group_workspace_roles` | `group_id`, `workspace_id` (key pair), `role` (admin, editor, viewer) | The role a group's members hold in a workspace, as a platform administrator mapped it; the memberships it grants have `source` `Group` |
| `resource_grants` ws | `resource_kind` (dataset, agent, pipeline, memory, search_app), `resource_id`, `principal_kind` (user, group), `principal_id`, `role` (viewer, editor, admin), `granted_by`, `created_at`, `updated_at`; unique (`workspace_id`, `resource_kind`, `resource_id`, `principal_kind`, `principal_id`) | Explicit grants of a role on one resource (FR-ID-024, WP-10.2), which the permission service reads after the role matrix (design 07, section 3.1); a group is one of `groups`, and its members who belong to the workspace hold the grant. Under the workspace's row-level security |

### 4.2 Models

| Table | Key columns | Notes |
|---|---|---|
| `provider_instances` ws | `provider_id` (plugin id), `name` (unique per workspace + provider), `base_url`, `region`, `settings` jsonb, `secret_ref`, `credential_hint` (the masked end of the credential, so that a listing never reveals it), `credential_version` (raised by every change a client is made from: endpoint, region, settings or credential) | |
| `instance_models` ws | `instance_id`, `model_name`, `capabilities` (flags), `context_window`, `max_output_tokens`, `dimensions`, `tokenizer_id`, `enabled`, `is_manual`, `extra` jsonb | Overrides and manually added models; discovered models are cached, not stored |
| `default_models` ws | `capability`, `model`, `instance`, `provider` (unique per workspace + capability) | A default names its instance; renaming the instance renames it, deleting the instance removes it |
| `model_groups` ws | `name` (unique per workspace), `description`, `members` (`jsonb`: the members' model references in the order they are tried, one to ten) | Failover chain (FR-MOD-013), named `name@workspace@group`; a default may name a group, which renaming the group renames and deleting it removes. The members are one ordered list read and written whole, so they are a column of the group, not a table of their own |
| `usage_events` ws (partitioned) | `occurred_at`, `user_id`, `kind`, `feature`, `resource_id`, `provider`, `instance`, `model`, `input_tokens`, `output_tokens`, `cached_tokens`, `reasoning_tokens`, `units`, `duration_ms`, `outcome` | Written in batches by `DatabaseUsageSink`; kept 13 months (`PrismRag:Models:Usage:EventRetentionMonths`); append-only, so without a row version |
| `usage_daily` ws | `day`, `kind`, `feature`, `provider`, `instance`, `model`, `user_id` (the empty id for the platform's own work); `calls`, `failures`, the sums and `units` (the bytes of the documents uploaded, the pages parsed: kinds `document-upload` and `document-pages`, which the report counts apart from model calls, FR-ADM-006) | Rolled up by the scheduler role every hour from yesterday's and today's events, replacing what it held for them; kept beyond the events, and read by the report for older days |

### 4.3 Knowledge

| Table | Key columns | Notes |
|---|---|---|
| `datasets` ws | `owner_user_id`, `name`, `name_key` (the name trimmed and case-folded), `description`, `avatar_blob`, `language`, `sharing_scope`, `embedding_model` (reference), `embedding_dimensions`, `priority`, `parsing_mode` jsonb (template id or pipeline version id + parser, chunker, extractor, indexer settings), `metadata_config` jsonb, `is_tag_source` (FR-DS-010; the tag set a dataset is tagged from is named in `parsing_mode`, enrichment `autoTags.tagSource`, WP-7.10), `stats` jsonb (documents, chunks, tokens, bytes), `deleted_at` | Unique (`workspace_id`, `owner_user_id`, `name_key`) where not deleted |
| `blobs` ws | `sha256`, `size_bytes`, `media_type`, `storage_key`, `ref_count` | Unique (`workspace_id`, `sha256`) |
| `folders` ws | `parent_id`, `name`, `name_key` (the name trimmed and upper-cased), `path` (the ids from the root down, each between slashes), `created_by` | Unique (`workspace_id`, `parent_id`, `name_key`) with nulls not distinct, the root counting as one folder; index on `path`, whose prefix finds a folder's descendants |
| `files` ws | `folder_id`, `name`, `name_key`, `blob_id`, `size_bytes`, `media_type`, `source` (upload, url, connector), `source_url`, `created_by` | Unique (`workspace_id`, `folder_id`, `name_key`) with nulls not distinct; a file holds a reference to its blob, as each document linked from it does (`documents.file_id`) |
| `documents` ws | `dataset_id`, `file_id`, `blob_id`, `name`, `media_type`, `size_bytes`, `status` (pending, queued, running, succeeded, failed, cancelled), `enabled`, `active_generation` int, `indexing_generation` int null, `overrides` jsonb, `metadata` jsonb, `source_url` (the item's address at its source, for a document a connector brought in; the index's `source_url`), `access` jsonb null (FR-CON-011, WP-10.2: the source's principals, how many platform principals they map to and how many map to none; null for a document every reader of its dataset may read), `access_principals` text[] null (the platform principals with the `restricted` marker, as its index records carry them in `acl_principals`), `stats` jsonb (pages, chunks, tokens), `last_run_id`, `thumbnail_blob`, `uploaded_by`, `deleted_at` | Partial index on (`dataset_id`) where `indexing_generation is not null` — the *transition set* (section 5.3) |
| `document_generations` ws | `document_id`, `generation`, `state` (building, active, retiring, removed), `config_hash`, `content_hash`, `chunk_count`, `stage_results` jsonb (blob keys of parsed, chunks, enrichment) | |
| `chunk_overrides` ws | `dataset_id`, `document_id`, `generation`, `chunk_id` (the chunk's own id, which its records name in `chunk_id`), `kind` (edit, add, disable, delete), `patch` jsonb (text, keywords, questions, tags, and the place of an added chunk), `created_at`, `updated_at` | Unique (`document_id`, `chunk_id`, `kind`): a later edit merges into the edit; an edit of a chunk added by hand merges into its addition. Manual changes, applied again and kept by an index rebuild, dropped when any other run's generation becomes active (FR-CHK-006) |
| `metadata_fields` ws | `dataset_id`, `key`, `type`, `allowed_values`, `source` (manual, generated, builtin, connector) | |
| `tags` ws | `dataset_id`, `name`, `chunk_count` | For tag-set datasets |
| `dataset_commits`, `dataset_commit_items` ws | commit `message`, `created_by`; item `path`, `blob_id`, `change` | Dataset versions (P3) |

### 4.4 Ingestion

| Table | Key columns | Notes |
|---|---|---|
| `pipelines` ws | `name`, `sharing_scope`, `draft` jsonb (canvas document), `draft_hash` | |
| `pipeline_versions` ws | `pipeline_id`, `number`, `definition` jsonb, `definition_hash`, `notes`, `published_by` | Immutable |
| `ingestion_runs` ws | `document_id`, `dataset_id`, `trigger` (manual, upload, sync, reapply, rebuild), `pipeline_ref`, `config_hash`, `target_generation`, `status`, `stage`, `progress` (0–100), `attempt`, `cancel_requested`, `started_at`, `finished_at`, `error` text, `counters` jsonb, `workflow_run_id`, `version` | Unique partial index: one non-terminal run per document. `version` comes from the sequence `ingestion_progress_sequence` at every change, and a progress stream resumes after it |
| `ingestion_stage_runs` ws | `run_id`, `position`, `stage`, `status`, `started_at`, `finished_at`, `duration_ms`, `counters` jsonb, `result_blob`, `warnings` jsonb, `error` | One row per stage of each attempt, in the order they began |
| `ingestion_messages` ws (partitioned) | `run_id`, `sequence`, `at`, `level`, `stage`, `text` | User-visible log; never the document's content |
| `embedding_cache` ws | `model_key`, `text_sha256`, `vector` bytea, `last_used_at`, `dataset_id`, `document_id` (whose text first made the vector) | Evicted by age and size; an entry goes with the document or dataset that made it (NFR-PRIV-003) |
| `enrichment_cache` ws | `key` (SHA-256 of the enricher, the model and the enricher's key of the content, settings and prompt), `value` text, `created_at`, `dataset_id`, `document_id` | What an enricher answered (FR-ENR-006); evicted by age with the embedding cache, and with the document or dataset that made it |
| `search_operations` ws | `id` (the operation's), `kind` (`search.migrate`, `search.verify`, `search.rebuild`, `dataset.reembed`), `dataset_id`, `request` jsonb, `created_at`, `finished_at`, `failed_at` | What a maintenance operation of the search store was asked to do, which its job reads (design 03 §13.1); an unfinished re-embedding of a dataset keeps its documents from being parsed (FR-DS-004) |
| `search_migrations` | `target` (provider key), `completed` jsonb (dataset ids), `started_at`, `updated_at`, `finished_at` | The cursor of a migration into another store, which a stopped migration carries on from; of no workspace, as a migration copies them all |

### 4.5 Compilation

| Table | Key columns |
|---|---|
| `compilation_template_groups` ws | `name`, `description`, `sharing_scope` |
| `compilation_templates` ws | `group_id`, `kind` (tree, page_index, mind_map, graph, timeline, wiki, skills), `global_rules`, `settings` jsonb |
| `artifacts` ws | `dataset_id`, `document_id` null, `kind`, `slug`, `title`, `parent_id`, `body` jsonb or `body_blob`, `summary`, `sources` jsonb (chunk ids), `content_hash`, `is_manual`, `generation`, `updated_reason` |
| `artifact_edges` ws | `dataset_id`, `from_id`, `to_id`, `relation`, `weight`, `sources` jsonb |
| `compile_backlog` ws | `dataset_id`, `document_id` null, `kind`, `reason` (added, changed, removed, manual), `enqueued_at`, `claimed_by`, `claimed_until` |
| `compile_runs` ws | `dataset_id`, `kind`, `status`, `counters` jsonb, `error`, `workflow_run_id` |

### 4.6 Retrieval and Conversations

| Table | Key columns |
|---|---|
| `evaluation_sets` ws, `evaluation_runs` ws, `saved_queries` ws | set `dataset_id`, `name`, `cases` jsonb (each `question`, `documents`, `passages`); run `set_id`, `settings` jsonb, `metrics` jsonb, `cases` jsonb (each case's rank, recall, reciprocal rank, nDCG and results), `ran_at`; saved query `dataset_id`, `name`, `question`, `settings` jsonb. The Retrieval module's own context (WP-7.11); the cases are kept with their set, and no reference answer is kept |
| `assistants` ws | `owner_user_id`, `name`, `description`, `avatar_blob`, `chat_model`, `generation` jsonb, `greeting`, `dataset_ids` jsonb, `system_prompt`, `variables` jsonb, `retrieval` jsonb, `empty_response`, `features` jsonb (citations, tts, related questions, multi-turn, keyword analysis, cross-language), `web_search` jsonb (provider, results per message, the reference of its key in the secret store; WP-7.11), `agentic` jsonb (decision model, template), `published` jsonb, `deleted_at` |
| `conversations` ws | `assistant_id`, `owner_user_id` (or `external_user`, with the published channels), `title`, `titled_by_user`, `titled_automatically`, `session_state` jsonb, `message_count`, `next_seq`, `channel_ref` (with the channels), `created_at`, `last_message_at`; index (`assistant_id`, `owner_user_id`, `last_message_at`) |
| `messages` ws | `conversation_id`, `seq` (unique per conversation, never reused), `role`, `content`, `reasoning`, `mode`, `usage` jsonb, `finish_reason`, `citations` jsonb (the cited spans), `references` jsonb (the sources the spans cite: `id` (ordinal), `kind` (corpus, web), `chunk_id`, `document`, `dataset`, `document_name`, `pages`, `positions`, `score`, `source_url`), `feedback` jsonb (`rating`, `comment`), `created_at`; `effort`, `attachments` jsonb and `run_id` arrive with the work packages that use them |

A message's references and feedback are kept as JSON on the message (WP-4.7): they are always read with it, never queried apart from it, and a conversation is its creator's alone, so an answer has one rating at most.
| `search_apps` ws | `name`, `dataset_ids`, `retrieval` jsonb, `model`, `features` jsonb, `sharing_scope`, `published` jsonb |

### 4.7 Agents

| Table | Key columns | Notes |
|---|---|---|
| `agents` ws | `owner_user_id`, `name`, `description`, `kind` (conversational, task, webhook), `sharing_scope`, `tags` text[] (GIN index), `draft` jsonb, `draft_hash`, `published_version` (the number of the version runs use), `next_version`, `deleted_at` | |
| `agent_versions` ws | `agent_id`, `number` (unique per agent), `name`, `notes`, `definition` jsonb, `definition_hash`, `published_by`, `published_at` | Immutable but for `name`; the published one is not deleted |
| `agent_templates` | `slug` and `locale` (the key), `title`, `description`, `category`, `kind`, `definition` jsonb | Seeded, global: the migrator's seed `agent-templates` adds and refreshes the templates the build embeds |
| `agent_sessions` ws | `agent_id`, `user_id` or `external_user`, `title`, `variables` jsonb, `session_state` jsonb (the framework's state of each agent node, by node), `channel_ref`, `turns`, `next_seq`, `deleted_at` | A user's own; deleted with its messages and attachments |
| `session_messages` ws | `session_id`, `seq` (unique per session), `role`, `content`, `attachments` uuid[], `run_id` (one message per run and role) | The assistant's message is a run's content events, written when the run ends |
| `runs` ws | `kind` (agent, pipeline, compile, iteration_child), `definition_ref`, `definition_hash`, `session_id`, `parent_run_id`, `status`, `inputs` jsonb, `outputs` jsonb, `usage` jsonb, `error` jsonb, `step_count`, `depth`, `suspended_at`, `lease_owner`, `lease_until`, `host_state`, `cancel_requested`, `started_at`, `finished_at`, `trigger` | One table for all workflow runs. `status` is the service's projection; `depth` counts the levels of child runs above a run, and `suspended_at` is when it last came to rest suspended, which the suspension limit counts from (WP-6.2); `lease_owner`, `lease_until`, `host_state` (pending, running, suspended, completed, failed, cancelled, expired) and `cancel_requested` are the built-in host's |
| `run_events` ws (partitioned) | `run_id`, `seq` (unique pair), `type`, `executor_id`, `at`, `data` jsonb | Append-only; the host events of document 04, section 6.7, whose executor id names the node (`<type>:<nodeId>`) |
| `pending_requests` ws | `run_id`, `request_id`, `port_id`, `kind` (input, approval), `payload` jsonb, `answered_at`, `answer` jsonb | |
| `run_effects` ws | `run_id`, `effect_key` (unique pair), `started_at`, `completed_at` | The effects of a run's nodes by idempotency key (run, node, step, call index), recorded before the effect; a node whose effect must not be repeated asks for confirmation when it finds its key (document 04, section 6.4) |
| `workflow_checkpoints` ws | `run_id`, `checkpoint_id`, `parent_checkpoint_id`, `position`, `created_at`, `envelope` jsonb (format, framework version, definition hash, compressed flag, version, payload SHA-256), `payload` bytea | Section 4.8 |
| `agent_webhooks` ws | `agent_id`, `path_token`, `methods`, `security` jsonb, `secret_ref`, `ip_allow_list`, `response_mode`, `schema` jsonb | |
| `webhook_calls` ws (partitioned) | `webhook_id`, `at`, `source`, `outcome`, `run_id`, `latency_ms` | |
| `agent_schedules` ws | `agent_id`, `cron`, `time_zone`, `query`, `inputs` jsonb, `missed_run_policy`, `enabled`, `next_run_at` (partial index on the enabled), `last_run_at`, `last_run_id`, `last_error`, `created_by` | The scheduler finds the due rows across workspaces under the lease `agents.schedules`, then works in each one's workspace (WP-8.10) |
| `mcp_servers` ws | `name`, `transport`, `url`, `headers_secret_ref`, `settings` jsonb, `status` | |
| `tool_credentials` ws | `name`, `kind`, `secret_ref` | |
| `attachments` ws | `owner_kind` (`agent` until a run takes it, then `agent_session`), `owner_id`, `agent_id`, `created_by`, `blob_key`, `name`, `media_type`, `size_bytes`, `expires_at` | Run and conversation files; one no run took expires, one a session keeps goes with the session |

### 4.8 Workflow checkpoints

`PostgresCheckpointStore` maps the framework contract directly:

| Framework call | SQL effect |
|---|---|
| `CreateCheckpointAsync(sessionId, value, parent)` | Insert a row with a new `checkpoint_id` (UUID v7), `run_id = sessionId`, `parent_checkpoint_id`, compressed payload |
| `RetrieveCheckpointAsync(sessionId, key)` | Select by (`run_id`, `checkpoint_id`) |
| `RetrieveIndexAsync(sessionId, withParent)` | Select ids for the run, optionally filtered by parent, in the order they were made (`position`, an identity column: neither the time nor a version 7 id orders two checkpoints of one millisecond) |

Index on (`workspace_id`, `run_id`, `created_at` desc). A retention job keeps the latest checkpoint of finished runs and deletes the rest. The checkpoint store serves every workflow host (ADR-028). The other tables that keep a run alive — the lease columns of `runs`, `run_events`, `pending_requests` — belong to the built-in host; the Prism Workflow host keeps the corresponding records in a schema of its own, `prism_workflow`, in the same database (document 04, section 6.7).

### 4.9 Memory, Connectors, Channels

| Table | Key columns |
|---|---|
| `memories` ws | `owner_user_id`, `name`, `description`, `avatar_blob` (not built yet), `embedding_model`, `embedding_dimensions`, `chat_model`, `types` text[], `size_limit_bytes`, `size_bytes`, `forgetting_policy`, `extraction` jsonb, `isolation` (shared, per_user), `sharing_scope`, `last_seq`, `locked` (it ever held messages, which fixes its embedding model and types) |
| `memory_messages` ws | `memory_id`, `seq`, `agent_id`, `session_id`, `end_user`, `role`, `content`, `at`, `extracted_at`, `indexed_at`, `size_bytes` |
| `memory_items` ws | `memory_id`, `type` (semantic, episodic, procedural), `content`, `source_message_ids`, `end_user`, `agent_id`, `session_id`, `at`, `valid_from`, `valid_to`, `forgotten_at`, `indexed_at`, `size_bytes` |
| `data_sources` ws | `connector_id`, `name` (unique per workspace), `settings` jsonb (checked against the connector's schema), `status` (active, paused, needs_authorization), `auth_method`, `secret_ref`, `account`, `credential_expires_at`, `oauth_pending` jsonb (state, proof key, redirect, return path, started) |
| `data_source_links` ws | `data_source_id`, `dataset_id`, `scope` jsonb, `schedule` (interval such as `30m`, or five-field cron), `time_zone`, `prune_schedule`, `auto_parse`, `allow_large_deletions`, `status` (active, paused, awaiting_confirmation), `cursor` text, `next_sync_at`, `next_prune_at`, `last_sync_at` |
| `sync_runs` ws | `link_id`, `kind` (sync, prune, rebuild, permissions), `job_id`, `status` (running, succeeded, failed, throttled), `counters` jsonb, `checkpoint` text, `error`, `started_at`, `finished_at`; unique (`link_id`) where `status = 'running'` |
| `source_items` ws | `link_id`, `external_id` (unique pair), `fingerprint` (null fetches it again), `document_id`, `last_seen_snapshot`, `permissions` jsonb |
| `channels` ws | `owner_id` (the user it answers as), `plugin_id`, `name` (unique per workspace), `target_kind` (assistant, agent), `target_id`, `settings` jsonb, `secret_ref`, `enabled`, `group_mode` (mention, all), `runtime` jsonb (state, last error, connected at, next attempt) |
| `channel_conversations` ws | `channel_id`, `conversation_key` (unique pair), `session_id` (the assistant's conversation or the agent's session), `last_message_at` |

### 4.10 Platform

| Table | Key columns | Notes |
|---|---|---|
| `platform_settings`, `workspace_settings` ws | `key`, `value` jsonb, `updated_at`; the workspace table also `workspace_id` | Runtime settings: a workspace's value wins over the platform's, which wins over the default; a change notifies `prismrag_settings` in its transaction and every host evicts its cache |
| `audit_events` (partitioned) | `sequence`, `at`, `workspace_id`, `actor`, `action`, `target_kind`, `target_id`, `outcome`, `source_ip`, `details` jsonb, `prev_hash`, `hash` | Hash chain makes tampering evident: appends take an advisory lock, and each hash covers the previous one. Append-only (the application role may only insert, and a trigger refuses updates and deletes); a default partition takes months not yet made. Read across workspaces by platform administrators, so no row-level security |
| `quotas` ws, `quota_usage` ws | `quotas`: `kind`, `soft_limit`, `hard_limit` (a workspace's own limits; without a row the platform's defaults, runtime settings, apply); `quota_usage`: `kind`, `period_start` (the month, or a fixed date for a quota of state), `used`, `warned_at` | FR-ADM-007, WP-9.3. Pages and tokens a month are counted from what the usage sink records; storage, documents and concurrent runs are measured by the modules that keep them (`IQuotaMeasure`). Row-level security: a platform administrator sets a workspace's limits in its scope |
| `webhook_subscriptions` ws, `webhook_deliveries` ws | subscription `name`, `url`, `events` (text array), `secret_ref`, `enabled`, `created_by`; delivery `subscription_id` (cascade), `event_id` (the integration event's, the same for every subscription and attempt), `event_type`, `body` jsonb (the same for every attempt), `status` (pending, succeeded, failed), `attempts`, `last_status_code`, `last_error`, `retry_until` (24 hours after the event, or after a redelivery), `next_attempt_at`, `delivered_at` | WP-8.9 |
| `operations` ws | `kind`, `status`, `progress`, `message`, `resource`, `result` jsonb, `error_code`, `error_message`, `created_by`, `created_at`, `updated_at` | Long-running operations |
| `idempotency_records` | `principal`, `key` (primary key pair), `request_hash`, `status`, `body` jsonb, `location`, `created_at` | Requests made with an `Idempotency-Key` and their answers, kept for 24 hours (infrastructure context) |
| `outbox_messages` | `id`, `sequence` (identity), `kind` (event or job), `type`, `destination` (a job's queue), `payload` jsonb, `workspace_id`, `trace_parent`, `ordering_key`, `occurred_at`, `next_attempt_at`, `attempts`, `dispatched_at`, `dead_at`, `last_error` | Section 8.1. `workspace_id` routes a message and is not an isolation boundary: only the dispatcher reads the table, across workspaces, so it has no row-level security |
| `inbox_messages` | `consumer`, `message_id` (primary key pair), `processed_at` | Idempotent consumption |
| `jobs`, `job_dead_letters`, `job_fair_keys` | Section 8.2 | `queue.postgres` plugin; `workspace_id` routes and is not an isolation boundary, so no row-level security |
| `leases` | `resource` (PK), `owner`, `fencing_token` (from one sequence), `expires_at` | `queue.postgres` plugin |
| `bus_subscriptions`, `bus_events`, `bus_deliveries` | subscription `name`; event `sequence`, `id`, `type`, `payload`, `workspace_id`, `trace_parent`; delivery per subscription and event, `attempts`, `available_at`, `lease_until`, `dead_at` | `queue.postgres` plugin; section 8.2 |
| `secrets` | `id`, `workspace_id` (null for the platform), `name`, `ciphertext` (which names the key that wrote it), `created_at`, `rotated_at` | `secrets.dataprotection` plugin. No row-level security: each secret is encrypted with a purpose that names its workspace, so a row moved to another workspace does not decrypt there |
| `data_protection_keys` | `id`, `friendly_name`, `xml` (one key or revocation, encrypted with the key-encryption key) | `secrets.dataprotection` plugin; ASP.NET Core Data Protection's key ring |
| `host_heartbeats` | `host_id`, `kind`, `roles`, `version`, `started_at`, `last_seen_at`, `stats` jsonb (the queues the host serves, with their concurrency) | System status (WP-9.2): each host writes its row every 15 seconds; a row older than 30 seconds is a missing host, and one older than a day is removed. Not a workspace's, so no row-level security |
| `schema_info` | `component`, `version`, `applied_at` | Relational and search-index schema versions |

## 5. Search index design

### 5.1 Collections

Records are grouped into **collections by vector dimension and metric**, shared by all workspaces: `chunks_d{dimensions}` (for example `chunks_d1024`) and `memory_d{dimensions}`. A collection is created on first use of a dimension through `EnsureCollectionAsync`. Sharing avoids one index per workspace or dataset (C10), while the mandatory `IndexScope` gives isolation.

| Store | Isolation and partitioning inside a collection |
|---|---|
| PostgreSQL | Table `chunks_d{n}` hash-partitioned on `workspace_id`; row-level security on `workspace_id`, on the table and on each partition; HNSW index per partition; b-tree on (`workspace_id`, `dataset_id`, `document_id`); one `tsvector` column with a GIN index per text field, analysed with the configuration of the record's `lang`; the other fields in one `jsonb` document with a GIN index, which holds `metadata`. The hosts' role cannot change the schema, so a collection is created and extended through a `SECURITY DEFINER` function the migrator installs, which accepts only a validated description of the collection |
| Qdrant | One Qdrant collection per collection, of the same name, shared by every workspace; `workspace_id` as the tenant payload key (`is_tenant`), with an HNSW graph per workspace (`m = 0`, `payload_m = 16`) as every query names its workspace; keyword, integer, float, boolean and date-time payload indexes on the scope fields and the collection's fields of those types; the fields of the `CollectionSpec` kept in the collection's metadata, as the PostgreSQL store's register keeps them; a point's id a hash of its workspace and its record id. The scope ids (workspace, dataset, document) are stored as uuid text; a filter names them as the platform writes them (`doc_` and 32 hexadecimal digits) or as a plain uuid, and facets, sorting and the tests run on the records read back show them in the platform's spelling, as the PostgreSQL store does. The lexical leg is one sparse vector of each record's text fields, analysed by the platform's analyser in the record's language (Qdrant does not stem), each term of a field in a language one index, weighted as the PostgreSQL store ranks it (occurrences over one plus the logarithm of the field's length; no IDF, which the query's term weights already carry); the analysed terms are also an integer payload, which the share of terms a query needs is tested on, and a phrase is checked against the records that hold its terms. A leg reads of its candidates only what identifies them and the fields of the rank features, without vectors, unless it must test them in the plugin (a filter Qdrant cannot run, a phrase), when it reads their payloads 256 at a time; the page of the search is then read in full, 64 records a call, with the vectors when they are asked for, so that no answer outgrows the gRPC client's message limit however many candidates a leg takes |
| Elasticsearch / OpenSearch | One index per collection (the configured prefix and the collection's name), shared by every workspace, with routing by `workspace_id` required on every document and call; every query filters on `workspace_id` and `dataset_id`; the fields of the `CollectionSpec` kept in the mapping's `_meta`; a document's id the workspace and the record id. The scope ids are stored as the platform writes them, so a filter, a prefix test or a facet reads them that way, and a plain uuid in a filter is turned into that spelling. A text field is a keyword (for exact tests, up to 8,191 characters) and one analysed copy per language the plugin keeps apart, written into the copy of the record's `lang` and analysed by the engine's built-in analyser of that language (the CJK analyser for Chinese, Japanese and Korean; the standard analyser for any other); the lexical leg is the engine's BM25 over the copies, each term weighted by its weight and each field by its boost, and a record must match the share of terms the query asks for, rounded up. A JSON field is kept as it is and not indexed; its leaves are a keyword field (path and value) and nested typed leaves (numbers and instants) that filters on its paths test. Vectors are `dense_vector` (Elasticsearch, full-precision HNSW) or `knn_vector` on the Lucene engine (OpenSearch), searched with the scope as the nearest-neighbour filter; the engine's score is turned back into the similarity the port defines. The two legs of a hybrid search are one multi-search, fused by the plugin by the platform's definition (WP-10.3) |
| Azure AI Search | One index per collection (the configured prefix and the collection's name, its underscores as hyphens), shared by every workspace; the scope fields (`id`, `workspace_id`, `dataset_id`, `document_id`) filterable, sortable and facetable, and every call's OData filter names the workspace and the datasets; a document's key the workspace and the record id in URL-safe base64; the fields of the `CollectionSpec` read back from the index's definition (no other record of them). A keyword field is also searchable with the `keyword` analyser, so that the text tests of a filter (contains, starts with, ends with) are regular expressions of the Lucene syntax over its one token (`search.ismatch`); a text field is searchable with the service's analyser (`standard.lucene`, or a language's Lucene analyser when the field names one) and filterable for exact tests. A JSON field is kept as its text and not indexed; its leaves, its paths and its typed leaves (numbers and instants) are fields beside it that filters on its paths test with `any`. The lexical leg is the service's BM25 through the full Lucene syntax, each term in each field weighted by the term's weight times the field's boost, a phrase quoted with its slop, and the share of terms a query needs a required clause of every combination of that many terms. Vectors are `Collection(Edm.Single)` with an HNSW profile per metric, searched with the scope as a pre-filter; the vectors are read back and the similarity measured by the plugin, as the service's score is a scale of its own. The two legs of a hybrid search are sent side by side and fused by the plugin by the platform's definition, not the service's reciprocal-rank fusion (WP-10.3). The service makes a write searchable within about a second; `VisibilityDelay` makes a write wait for it |
| `Microsoft.Extensions.VectorData` bridge | One connector collection per collection (the configured prefix and the collection's name), shared by every workspace; a record is a key (workspace and id), its workspace, its workspace and dataset, whether it is available and has a vector, one JSON payload of its fields that says the type of every value, and its vector. The connector is asked only for what every connector answers: the records of a scope (an equality on the workspace and on one of the scope's workspace-and-dataset values, and on availability), by key, and the nearest vectors among them. The plugin applies the rest of a filter to what the connector returns (a filtered dense search asks for more neighbours until enough pass), orders scans, counts by value, patches (read, changed, written again) and adds rank features over the records of the scope, up to a configured bound; it measures the similarity from the vectors read back. There is no lexical leg: the abstraction has no portable full-text query, so the platform searches the dense leg alone (WP-10.3) |

Large workspaces may be given a dedicated collection by an operator setting; this is a plugin-level placement decision invisible to callers.

### 5.2 Record schema

| Field | Portable type | Purpose |
|---|---|---|
| `id` | Keyword | Deterministic: hash of (document id, generation, kind, ordinal, content hash) |
| `workspace_id`, `dataset_id`, `document_id` | Keyword | Scope and filters |
| `generation` | Integer | Index generation of the document (section 5.3) |
| `kind` | Keyword | `chunk`, `child`, `table`, `figure`, `summary`, `wiki`, `claim`, `tree_node`, `question` |
| `ordinal` | Integer | Reading order within the document |
| `parent_id` | Keyword | Parent chunk for child records |
| `text` | Text(lang) | Chunk body; lexical boost 2 |
| `title` | Text(lang) | Document title and heading path; lexical boost 2 |
| `keywords` | Keyword[] + Text | Auto and manual keywords; lexical boosts 30 (exact) and 20 (analysed) |
| `questions` | Text[] | Auto and manual questions; lexical boost 20 |
| `summary` | Text(lang) | Contextual summary |
| `tags` | Keyword[] | Tags |
| `tag_features` | Json (map tag → weight) | Rank feature |
| `priority` | Float | Dataset retrieval priority when indexed; ranking uses the dataset's priority as it is now (design 06, section 2) |
| `priority_share` | Float | The chunk's own share of its dataset's priority, written only when below 1 (the references of a paper, design 05, section 8.3); ranking multiplies the dataset's current priority by it; rank feature |
| `available` | Boolean | Chunk enabled and document enabled; false for the parent of child chunks, which is read by id and never searched (design 05, section 8.1, step 7) |
| `pages` | Integer[] | Page numbers |
| `positions` | Json | Bounding boxes per page |
| `heading_path` | Keyword[] | Section path |
| `image_ref` | Keyword | Blob key of the chunk image |
| `token_count` | Integer | |
| `lang` | Keyword | Content language |
| `metadata` | Json (flattened keys filterable) | The document's metadata (`documents.metadata`), with the chunk's own values of a field over the document's |
| `source_url` | Keyword | Link back to the source |
| `acl_principals` | Keyword[] | Who may read the record's document, from its source's permissions (FR-CON-011, WP-10.2): `user:<id>`, `group:<id>` and the marker `restricted`; absent for a document every reader of its dataset may read. Written by the indexer and by a manual chunk from `documents.access_principals`, and patched in place when the document's access list changes (design 07, section 3.3) |
| `is_manual` | Boolean | Manually added or edited |
| `chunk_id` | Keyword | The chunk's own id, which `id` hashes with the generation; manual changes name it, so that a rebuild from the same chunks finds them again |
| `updated_at` | DateTime | |
| `vector` | DenseVector(n, cosine) | Embedding of the selected field(s), blended with the title vector by the filename weight |
| `sparse` | SparseVector (optional) | Where the store supports learned or BM25 sparse vectors |

When a store lacks server-side analysis, or lacks the analysis of a record's language, the plugin also stores pre-analysed tokens produced by the `ITextAnalyzer` that serves the language, and searches those. `search.postgres` does so for every language PostgreSQL has no text-search configuration for, such as Chinese: when an enabled analyser names the record's primary language among its own, the tokens of each text field are written, separated by spaces, under the reserved key `_prismrag_tokens` of the record's `fields`, and the field's `tsvector` column reads them (`prismrag_search_tokens`) with the `simple` configuration instead of the raw text (plugin schema step `20261130_pre_analysed`, WP-5.14). A patch of a text field or of `lang` removes them, and the key is never returned as a field. `search.qdrant` makes its keyword vectors from the analyser's tokens of each language.

### 5.3 Index generations and the transition guard

Re-parsing must never expose a partial or empty document (FR-ING-005). The relational store decides which generation is visible; the search store only holds records.

```mermaid
sequenceDiagram
    autonumber
    participant I as Index stage
    participant DB as documents row
    participant S as Search index
    I->>DB: set indexing_generation = g+1 (document joins the transition set)
    I->>I: wait guard delay (cache TTL + margin)
    I->>S: upsert all records with generation g+1
    I->>DB: set active_generation = g+1, indexing_generation = g (retiring)  [one transaction]
    I->>I: wait guard delay
    I->>S: delete records with generation g
    I->>I: wait guard delay
    I->>DB: set indexing_generation = null (document leaves the transition set)
```

**Query-time rule.** For the datasets in scope, retrieval loads the *transition set* — documents with `indexing_generation is not null` and their `active_generation` — from a short-lived cache (default 2 s) and discards any hit that belongs to a transition-set document but has `generation ≠ active_generation`. The set is tiny (documents being indexed right now), so the check is cheap, and the candidate window is enlarged by the number of discarded hits.

**Why this is safe.** A document is in the transition set for longer than the cache lifetime before the first new record is written and after the last old record is deleted, so every query that can see two generations also knows which one is active. The guard delay between the activation and the deletion of the old records lets every cached set learn of the activation first: a set read just before it still names generation *g* as active, and without the wait it would hide the new records after the old ones were gone, leaving the document empty for that query. The same rule covers first-time indexing (`active_generation` is null until activation, so nothing is visible early). The guard is store-independent and is exercised by `TCK-SEARCH` and by a concurrency test under continuous query load.

### 5.4 Rebuild and migration

The index is a derived projection. `stage_results` on each generation points to the durable chunk file in the blob store, and `chunk_overrides` holds manual changes; `prismrag admin search rebuild` re-creates all records from those plus cached embeddings. Store-to-store migration copies records with `ScanAsync` → `UpsertAsync` (document 03, section 13.1).

## 6. Blob store layout

Keys are opaque to callers (`BlobKey` is built by helper factories). Layout:

| Prefix | Content | Lifetime |
|---|---|---|
| `ws/{workspace}/cas/{sha256[0..2]}/{sha256}` | Uploaded originals, content-addressed | Until reference count reaches zero |
| `ws/{workspace}/doc/{document}/stage/{stage}/{key}/{file}` | Stage results (`parsed.json`, `chunks.jsonl`), Brotli-compressed with the SHA-256 of their content, under the idempotency key of the stage's work (document 05, section 1) | With the document; retiring a generation removes the results no remaining generation refers to |
| `ws/{workspace}/doc/{document}/img/{hash}.{ext}` | Extracted images, chunk images, page thumbnails | With the document |
| `ws/{workspace}/artifact/{artifact}/…` | Large artifact bodies | With the artifact |
| `ws/{workspace}/avatar/{kind}/{resource}/{version}` | Avatars (an assistant's from WP-4.10), a new key for each new image | Until replaced or removed |
| `ws/{workspace}/run/{run}/…` | Run attachments, generated files, large state values | Run retention |
| `ws/{workspace}/preview/{sha256}.{ext}` | Previews converted from stored content (FR-FILE-007): a page of escaped text for HTML, Office, e-book and mail files | Kept by the content's hash; a cache that may be removed at any time |
| `ws/{workspace}/tmp/{id}` | Resumable upload parts, test-run outputs | 24 hours |
| `platform/models/{pack}/{file}` | Layout model packs | Until replaced |

Every key starts with the workspace, so a store-level policy can add another isolation layer where the provider supports it.

**On a file system** (`storage.filesystem`) each key segment is a directory, escaped so that any key is a safe and distinct name on every file system, and a blob is one file: its content, then a trailer with its key, media type, length, SHA-256 and metadata. A write goes to a temporary file and is renamed over the blob, so the content and what is known about it change together and a failed write leaves nothing. Several hosts share the blobs through one directory on a shared volume.

## 7. Tenancy enforcement

Three independent layers (NFR-SEC-001):

| Layer | Mechanism |
|---|---|
| **Application** | `IWorkspaceContext` is set once per request (from the credential) or per job (from the envelope). The `DbContext` applies a named query filter (`workspace`) `workspace_id = current` to every workspace-owned entity (`IWorkspaceOwned`) and stamps `workspace_id` on insert; saving an entity of another workspace, or any entity outside a scope, throws. Repositories expose no workspace parameter. EF Core's `IgnoreQueryFilters` is a banned API; `AcrossWorkspaces()` is the one way past the filter, and it throws outside a system scope. |
| **Database** | Row-level security is enabled on every workspace-owned table with the policy `workspace_id = current_setting('prismrag.workspace_id', true)::uuid`, which admits no row when the variable is not set, or the session's `prismrag.scope` is `system`. A connection interceptor takes the application role (`SET ROLE prismrag_app`) and sets both variables for the session each time a host opens a connection; EF Core opens one per operation, so each operation runs with the scope current when it starts. The application role does not own the tables and cannot bypass the policy; the migrator role can. The login of a host's connection string must be a member of the application role. |
| **Search and blobs** | `IndexScope` is a required argument of every search operation; plugins add the workspace filter unconditionally. Blob keys are built from the workspace by the key factory. |

Cross-workspace operations (platform administration, schedulers) use an explicit `SystemScope` that must be opened in code with a reason, is audited, and is forbidden in endpoints and request handlers by an architecture test. Inside it the database admits every workspace's rows, but a query still sees one workspace unless it says `AcrossWorkspaces()`, so crossing is explicit in both the scope and the query. The session variable is set by the platform's own code, so the database layer guards against a query that forgets its filter, not against code that opens a system scope on purpose; a role with `BYPASSRLS` would guard against that too, but cannot be created on most managed PostgreSQL services.

**Sharing.** A member of workspace W acting on a resource of W is the normal case. Shared resources resolve models and credentials in the owning workspace (document 04, section 2.2). There is no cross-workspace sharing in this design.

## 8. Reliable messaging

### 8.1 Outbox and inbox

1. A command handler changes aggregates and raises domain events. The dispatcher's unit-of-work behaviour saves what one command changed, in one module, as one transaction; another module learns of it through an integration event.
2. On save, a `DbContext` interceptor takes the domain events of the saved aggregates, maps them through each module's `IIntegrationEventMapper` to integration events (most domain events stay inside their module), and adds one `outbox_messages` row per integration event **in the same transaction**, with the workspace and the W3C trace context of the change. A row's ordering key is the aggregate's type and id. After a save that wrote rows it notifies the channel `prismrag_outbox`.
3. The outbox dispatcher (every host) claims, with `FOR UPDATE SKIP LOCKED`, the oldest waiting row of each ordering key whose next attempt is due, so that two dispatchers never send one row at once and the events of one aggregate leave in the order they were raised. It publishes events to `IEventBus` and enqueues jobs on `IJobQueue`, and marks each row dispatched in the transaction that claimed it. A failed send is retried after a delay that doubles from one second to at most five minutes; after twenty attempts the row is set aside as dead and stops holding back its aggregate. `LISTEN` wakes the dispatcher at once; a timer covers missed notifications. A process that dies after sending and before marking leaves the claim uncommitted, so the row is sent again: delivery is at least once.
4. Consumers record (`consumer`, `message_id`) in `inbox_messages` in the same transaction as their effect, making handling idempotent. The subscription host runs each handler in a scope of its own, in the event's workspace and trace; a handler's failure rolls back its effect and the inbox record, and the bus delivers the event again.

Enqueuing a job is itself an outbox effect (`IJobScheduler` adds the row to the change's save), so "create document and queue ingestion" is atomic.

### 8.2 Job queue on PostgreSQL

| Column | Purpose |
|---|---|
| `id`, `queue`, `job_id`, `job_type`, `payload` jsonb (the envelope), `workspace_id` | Identity and routing |
| `priority`, `available_at` | Ordering and delay |
| `fair_key` | Usually the workspace; used for fair-share leasing |
| `dedup_key` (unique per queue) | Prevents duplicate enqueue while a job waits or runs |
| `attempt`, `max_attempts` | Leases so far and the most a job may have (the plugin's `MaximumLeases`) |
| `lease_token`, `lease_owner`, `lease_until` | Visibility timeout |
| `status` (ready, leased) | A completed job's row is deleted, and a dead one moves to `job_dead_letters`; the module's own record of the job keeps its history |
| `last_error` | Diagnostics |

**Lease query.** Select jobs that are ready and due, or leased with the lease run out and leases left. A job's turn is the number of jobs its `fair_key` holds leased now plus its place among its key's jobs (window function over `fair_key`), so each key receives a turn before any key receives a second; between keys with the same turn the key served longest ago goes first (`job_fair_keys`, updated by every lease), so keys alternate even when workers finish at once; then priority and age. Lock with `FOR UPDATE SKIP LOCKED`, repeating the leasable condition in the locking step so that a row another worker leased meanwhile is skipped; set the lease. Expired leases return to `ready` by a reaper, which also sets aside a job whose lease ran out on its last allowed lease. `NOTIFY` on enqueue gives sub-second pickup; polling is the fallback. A process listens on each channel with one connection, shared by all its waiting worker loops and bus subscriptions, so the connections a host holds do not grow with its subscriptions (D-R1-56). Every time comes from the application's clock, passed as a parameter.

**Semantics.** At-least-once. Handlers are idempotent by design (stage results keyed by hashes, deterministic ids, upserts, the inbox of section 8.1). The worker's retry policy decides how often a failed job is tried; after the last attempt it moves to `job_dead_letters` with its error and can be re-driven from the admin console (`IDeadLetterQueue`, design document 03, section 7.3): a re-drive moves the row back to `jobs` with its attempts reset in one statement, so it happens once. A job whose payload is not a job envelope can never run: the lease that meets it sets it aside at once instead of failing the lease, and the dead letters list it from the row's own columns (queue, job id, job type, workspace) marked unreadable (`DeadLetter.PayloadUnreadable`), so that one such row never fails a lease or the list. A worker that is stopping gives its jobs back without counting the lease as an attempt (`IJobQueue.ReleaseAsync`).

**Event bus.** A subscription is a row, kept across restarts. Publishing writes the event once and one delivery row per subscription, and notifies the subscriptions. The handlers of one subscription, in any host, claim deliveries with `SKIP LOCKED`; a failed delivery is tried again after a delay that doubles, and is set aside for that subscription after a maximum; an event every subscription has received is removed after a retention.

**Schema.** The plugin keeps these tables in the platform's database and ships them as ordered SQL scripts (`PluginSchema`). The migrator applies them, with a history table of their own, because the hosts' database role cannot change the schema (ADR-015).

Broker plugins (NATS JetStream, RabbitMQ, Azure Service Bus) carry only `{ jobId, queue, fairKey }`; the job row stays authoritative, so status, retries and dead-lettering behave identically across plugins. In WP-9.6 each broker plugin keeps the rows in these tables, leases through them, and publishes the envelope as a wake-up signal to the workers listening on its queue: a NATS subject per queue in a memory stream, a RabbitMQ topic exchange routed by queue, a Service Bus topic with a subscription per listener filtered to its queue. A signal that cannot be sent within five seconds is given up, as the row is written; a worker that hears nothing polls at its interval, so a broker outage delays work and loses none. Their event buses are the brokers' own: a durable JetStream consumer, a durable RabbitMQ queue with a delay queue for retries, or a Service Bus subscription per subscription name, each shared by the hosts that subscribe under it, retried with a delay that doubles, and given up (on Service Bus, dead-lettered) after the last delivery. On JetStream a host pulls eight events at a time and, while a handler runs, reports progress at a third of the consumer's acknowledgement wait (`EventVisibilityTimeout`, 30 seconds by default), so that an event held by a host that stopped answering, crashed or cut off the network, goes to another host within that wait, while a slow handler keeps its event.

## 9. Caching

| Cache | Key | Lifetime | Invalidation |
|---|---|---|---|
| Model clients | workspace, instance, model, credential version, kind of client | Sliding 30 min | Newer credential version; `ProviderInstanceChanged` |
| Model listings | instance | 10 min | Manual refresh |
| Workspace membership and permissions | user, workspace | 60 s | A change of membership, on every host at once: the save that changes it notifies `prismrag_membership` in its transaction, and each host evicts the user |
| Dataset and assistant configuration | id, concurrency token | 5 min | Update event |
| Transition set | dataset ids | 2 s | Time only (the guard delay depends on it) |
| Compiled workflows | definition hash | Size-bounded | Never (content-addressed) |
| Embeddings | model key, text hash | Persistent table, age-evicted | — |
| Parse results | blob hash, parser id and version, options hash | With the generation | — |
| Query embeddings | model key, normalised query; shared under `prismrag:query-vector:<SHA-256 of both>` | 10 min, in each host and in the second level | — (content-addressed) |

The caches are in-process. The `Cache` port (WP-9.6, `cache.redis` on Redis or Valkey) is the optional distributed second level, as an `IDistributedCache`; today the query embeddings use it, so a query embedded on one host is read by the others instead of embedded again, and callers asking at once for a query being embedded wait for that one embedding (stampede protection). The second level failing is a miss. `HybridCache` was the design's choice for this; it is not used, as no cache yet needs its tags or its invalidation, and a cache that does can take it over the same port. Event-driven invalidation travels on `IEventBus`, except where every host must evict at once: a bus subscription is shared by the hosts of a consumer, so each event reaches one of them. The membership cache is evicted by a database notification instead.

## 10. Migrations

| Aspect | Design |
|---|---|
| Relational | EF Core migrations in `PrismRag.Infrastructure.Migrations.Postgres`. `PrismRag.Migrator` applies them, then records the version in `schema_info`. Hosts compare their expected version (`major.minor`) at start-up and refuse to run against a database with no version, an older version, or a newer major version (FR-ADM-011); a newer minor version of their own major version is accepted, which is what lets an older host run against an expanded schema during a rolling upgrade. |
| Expand and contract | A release adds columns and tables (expand) so the previous release still runs; removal happens one release later (contract). This is what allows rolling upgrades. |
| Row-level security | Policies are created by migrations through a helper that every new workspace-owned table must call; an integration test fails if a table with `workspace_id` lacks a policy. |
| Search index | `CollectionSpec` versions are tracked in `schema_info`. Additive field changes are applied in place; incompatible changes create a new collection and re-index in the background, then switch (NFR-COMP-005). |
| Other providers | MySQL 8.4 is the relational tier 2 (WP-10.3), chosen with `PrismRag:Database:Provider` = `MySql`. Its migration assembly, `PrismRag.Infrastructure.Migrations.MySql`, is generated from the same model, which `MySqlModelCustomizer` adapts after each context's own configuration: `jsonb` as `json`, arrays as JSON documents, `citext` as a case-insensitive collation and other strings byte for byte, identity columns and sequences as `AUTO_INCREMENT`, the row version (`xmin`) as a `row_version` column the application raises on each save (`MySqlRowVersionInterceptor`), bounded strings in keys and prefixes on keys longer than MySQL allows; a filtered unique index or one with `NULLS NOT DISTINCT` leaves the model and the migration creates it over expressions with the same effect. Provider differences in hand-written SQL are isolated behind `IRelationalDialect` (`PostgresDialect`, `MySqlDialect`: no notifications, transaction locks as rows of `transaction_locks`, no partitions). Tenancy without row-level security: the query filters keep reads to the workspace, the save-time guard refuses another workspace's entity, and three triggers on each workspace-owned table refuse in the database a write of a row of another workspace than the session's user variables name, from any statement and from a session that set none; the application role holds data privileges only, so it cannot drop a trigger. The migrator applies it; the API host and the worker refuse it at start-up until the services that write SQL by hand speak the dialect (the queue, the outbox's notifications, partitions, retention and others). The plugins' schemas (queue, PostgreSQL secret and search stores) stay PostgreSQL's. SQL Server is not offered: its driver's native library is not permissively licensed (design document 01, section 10.3). |
| Seed data | Built-in pipelines, templates and settings are embedded resources applied idempotently by the migrator. |

## 11. Data lifecycle

| Data | Retention default | Purge mechanism |
|---|---|---|
| Soft-deleted agents, agent sessions, assistants | 7 days (`retention.soft_deleted_days`) | Retention job: hard delete rows, the database removing what refers to them. A deleted dataset's or document's contents go at once, by the dataset's purge job |
| Run events, webhook calls | 30 days | Drop monthly partitions |
| Ingestion messages | 30 days (`ingestion.log_retention_days`) | The ingestion log's own job, per workspace |
| Finished agent runs | 90 days (`retention.run_history_days`) | Retention job: the runs with their events, requests, checkpoints and effects |
| Usage events | 13 months (daily rollups kept) | Drop partitions |
| Audit events | 24 months (`retention.audit_months`, platform-wide) | Retention job: drop partitions; export the log first where it must be kept |
| Temporary blobs | 24 hours (`retention.temporary_blob_hours`) | Retention job: blobs under the workspace's `tmp` prefix last written before the period |
| Conversations and sessions | Unlimited unless the workspace sets a period (`retention.conversations_days`) | Retention job: by their last message |
| Finished-run checkpoints | Latest only, for the run-history period | Scheduler job |

The periods are runtime settings (FR-ADM-012): the platform's value, which a workspace may override except for the audit log's, whose partitions hold every workspace. The retention job runs on the `scheduler` role every hour: for each category it asks the modules' `IRetentionPurger`s (Platform contracts) which workspaces may hold data older than the shortest period a workspace may set, and has each purge, in that workspace's scope, what is older than the workspace's own period; the Platform module purges the temporary blobs and the audit log's months itself.

**Quotas** (FR-ADM-007) are checked when new work is admitted (design document 07, section 6) against `quotas` and `quota_usage`. **Usage** (FR-ADM-006) is the Models module's report over `usage_events` and `usage_daily`, to which the Knowledge module adds a record of each uploaded document and the Ingestion module one of each document's parsed pages, through the usage sink; the sink adds the tokens and pages it writes to the quota counters. A workspace whose deletion was requested counts nothing more, and each retention pass removes the limits and counters of workspaces that no longer exist, which usage saved before a deletion and counted after it could leave (NFR-PRIV-003).

**Export** (NFR-PRIV-004). A workspace's Owners and Admins export it as a ZIP archive: an operation whose job, on the ingestion workers' queue, has each module's `IWorkspaceExportContributor` write its section (the datasets with their documents, original files and chunks; the assistants and conversations; the agents' and pipelines' export documents), adds `manifest.json` with the format and version of the layout, and keeps the archive as a temporary blob, downloaded through the API until its lifetime ends. No contributor writes a secret: keys and credentials are named, never written.

**Deletion check** (NFR-PRIV-003). The Platform module's `DeletionCompletenessChecker` verifies that a deleted document, dataset or workspace left nothing derived: in a system scope, which it audits, it looks in every table with the workspace policy (for a workspace, any row of it; for a document or dataset, any column holding its id, but the record tables that keep ids by design: usage, operations, webhook deliveries, the ingestion log and the pipelines' run records), in the blob store under the document's or workspace's prefix, and asks each module's `IDeletionProbe` (the Knowledge module: index records in the chunk collections, and document folders whose document is gone). A deleted document's stage results, parsed form and images, and the cached vectors and enrichment answers it first made, are removed by the Ingestion module when `knowledge.documents_deleted` reaches it; a dataset's purge deletes its documents, and so removes theirs.

Deleting a workspace enqueues a deletion operation that removes index records by scope, blobs by prefix, and rows by `workspace_id`, and records completion in the audit log (NFR-PRIV-003). The operation is the job `identity.workspace_deletion`, which runs in the deleted workspace's scope on the ingestion workers' queue: each module that keeps something outside its tables implements `IWorkspaceDataEraser` (Identity contracts) and removes it, the Knowledge module its datasets' chunk records and the Memory module its memories' records, each by its `IndexScope`; the job then removes every blob under the workspace's prefix, and `WorkspaceRowEraser` (infrastructure) deletes the workspace's rows from every table that carries the workspace isolation policy, with the session naming the workspace so that the policy itself confines each statement, retrying a table whose rows others still refer to after the others; last, the workspace's keys, embed tokens, invitations, memberships and row in the Identity module go, and `workspace.deletion_completed` is appended to the audit log. The audit log keeps its records of the workspace for its own retention, and the outbox and the job queue their delivery records for theirs. Each step can run again, so a deletion that stopped half way finishes on its next attempt, and one already finished does nothing.

Deleting an account (FR-ID-042) marks the user deleted and enqueues `identity.account_deletion`, which deletes the personal workspace as above, removes the user's memberships, keys, sessions, tokens, external logins and the invitations to their address, erases the row's personal data, keeping the id and an address in no one's use, and publishes `identity.user_deleted`, on which each module removes or anonymises what it keeps of the user (design document 07, section 2).
