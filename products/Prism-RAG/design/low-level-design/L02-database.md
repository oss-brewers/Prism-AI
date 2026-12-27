# L02 — Database

The schema `prism_rag` in PostgreSQL: the baseline migration of work package K7.1, written out. Tables that stay keep the columns the code has, with the changes of section 1 applied to all of them. [Design 02](../design/02-domain-and-data-design.md) explains the model.

## 1. Conventions

| Topic | Rule | State |
|---|---|---|
| Keys | `id uuid`, version 7, made by the application, unless a table says otherwise. `xmin` is the concurrency token | Stays |
| The tenant | `tenant_id text NOT NULL` on every tenant-owned table | Changed: was `workspace_id uuid` |
| An owner | `owner_subject text NOT NULL` | Changed: was `owner_user_id uuid` |
| Enumerations | `text` with a `CHECK`, values in lower case with underscores | Changed: the code has no check constraints, and stores some values in Pascal case |
| Sharing | `sharing text CHECK (sharing IN ('private','tenant'))` | Changed: was `sharing_scope`, a string on some tables and an integer on others |
| Times | `timestamptz` | Stays |
| Names that must be unique without regard to case | A `name_key` column beside `name`: the name in normal form and lower case | Stays |
| Soft deletion | `deleted_at` on `datasets` only. Everything else is deleted | Stays |

## 2. Tenancy

```sql
CREATE SCHEMA prism_rag;

CREATE FUNCTION prism_rag.current_tenant() RETURNS text LANGUAGE sql STABLE AS
$$ SELECT nullif(current_setting('prism.tenant_id', true), '') $$;
CREATE FUNCTION prism_rag.is_system() RETURNS boolean LANGUAGE sql STABLE AS
$$ SELECT coalesce(current_setting('prism.system_scope', true), '') = 'on' $$;

-- applied by the helper EnableTenantRls(table), once for each tenant-owned table
ALTER TABLE prism_rag.<t> ENABLE ROW LEVEL SECURITY;
ALTER TABLE prism_rag.<t> FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON prism_rag.<t>
    USING      (tenant_id = prism_rag.current_tenant() OR prism_rag.is_system())
    WITH CHECK (tenant_id = prism_rag.current_tenant() OR prism_rag.is_system());
```

| Rule | Detail |
|---|---|
| Setting the tenant | The connection interceptor of the code stays: at the start of each transaction it runs `SET LOCAL ROLE prism_rag_app` and sets both settings with `set_config(…, true)`, from the ambient scope |
| The two setting names | Today `prismrag.workspace_id` and `prismrag.scope`. They become `prism.tenant_id` and `prism.system_scope`, the pair Prism-Agents proposes for the suite, held in one constant of `RelationalDialect` |
| The application's role | `prism_rag_app`: no ownership, so that `FORCE` applies. The migrator's role owns the tables |
| Without row-level security | `search_migrations`, `outbox_messages`, `inbox_messages`, `schema_info`, `settings`, and the queue plugin's `jobs`, `job_dead_letters`, `job_fair_keys`, `leases`, `bus_*`. As today. Jobs carry `tenant_id` as data, and the worker opens the scope from it |
| Built-in templates and skills | Rows whose `tenant_id` is the reserved value `$builtin`. The policy on `templates`, `template_versions`, `skills`, `skill_versions` and `skill_files` also lets every tenant read them: `USING (tenant_id = current_tenant() OR tenant_id = '$builtin' OR is_system())`, with `WITH CHECK` unchanged |

## 3. Knowledge

```sql
CREATE TABLE prism_rag.datasets (                          -- changed
    id uuid PRIMARY KEY, tenant_id text NOT NULL, owner_subject text NOT NULL,
    name varchar(128) NOT NULL, name_key varchar(128) NOT NULL, description varchar(2000),
    language varchar(35), sharing text NOT NULL DEFAULT 'private' CHECK (sharing IN ('private','tenant')),
    embedding_model varchar(500) NOT NULL,                  -- a model target, as the caller wrote it
    embedding_dimensions integer NOT NULL,
    priority integer NOT NULL DEFAULT 0 CHECK (priority BETWEEN 0 AND 100),
    settings jsonb NOT NULL DEFAULT '{}',                   -- metadata field definitions, tag source, ingestion log retention; was parsing_mode
    profile varchar(300),                                   -- new in draft 0.2: the profile last applied, pinned (builtin/graph@sha256:…); informative, the pins decide
    stats jsonb NOT NULL DEFAULT '{}', is_tag_source boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL, deleted_at timestamptz);
CREATE UNIQUE INDEX ux_datasets_name ON prism_rag.datasets (tenant_id, owner_subject, name_key) WHERE deleted_at IS NULL;

CREATE TABLE prism_rag.dataset_templates (                 -- new: the ordered pins
    dataset_id uuid NOT NULL REFERENCES prism_rag.datasets(id) ON DELETE CASCADE,
    position integer NOT NULL, tenant_id text NOT NULL,
    template_version_id uuid NOT NULL REFERENCES prism_rag.template_versions(id),
    pinned_by text NOT NULL, pinned_at timestamptz NOT NULL,
    PRIMARY KEY (dataset_id, position));

CREATE TABLE prism_rag.documents (                         -- changed: tenant, status casing, the template pin
    id uuid PRIMARY KEY, tenant_id text NOT NULL, dataset_id uuid NOT NULL REFERENCES prism_rag.datasets(id),
    file_id uuid, blob_id uuid NOT NULL, name varchar(255) NOT NULL, media_type varchar(255) NOT NULL, size_bytes bigint NOT NULL,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','queued','running','succeeded','failed','cancelled')),
    enabled boolean NOT NULL DEFAULT true,
    active_generation integer NOT NULL DEFAULT 0, indexing_generation integer,
    template_version_id uuid REFERENCES prism_rag.template_versions(id),   -- a document's own pin; null: the dataset's
    overrides jsonb,                                         -- stage settings the document sets for itself
    metadata jsonb NOT NULL DEFAULT '{}', source_url varchar(2048),
    access jsonb, access_principals text[],                  -- null: open
    stats jsonb NOT NULL DEFAULT '{}', thumbnail_blob varchar(1024), uploaded_by text NOT NULL,
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL);
CREATE INDEX ix_documents_dataset ON prism_rag.documents (dataset_id, status);
CREATE INDEX ix_documents_transition_set ON prism_rag.documents (dataset_id) WHERE indexing_generation IS NOT NULL;

CREATE TABLE prism_rag.document_generations (              -- changed: state casing
    id uuid PRIMARY KEY, tenant_id text NOT NULL, document_id uuid NOT NULL REFERENCES prism_rag.documents(id) ON DELETE CASCADE,
    generation integer NOT NULL,
    state text NOT NULL CHECK (state IN ('building','active','retiring','removed')),
    config_hash char(64) NOT NULL, content_hash char(64) NOT NULL, chunk_count integer NOT NULL DEFAULT 0,
    stage_results jsonb NOT NULL DEFAULT '[]', created_at timestamptz NOT NULL,
    UNIQUE (document_id, generation));
```

Stay with only the common changes of section 1: `blobs` (`sha256`, `size_bytes`, `media_type`, `storage_key`, `ref_count`, `unreferenced_since`; unique on tenant and hash), `folders`, `files` (`source` in `upload`, `url`, `connector`, `skill`), `upload_sessions`, `quarantined_uploads`, `dataset_rows` (unique on document, generation, row index), `chunk_overrides` (`kind` in `edit`, `add`, `disable`, `delete`; unique on document, chunk and kind).

## 4. Templates

```sql
CREATE TABLE prism_rag.templates (                         -- new
    id uuid PRIMARY KEY, tenant_id text NOT NULL,           -- '$builtin' for what ships
    kind text NOT NULL CHECK (kind IN ('ingestion','extraction','compilation','retrieval')),
    name varchar(64) NOT NULL CHECK (name ~ '^(builtin/)?[a-z][a-z0-9]*(-[a-z0-9]+)*$'),
    description varchar(2000), owner_subject text NOT NULL,
    sharing text NOT NULL DEFAULT 'tenant' CHECK (sharing IN ('private','tenant')),
    draft jsonb, draft_hash char(64), draft_updated_by text, draft_updated_at timestamptz,
    latest_version integer, current_version integer,        -- current: what a reference without a version resolves to
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (tenant_id, kind, name));

CREATE TABLE prism_rag.template_versions (                 -- new; immutable
    id uuid PRIMARY KEY, tenant_id text NOT NULL,
    template_id uuid NOT NULL REFERENCES prism_rag.templates(id) ON DELETE CASCADE,
    number integer NOT NULL CHECK (number > 0),
    identity char(64) NOT NULL,                             -- SHA-256 of the canonical resolved document
    document jsonb NOT NULL,                                -- resolved: no `extends`, every reference pinned
    source jsonb NOT NULL,                                  -- as the author wrote it, for display and diff
    refs jsonb NOT NULL,                                    -- {skills:[…], functions:[…], templates:[…], plugins:[…], models:[…]}
    state text NOT NULL DEFAULT 'published' CHECK (state IN ('published','retired')),
    notes varchar(4000), published_by text NOT NULL, published_at timestamptz NOT NULL, retired_at timestamptz,
    UNIQUE (template_id, number), UNIQUE (tenant_id, identity, template_id));
CREATE INDEX ix_template_versions_identity ON prism_rag.template_versions (tenant_id, identity);

CREATE TABLE prism_rag.skills (                            -- changed: from skill_spaces and skills of the Agents module
    id uuid PRIMARY KEY, tenant_id text NOT NULL,
    name varchar(64) NOT NULL CHECK (name ~ '^(builtin/)?[a-z][a-z0-9]*(-[a-z0-9]+)*$'),
    description varchar(1024) NOT NULL, owner_subject text NOT NULL,
    sharing text NOT NULL DEFAULT 'tenant' CHECK (sharing IN ('private','tenant')),
    latest_version char(64), created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    search tsvector GENERATED ALWAYS AS (to_tsvector('simple', name || ' ' || description)) STORED,
    UNIQUE (tenant_id, name));
CREATE INDEX ix_skills_search ON prism_rag.skills USING gin (search);

CREATE TABLE prism_rag.skill_versions (
    skill_id uuid NOT NULL REFERENCES prism_rag.skills(id) ON DELETE CASCADE,
    version char(64) NOT NULL, tenant_id text NOT NULL, label varchar(64),
    front_matter jsonb NOT NULL, instructions_tokens integer NOT NULL, has_scripts boolean NOT NULL,
    created_by text NOT NULL, created_at timestamptz NOT NULL,
    PRIMARY KEY (skill_id, version));

CREATE TABLE prism_rag.skill_files (
    skill_id uuid NOT NULL, version char(64) NOT NULL, path varchar(400) NOT NULL CHECK (path !~ '(^|/)\.\.(/|$)' AND path !~ '^/'),
    tenant_id text NOT NULL, role text NOT NULL CHECK (role IN ('skill','resource','script')),
    blob_id uuid NOT NULL, size_bytes bigint NOT NULL, media_type varchar(255) NOT NULL, tokens integer,
    PRIMARY KEY (skill_id, version, path),
    FOREIGN KEY (skill_id, version) REFERENCES prism_rag.skill_versions(skill_id, version) ON DELETE CASCADE);

CREATE FUNCTION prism_rag.refuse_update() RETURNS trigger LANGUAGE plpgsql AS
$$ BEGIN
     IF NEW.document IS DISTINCT FROM OLD.document OR NEW.identity IS DISTINCT FROM OLD.identity THEN
        RAISE EXCEPTION 'a published template version is immutable' USING ERRCODE = 'restrict_violation';
     END IF; RETURN NEW;
   END $$;
CREATE TRIGGER immutable BEFORE UPDATE ON prism_rag.template_versions FOR EACH ROW EXECUTE FUNCTION prism_rag.refuse_update();
```

A version's `state`, `retired_at` and nothing else may change after publication, which the trigger allows.

## 5. Ingestion

```sql
CREATE TABLE prism_rag.ingestion_runs (                    -- changed
    id uuid PRIMARY KEY, tenant_id text NOT NULL,
    document_id uuid NOT NULL, dataset_id uuid NOT NULL,
    trigger text NOT NULL CHECK (trigger IN ('manual','upload','sync','reapply','rebuild','reembed')),
    template_version_id uuid REFERENCES prism_rag.template_versions(id),     -- was pipeline_ref
    config_hash char(64) NOT NULL, target_generation integer NOT NULL,
    status text NOT NULL CHECK (status IN ('queued','running','succeeded','failed','cancelled')),
    stage text, progress real NOT NULL DEFAULT 0, attempt integer NOT NULL DEFAULT 0,
    cancel_requested boolean NOT NULL DEFAULT false,
    job_id text,                                             -- was workflow_run_id
    error varchar(4000), error_code varchar(100), counters jsonb NOT NULL DEFAULT '{}',
    version bigint NOT NULL DEFAULT nextval('prism_rag.ingestion_progress_sequence'),
    trace_parent varchar(128),
    created_at timestamptz NOT NULL, started_at timestamptz, finished_at timestamptz);
CREATE UNIQUE INDEX ix_ingestion_runs_active_document ON prism_rag.ingestion_runs (document_id) WHERE status IN ('queued','running');
CREATE INDEX ix_ingestion_runs_dataset_version ON prism_rag.ingestion_runs (dataset_id, version);

CREATE TABLE prism_rag.ingestion_stage_runs (              -- changed: stage list, a key, 'skipped'
    run_id uuid NOT NULL REFERENCES prism_rag.ingestion_runs(id) ON DELETE CASCADE, position integer NOT NULL,
    tenant_id text NOT NULL,
    stage text NOT NULL CHECK (stage IN ('parse','chunk','enrich','extract','compile','embed','index')),
    status text NOT NULL CHECK (status IN ('running','succeeded','skipped','failed')),
    stage_key char(64) NOT NULL,                             -- new: the key the result is stored under
    plugin varchar(100), duration_ms integer, counters jsonb, result_blob varchar(1024), warnings jsonb, error varchar(4000),
    started_at timestamptz NOT NULL, finished_at timestamptz,
    PRIMARY KEY (run_id, position));
```

Stay with the common changes: `ingestion_messages` (primary key on run, sequence and time; monthly partitions), `embedding_cache` (primary key on tenant, model key and text hash; `vector bytea` as little-endian 32-bit floats), `enrichment_cache` (primary key on tenant and key), `search_operations`, `search_migrations`.

`enrichment_cache.key` gains a second form, for extraction: `x:` followed by the SHA-256 of the selected content's hash, the template's identity and the model target as resolved.

## 6. Compilation

```sql
CREATE TABLE prism_rag.artifacts (                         -- changed: access; a compile generation
    id uuid PRIMARY KEY, tenant_id text NOT NULL, dataset_id uuid NOT NULL, document_id uuid,
    kind text NOT NULL,                                      -- tree, page_index, mind_map, timeline, graph, wiki, skills, community, claim
    slug varchar(512) NOT NULL, title varchar(1024), parent_id uuid,
    body jsonb NOT NULL, summary text, sources jsonb NOT NULL DEFAULT '[]',          -- chunk ids
    source_documents uuid[] NOT NULL DEFAULT '{}',           -- new: the documents the sources belong to
    access text NOT NULL DEFAULT 'open' CHECK (access IN ('open','principals','documents')),   -- new
    access_principals text[],                                -- new: when access = 'principals'
    content_hash char(64) NOT NULL, is_manual boolean NOT NULL DEFAULT false,
    generation integer NOT NULL DEFAULT 0, updated_reason varchar(64), updated_at timestamptz NOT NULL);
CREATE UNIQUE INDEX ux_artifacts_key ON prism_rag.artifacts (dataset_id, kind, document_id, slug) NULLS NOT DISTINCT;
CREATE INDEX ix_artifacts_source_documents ON prism_rag.artifacts USING gin (source_documents);

CREATE TABLE prism_rag.artifact_edges (                    -- stays, with an index for neighbour reads
    id uuid PRIMARY KEY, tenant_id text NOT NULL, dataset_id uuid NOT NULL,
    from_id uuid NOT NULL, to_id uuid NOT NULL, relation varchar(256) NOT NULL, weight double precision NOT NULL DEFAULT 1,
    sources jsonb NOT NULL DEFAULT '[]');
CREATE INDEX ix_edges_from ON prism_rag.artifact_edges (dataset_id, from_id, weight DESC);
CREATE INDEX ix_edges_to   ON prism_rag.artifact_edges (dataset_id, to_id, weight DESC);

CREATE TABLE prism_rag.compile_backlog (                   -- changed: the template
    id uuid PRIMARY KEY, tenant_id text NOT NULL, dataset_id uuid NOT NULL, document_id uuid, kind text NOT NULL,
    template_version_id uuid NOT NULL REFERENCES prism_rag.template_versions(id),   -- was template_group_id and chat_model
    reason text NOT NULL CHECK (reason IN ('added','changed','removed','manual')),
    enqueued_at timestamptz NOT NULL, available_at timestamptz NOT NULL, attempts integer NOT NULL DEFAULT 0,
    claimed_by text, claimed_until timestamptz, again boolean NOT NULL DEFAULT false);
CREATE UNIQUE INDEX ux_backlog_item ON prism_rag.compile_backlog (dataset_id, kind, document_id) NULLS NOT DISTINCT;
```

Stay: `compile_runs` (`status` in `running`, `succeeded`, `failed`; gains `template_version_id` in place of `template_group_id` and `chat_model`), `compilation_cache`. Gone: `compilation_template_groups`, `compilation_templates`.

## 7. Retrieval, memory, connectors

Stay with the common changes:

| Table | Notes |
|---|---|
| `evaluation_sets` | `cases jsonb`, at most 200. A case gains optional `answer` and `statements` for the answer measures |
| `evaluation_runs` | Gains `strategy varchar(64)` (default `hybrid`), `template varchar(300)`, `answers jsonb` (the answer measures) and `cost jsonb` as their own columns (migration `EvaluationByStrategy`, schema 1.29; C5.9) |
| `saved_queries` | — |
| `memories` | `sharing`; `extraction jsonb` becomes `extraction_template_version_id uuid` (null: the built-in) |
| `memory_messages` | Unique on memory and sequence. An index on (`tenant_id`, `end_user`) is added, for forgetting a user |
| `memory_items` | The same index |
| `data_sources` | `status` in `active`, `paused`, `needs_authorization`; `auth_method` in `none`, `api_key`, `basic`, `oauth`, `service_account`; `oauth_pending` (the code's column is `o_auth_pending`). A unique index on (`tenant_id`, name key), which the design asked for and the code lacks |
| `data_source_links` | `status` in `active`, `paused`, `awaiting_confirmation` |
| `sync_runs` | `kind` in `sync`, `prune`, `rebuild`, `permissions`; `status` in `running`, `succeeded`, `failed`, `throttled`, `awaiting_confirmation`. Unique on link where running |
| `source_items` | Unique on link and external identifier |

## 8. Access and platform

```sql
CREATE TABLE prism_rag.api_keys (                          -- changed: from the Identity module
    id uuid PRIMARY KEY, tenant_id text NOT NULL, name varchar(100) NOT NULL,
    prefix char(12) NOT NULL UNIQUE, secret_hash char(64) NOT NULL,
    permissions text[] NOT NULL, dataset_scope uuid[],
    created_by text NOT NULL, created_at timestamptz NOT NULL, expires_at timestamptz, last_used_at timestamptz, revoked_at timestamptz);

CREATE TABLE prism_rag.grants (                            -- changed: from resource_grants
    id uuid PRIMARY KEY, tenant_id text NOT NULL,
    resource_kind text NOT NULL CHECK (resource_kind IN ('dataset','memory','template','skill')),
    resource_id uuid NOT NULL,
    principal text NOT NULL,                                 -- 'user:<subject>' or 'group:<group>'
    role text NOT NULL CHECK (role IN ('reader','editor','owner')),
    granted_by text NOT NULL, granted_at timestamptz NOT NULL,
    UNIQUE (tenant_id, resource_kind, resource_id, principal));
CREATE INDEX ix_grants_principal ON prism_rag.grants (tenant_id, principal, resource_kind);

CREATE TABLE prism_rag.tenants (                           -- new: only tenants with stored limits or settings, or all when KnownTenantsOnly
    tenant_id text PRIMARY KEY, display_name varchar(200),
    state text NOT NULL DEFAULT 'active' CHECK (state IN ('active','suspended','erasing')),
    own_domains text[] NOT NULL DEFAULT '{}',                -- domains whose 'domain:' principals open a document
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL);

CREATE TABLE prism_rag.quotas (                            -- changed: knowledge limits only
    tenant_id text NOT NULL, kind text NOT NULL CHECK (kind IN ('documents','storage_bytes','chunks','concurrent_ingestion','datasets','memories')),
    limit_value bigint NOT NULL, updated_by text NOT NULL, updated_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind));
CREATE TABLE prism_rag.quota_usage (
    tenant_id text NOT NULL, kind text NOT NULL, used bigint NOT NULL, measured_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind));
```

Stay with the common changes: `tenant_settings` (was `workspace_settings`), `settings`, `operations`, `webhook_subscriptions`, `webhook_deliveries`, `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`. `rate_counters` is added for request limits that must hold across instances (L09, section 7).

## 9. What the baseline does not create

| Tables | Why |
|---|---|
| `pipelines`, `pipeline_versions`, `compilation_template_groups`, `compilation_templates` | Templates |
| `runs`, `run_events`, `pending_requests`, `workflow_checkpoints`, `run_effects` | No run host |
| `users`, `user_*`, `scim_*`, `groups`, `group_*`, `workspaces`, `workspace_members`, `invitations`, `embed_tokens`, `host_data_protection_keys` | Identity left |
| `provider_instances`, `instance_models`, `default_models`, `model_groups`, `usage_events`, `usage_daily` | Prism Gateway |
| `audit_events`, `host_heartbeats` | The audit sink; status from leases |
| Every table of Agents, Conversations and Channels | Prism AI Studio |
| `metadata_fields`, `tags`, `dataset_commits`, `dataset_commit_items` | Designed by the platform and never built |

## 10. Queries that must stay fast

| Query | Supported by |
|---|---|
| The transition set of some datasets | `ix_documents_transition_set`, a partial index of the few documents in transition |
| One active run for a document | `ix_ingestion_runs_active_document` |
| A dataset's run changes after a version, for the event stream | `ix_ingestion_runs_dataset_version` |
| A reference to a template version | The primary key; by identity, `ix_template_versions_identity` |
| A dataset's pins, in order | The primary key of `dataset_templates` |
| A principal's grants | `ix_grants_principal` |
| An entity's neighbours | `ix_edges_from`, `ix_edges_to` |
| Artifacts that rest on a document, when its access changes or it is removed | `ix_artifacts_source_documents` |
| A user's memory, to forget it | The indexes on (`tenant_id`, `end_user`) |
| Cache lookups | Primary keys |

## 11. Partitions and retention

| Table | Partition | Kept |
|---|---|---|
| `ingestion_messages` | Month | 30 days by default; a tenant's setting may differ; old partitions are dropped |
| `embedding_cache`, `enrichment_cache`, `compilation_cache` | — | 90 days from creation |
| `webhook_deliveries` | — | 30 days |
| `quarantined_uploads` | — | 30 days |
| `ingestion_runs` and their stage rows | — | With their document; runs of a document beyond the last 20 are deleted |
| `evaluation_runs` | — | The last 50 for a set |
