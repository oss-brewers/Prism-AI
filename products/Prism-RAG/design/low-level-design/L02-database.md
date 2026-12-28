# L02 — Database

The database of Prism-RAG in PostgreSQL: the baseline of work package C7.1 (K7.1), written out. Tables that stay keep the columns the code has, with the changes of section 1 applied to all of them. The sketches name the schema `prism_rag`, the design's; the baseline as built creates its tables in the connection's schema, and taking `prism_rag` waits for the database tiers (section 2). Section 1.1 lists where the baseline as built still differs from the sketches. [Design 02](../design/02-domain-and-data-design.md) explains the model.

## 1. Conventions

| Topic | Rule | State |
|---|---|---|
| Keys | `id uuid`, version 7, made by the application, unless a table says otherwise. `xmin` is the concurrency token | Stays |
| The tenant | `tenant_id character varying(64) NOT NULL` (written `varchar(64)` below) on every tenant-owned table: a `TenantId`, 1 to 64 characters of `[A-Za-z0-9._-]` (L01, section 1) | Changed in C6.1 (schema 2.0): was `workspace_id uuid` |
| An owner, an actor | `owner_subject text NOT NULL`; actors (`created_by`, `granted_by`, `uploaded_by`, `published_by` …) `text`: a subject of 1 to 200 characters | Changed in C6.2 (schema 3.0): was `owner_user_id uuid`, and `api_keys.user_id` |
| Enumerations | Text in lower case with underscores, held by a `CHECK` of its values (`ck_<table>_<column>`). `EnumColumnConvention` does it for every enumeration property of every module: the value is the snake-case form of the member's name (`StoredEnum`, which raw SQL uses to name a value, and which still reads the older Pascal-case form). A column with a converter of its own is checked against what it writes; a text column restricted with `IsOneOf` (the connector statuses, kinds and sign-in methods) is checked too. A column the code keeps as a string with constants is not checked (section 1.1) | Changed in C7.1: the code had no check constraints, and stored some values in Pascal case |
| Sharing | `sharing` (`character varying`), `CHECK (sharing IN ('private','tenant'))`, written by `SharingColumnConverter` | Changed in C7.1: was `sharing_scope`, a string on some tables and an integer on others. The wire still says `private` or `workspace` (L10, section 2.1) |
| Times | `timestamptz` | Stays |
| Names that must be unique without regard to case | A `name_key` column beside `name`: the name in normal form and lower case | Stays |
| Soft deletion | `deleted_at` on `datasets` only. Everything else is deleted | Stays |

### 1.1 The baseline as built

C7.1 replaced the 137 migration files with one migration named `Baseline` for each of the ten contexts (Infrastructure, Access, Platform, Knowledge, Ingestion, Compilation, Memory, Templates, Retrieval, Connectors), generated from the model and completed by hand: the application role and its default grants, `schema_info` read-only to that role, the partitioned `ingestion_messages` with its monthly partitions and a default partition, the template and skill checks and the trigger that keeps a published version immutable, and forced row-level security with the policy `tenant_isolation` (`EnableTenantIsolation`). `schema_info` starts again at 1.0. Every module's model equals its baseline: no context has a pending model change (`MigrationRunnerTests`). The comparison with a listing derived from this document, `BaselineEqualsDesignTests`, waits for the database tiers, and so does the database half of `EnumerationConstraintTests`; the model half is `EnumerationColumnTests`.

Where the baseline differs from the sketches of this document, found when the document was brought to it at the end of phase C7. Each is either kept as built or changed in the code when `BaselineEqualsDesignTests` first runs; until then the baseline decides:

| Topic | The sketch | The baseline |
|---|---|---|
| The schema | `prism_rag`, with the functions `current_tenant()` and `is_system()` | The connection's schema; the policy's predicate is written out on each table (section 2). Taking `prism_rag` needs a search path on every connection, the plugin scripts and the in-process gateway store, none of which can be checked without the database tiers (C7.1, open) |
| Row-level security | Every tenant-owned table | The tables that had it before the baseline, and only those. Without it, beside section 2's list: `api_keys` (found by prefix before the tenant is known), `tenants`, `host_data_protection_keys`, `host_heartbeats` |
| Built-in templates and skills | Rows of the tenant `$builtin` | Not rows: resolved from the files embedded in the Templates module, a built-in version's id made from its identity, the same in every deployment (L04, section 7). So `dataset_templates.template_version_id` and the other pins of a version have no foreign key to `template_versions` |
| Template and skill names | `CHECK (name ~ '^(builtin/)?…')`; template kinds `ingestion`, `extraction`, `compilation`, `retrieval` | No `builtin/` prefix in a stored name; the kinds `ontology` and `profile` too (ADR-R14) |
| Columns kept as strings with constants | Checked | Not checked: `compile_backlog.reason`, `compile_runs.status`, `artifacts.kind`, `ingestion_runs.trigger`, `ingestion_stage_runs.stage`, `grants.resource_kind` and `principal_kind`, `tenants.state`, `files.source`, `chunk_overrides.kind`, `memories.forgetting_policy` and `isolation`, `webhook_deliveries.status` |
| `datasets` | `profile`; `ux_datasets_name`; `language` null | No `profile`; the unique index is `ix_datasets_owner_name`; `language` not null |
| `artifacts` | `source_documents`, `access`, `access_principals`, and the index on `source_documents` | None of them: access to compiled knowledge is decided when it is read (L07, section 1.4, as built in C5.4) |
| `ingestion_runs` | `template_version_id`, `error_code`, `trace_parent` | `pipeline_ref`, which holds the template reference; no `error_code` or `trace_parent` |
| `api_keys` | `secret_hash`, `permissions`, `dataset_scope uuid[]` | `key_hash`, `scopes`, `resource_scope text[]`, `role` (`viewer`, `editor`, `admin`, `owner`) |
| `grants` | `role` in `reader`, `editor`, `owner`; `resource_id uuid` | `role` in `viewer`, `editor`, `admin`, `owner`; `resource_id character varying(100)`; `created_at` and `updated_at` |
| `quotas`, `quota_usage` | `kind` with `storage_bytes` | `kind` with `storage` |
| Platform tables | `settings`; `rate_counters` | `platform_settings`; no `rate_counters`: request limits are counted in each instance (L09, section 7) |
| Kept that section 9 omits | — | `host_data_protection_keys` (Access) and `host_heartbeats` (Platform) |

## 2. Tenancy

```sql
-- The design's schema prism_rag is deferred until the database tiers run (section 1.1): the tables are in the
-- connection's schema, and the policy's predicate is written out on each table.

-- applied by the helper EnableTenantIsolation(tables) in each context's Baseline, once for each table under the policy
ALTER TABLE <t> ENABLE ROW LEVEL SECURITY;
ALTER TABLE <t> FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON <t>;
CREATE POLICY tenant_isolation ON <t>
    USING      (tenant_id = NULLIF(current_setting('prism.tenant_id', true), '') OR current_setting('prism.system_scope', true) = 'system')
    WITH CHECK (tenant_id = NULLIF(current_setting('prism.tenant_id', true), '') OR current_setting('prism.system_scope', true) = 'system');
```

| Rule | Detail |
|---|---|
| Setting the tenant | The connection interceptor: when a connection opens, it runs `SET ROLE` to the application's role and sets both settings with `set_config(…, false)`, from the ambient scope. `prism.system_scope` is `system` while the system scope is open, and empty otherwise |
| The two setting names | `prism.tenant_id` and `prism.system_scope`, the pair Prism-Agents proposes for the suite, held in constants of `RelationalDialect`. The policy is `tenant_isolation`, forced |
| The application's role | `prism_rag_app` (`DatabaseRoles.Application`; `PersistenceOptions.ApplicationRole`), renamed from `prismrag_app` in C7.1 with the plugin scripts and the tests, and in the deployment assets in C7.3. The Infrastructure baseline creates it when it does not exist (`NOLOGIN`) and gives it, by default privileges, `SELECT`, `INSERT`, `UPDATE`, `DELETE` on the tables and `USAGE`, `SELECT` on the sequences that the migrator's role creates; `schema_info` is read-only to it. It owns nothing, so that `FORCE` applies; the migrator's role owns the tables. The hosts connect as the owner login and take the role on every connection |
| Under the policy | The tables of each context that had row-level security before the baseline: Access `grants`; Platform `operations`, `tenant_settings`, `webhook_subscriptions`, `webhook_deliveries`, `quotas`, `quota_usage`; every table of Knowledge, Ingestion (but `search_migrations`), Compilation, Memory, Templates, Retrieval and Connectors |
| Without row-level security | `search_migrations`, `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`, `platform_settings`, `tenants`, `api_keys`, `host_data_protection_keys`, `host_heartbeats`, and the queue plugin's `jobs`, `job_dead_letters`, `job_fair_keys`, `leases`, `bus_*`. Jobs carry `tenant_id` as data, and the worker opens the scope from it |
| Built-in templates and skills | Not rows: resolved from the files embedded in the Templates module, each built-in version with an id made from its identity (L04, section 7). The design's rows of the tenant `$builtin`, readable by every tenant through the policy, were not built |

### 2.1 Moving a database of the platform's form

*History.* Before the baseline of C7.1 replaced the migration set, an existing database reached this form through ordinary migrations, in place and without losing rows, by the steps below. Those migrations are gone. A database made before the baseline is refused by the migrator, with a message that says to recreate it (drop and create it, then run the migrator) and to bring its data across with the import tool (`PreBaselineDatabaseTests`); the refusal is decided by the Infrastructure context's history holding a migration older than `MigrationsAssembly.Baseline`.

| Step | Schema | How |
|---|---|---|
| The tenant as a string | 2.0 | Every context's `TenantAsString` migration calls one idempotent routine, `PostgresDialect.MoveEveryTableToTenant` (the migration helper `MoveToTenant`), in place of the drop-and-add that the scaffolds would write. For every table with `workspace_id`, or with a `uuid` `tenant_id`, it changes the column to `character varying(64)` named `tenant_id` (the value becomes the Guid's text, `uuid::text`), drops the old policy, and creates `tenant_isolation`, forced, where row-level security was on. Its `Down` moves each table back, and fails for a tenant that is not a Guid's text, as it must. The version is a major step, since the change is not only additions; the pin test allows a major step |
| Subjects as text | 3.0 | `SubjectsAsText` in Access, Knowledge, Compilation, Memory and Platform (`MoveUserToSubject`, and `MoveSubjectBackToUser` for `Down`): `owner_user_id uuid` becomes `owner_subject text`, `api_keys.user_id` becomes `created_by text`, and the columns that held a user's id as an actor become text. A 2.x host cannot read the renamed columns, so this is a major step too |
| The end-user index | 3.1 | `MemoryEndUserIndex`: the indexes on (`tenant_id`, `end_user`) of `memory_messages` and `memory_items` (section 7) |
| Plugin scripts | — | `queue_postgres` and `secrets_dataprotection` gain `20261227_tenant`, which moves their tenant columns the same way. `search_postgres` gains `20261227_tenant`, which rebuilds the collections partitioned by the tenant, the tables the routine leaves alone (L03, section 1). A script already applied keeps its text |

| What moves with the data | Rule |
|---|---|
| A tenant that was a workspace | Its Guid's text (`TenantId.FromGuid`). Its secrets keep their entry names and data-protection purposes, so that they still decrypt |
| Owners and actors made before C6.2 | Their user's Guid as text. A caller whose subject is written in the form `usr_<hex>` no longer matches them |
| Grants and access lists of the platform's groups | Grants keep their principals. A `group:` access-list principal that held a platform group's Guid grants nothing until a permissions sync re-reads the source's access (L05, section 8) |

## 3. Knowledge

```sql
CREATE TABLE prism_rag.datasets (                          -- changed
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, owner_subject text NOT NULL,
    name varchar(128) NOT NULL, name_key varchar(128) NOT NULL, description varchar(2000),
    language varchar(35), sharing text NOT NULL DEFAULT 'private' CHECK (sharing IN ('private','tenant')),
    embedding_model varchar(500) NOT NULL,                  -- a model target, as the caller wrote it
    embedding_dimensions integer NOT NULL,
    priority integer NOT NULL DEFAULT 0 CHECK (priority BETWEEN 0 AND 100),
    settings jsonb NOT NULL DEFAULT '{}',                   -- DatasetSettings: metadataFields, builtInMetadata, autoTags (C7.1); was parsing_mode
    profile varchar(300),                                   -- new in draft 0.2: the profile last applied, pinned (builtin/graph@sha256:…); informative, the pins decide. Not in the baseline (section 1.1)
    stats jsonb NOT NULL DEFAULT '{}', is_tag_source boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL, deleted_at timestamptz);
CREATE UNIQUE INDEX ux_datasets_name ON prism_rag.datasets (tenant_id, owner_subject, name_key) WHERE deleted_at IS NULL;   -- built as ix_datasets_owner_name

CREATE TABLE prism_rag.dataset_templates (                 -- new: the ordered pins; as built in C7.1
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,
    dataset_id uuid NOT NULL REFERENCES prism_rag.datasets(id) ON DELETE CASCADE,
    position integer NOT NULL,                               -- from 0; the last pin takes every document
    reference varchar(200) NOT NULL,                         -- the reference as the caller wrote it (builtin/general, supplier-contracts@3)
    template_version_id uuid NOT NULL,                       -- the version it was pinned to; no foreign key, since a built-in version is not a row (section 2)
    created_at timestamptz NOT NULL);
CREATE UNIQUE INDEX ix_dataset_templates_dataset_id_position ON prism_rag.dataset_templates (dataset_id, position);

CREATE TABLE prism_rag.documents (                         -- changed: tenant, status casing, the template pin
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, dataset_id uuid NOT NULL REFERENCES prism_rag.datasets(id),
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
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, document_id uuid NOT NULL REFERENCES prism_rag.documents(id) ON DELETE CASCADE,
    generation integer NOT NULL,
    state text NOT NULL CHECK (state IN ('building','active','retiring','removed')),
    config_hash char(64) NOT NULL, content_hash char(64) NOT NULL, chunk_count integer NOT NULL DEFAULT 0,
    stage_results jsonb NOT NULL DEFAULT '[]', created_at timestamptz NOT NULL,
    UNIQUE (document_id, generation));
```

`datasets.settings` holds a `DatasetSettings` (L01): the metadata fields a model fills in, the built-in metadata (`file_name`, `update_time`) and the tag source (`autoTags`). They apply to every document of the dataset, whichever template ingests it (L05, section 1). The stage settings that `parsing_mode` held are the pinned templates'. `dataset_templates` keeps the form it was built in (an `id`, the `reference` as written, `created_at`) rather than the design's key of dataset and position with `pinned_by` and `pinned_at`; the unique index on dataset and position serves the same reads (C7.1, logged).

Stay with only the common changes of section 1: `blobs` (`sha256`, `size_bytes`, `media_type`, `storage_key`, `ref_count`, `unreferenced_since`; unique on tenant and hash), `folders`, `files` (`source` in `upload`, `url`, `connector`, `skill`), `upload_sessions`, `quarantined_uploads`, `dataset_rows` (unique on document, generation, row index), `chunk_overrides` (`kind` in `edit`, `add`, `disable`, `delete`; unique on document, chunk and kind).

## 4. Templates

```sql
CREATE TABLE prism_rag.templates (                         -- new
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,           -- '$builtin' for what ships
    kind text NOT NULL CHECK (kind IN ('ingestion','extraction','compilation','retrieval')),
    name varchar(64) NOT NULL CHECK (name ~ '^(builtin/)?[a-z][a-z0-9]*(-[a-z0-9]+)*$'),
    description varchar(2000), owner_subject text NOT NULL,
    sharing text NOT NULL DEFAULT 'tenant' CHECK (sharing IN ('private','tenant')),
    draft jsonb, draft_hash char(64), draft_updated_by text, draft_updated_at timestamptz,
    latest_version integer, current_version integer,        -- current: what a reference without a version resolves to
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (tenant_id, kind, name));

CREATE TABLE prism_rag.template_versions (                 -- new; immutable
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,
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
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,
    name varchar(64) NOT NULL CHECK (name ~ '^(builtin/)?[a-z][a-z0-9]*(-[a-z0-9]+)*$'),
    description varchar(1024) NOT NULL, owner_subject text NOT NULL,
    sharing text NOT NULL DEFAULT 'tenant' CHECK (sharing IN ('private','tenant')),
    latest_version char(64), created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    search tsvector GENERATED ALWAYS AS (to_tsvector('simple', name || ' ' || description)) STORED,
    UNIQUE (tenant_id, name));
CREATE INDEX ix_skills_search ON prism_rag.skills USING gin (search);

CREATE TABLE prism_rag.skill_versions (
    skill_id uuid NOT NULL REFERENCES prism_rag.skills(id) ON DELETE CASCADE,
    version char(64) NOT NULL, tenant_id varchar(64) NOT NULL, label varchar(64),
    front_matter jsonb NOT NULL, instructions_tokens integer NOT NULL, has_scripts boolean NOT NULL,
    created_by text NOT NULL, created_at timestamptz NOT NULL,
    PRIMARY KEY (skill_id, version));

CREATE TABLE prism_rag.skill_files (
    skill_id uuid NOT NULL, version char(64) NOT NULL, path varchar(400) NOT NULL CHECK (path !~ '(^|/)\.\.(/|$)' AND path !~ '^/'),
    tenant_id varchar(64) NOT NULL, role text NOT NULL CHECK (role IN ('skill','resource','script')),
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
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,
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
    tenant_id varchar(64) NOT NULL,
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
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, dataset_id uuid NOT NULL, document_id uuid,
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
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, dataset_id uuid NOT NULL,
    from_id uuid NOT NULL, to_id uuid NOT NULL, relation varchar(256) NOT NULL, weight double precision NOT NULL DEFAULT 1,
    sources jsonb NOT NULL DEFAULT '[]');
CREATE INDEX ix_edges_from ON prism_rag.artifact_edges (dataset_id, from_id, weight DESC);
CREATE INDEX ix_edges_to   ON prism_rag.artifact_edges (dataset_id, to_id, weight DESC);

CREATE TABLE prism_rag.compile_backlog (                   -- changed: the template
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, dataset_id uuid NOT NULL, document_id uuid, kind text NOT NULL,
    template_version_id uuid NOT NULL,                       -- the compilation template version (C7.1); was template_group_id and chat_model; no foreign key (section 2)
    reason text NOT NULL CHECK (reason IN ('added','changed','removed','manual')),   -- as built: character varying(16), unchecked (section 1.1)
    enqueued_at timestamptz NOT NULL, available_at timestamptz NOT NULL, attempts integer NOT NULL DEFAULT 0,
    claimed_by text, claimed_until timestamptz, again boolean NOT NULL DEFAULT false);
CREATE UNIQUE INDEX ux_backlog_item ON prism_rag.compile_backlog (dataset_id, kind, document_id) NULLS NOT DISTINCT;
```

Stay: `compile_runs` (`status` in `running`, `succeeded`, `failed`, unchecked; `template_version_id uuid NOT NULL` in place of `template_group_id` and `chat_model`), `compilation_cache`. Gone in C7.1: `compilation_template_groups`, `compilation_templates`, and their routes. The model of a compile run is the compilation template's `model`, not a column. `artifacts` as built has none of the access columns of the sketch (section 1.1).

## 7. Retrieval, memory, connectors

Stay with the common changes:

| Table | Notes |
|---|---|
| `evaluation_sets` | `cases jsonb`, at most 200. A case gains optional `answer` and `statements` for the answer measures |
| `evaluation_runs` | Gains `strategy varchar(64)` (default `hybrid`), `template varchar(300)`, `answers jsonb` (the answer measures) and `cost jsonb` as their own columns (C5.9; in the baseline since C7.1) |
| `saved_queries` | — |
| `memories` | `sharing` (C7.1); `extraction jsonb` became `extraction_template_version_id uuid` in C7.1 (null: `builtin/memory-items`), and with it the per-type prompts and the temperature went: a tenant template that extends `builtin/memory-items` carries them (L07, section 5.1). `chat_model` stays, for a host without the extraction service |
| `memory_messages` | Unique on memory and sequence. An index on (`tenant_id`, `end_user`), for forgetting a user (C6.4; in the baseline since C7.1) |
| `memory_items` | The same index |
| `data_sources` | `status` in `active`, `paused`, `needs_authorization`; `auth_method` in `none`, `api_key`, `basic`, `oauth`, `service_account`, both checked; `oauth_pending jsonb` (was the column `o_auth_pending`; C7.1). The unique index `ux_data_sources_name` on (`tenant_id`, `name_key`), C7.1: a duplicate name is refused before a credential is kept |
| `data_source_links` | `status` in `active`, `paused`, `awaiting_confirmation` |
| `sync_runs` | `kind` in `sync`, `prune`, `rebuild`, `permissions`; `status` in `running`, `succeeded`, `failed`, `throttled`, `awaiting_confirmation`. Unique on link where running |
| `source_items` | Unique on link and external identifier |

## 8. Access and platform

```sql
CREATE TABLE prism_rag.api_keys (                          -- changed: from the Identity module
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL, name varchar(100) NOT NULL,
    prefix char(12) NOT NULL UNIQUE, secret_hash char(64) NOT NULL,
    permissions text[] NOT NULL, dataset_scope uuid[],
    created_by text NOT NULL,                                -- the creator's subject, with which the key acts (L09, section 2); was user_id uuid
    created_at timestamptz NOT NULL, expires_at timestamptz, last_used_at timestamptz, revoked_at timestamptz);

CREATE TABLE prism_rag.grants (                            -- changed: from resource_grants
    id uuid PRIMARY KEY, tenant_id varchar(64) NOT NULL,
    resource_kind text NOT NULL CHECK (resource_kind IN ('dataset','memory','template','skill')),
    resource_id uuid NOT NULL,
    principal_kind varchar(10) NOT NULL CHECK (principal_kind IN ('user','group')),
    principal_id text NOT NULL,                              -- the subject or the group, as the credential names it; on the wire 'user:<subject>' or 'group:<group>'
    role text NOT NULL CHECK (role IN ('reader','editor','owner')),
    granted_by text NOT NULL, granted_at timestamptz NOT NULL,
    UNIQUE (tenant_id, resource_kind, resource_id, principal_kind, principal_id));
CREATE INDEX ix_grants_principal ON prism_rag.grants (principal_kind, principal_id);

CREATE TABLE prism_rag.tenants (                           -- new: only tenants with stored limits or settings, or all when KnownTenantsOnly
    tenant_id varchar(64) PRIMARY KEY, display_name varchar(200),
    state text NOT NULL DEFAULT 'active' CHECK (state IN ('active','suspended','erasing')),
    own_domains text[] NOT NULL DEFAULT '{}',                -- host names in lower case, at most 50, whose 'domain:' principals open a document (PUT /admin/tenants/{tenant})
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL);

CREATE TABLE prism_rag.quotas (                            -- changed: knowledge limits only
    tenant_id varchar(64) NOT NULL, kind text NOT NULL CHECK (kind IN ('documents','storage_bytes','chunks','concurrent_ingestion','datasets','memories')),
    limit_value bigint NOT NULL, updated_by text NOT NULL, updated_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind));
CREATE TABLE prism_rag.quota_usage (
    tenant_id varchar(64) NOT NULL, kind text NOT NULL, used bigint NOT NULL, measured_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind));
```

Stay with the common changes: `tenant_settings` (was `workspace_settings`), `settings` (built as `platform_settings`), `operations`, `webhook_subscriptions`, `webhook_deliveries`, `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`, and `host_heartbeats` and `host_data_protection_keys` (section 9). The design adds `rate_counters` for request limits that must hold across instances (L09, section 7); the baseline does not have it, and the limits are counted in each instance.

## 9. What the baseline does not create

| Tables | Why |
|---|---|
| `pipelines`, `pipeline_versions`, `compilation_template_groups`, `compilation_templates` | Templates |
| `runs`, `run_events`, `pending_requests`, `workflow_checkpoints`, `run_effects` | No run host |
| `users`, `user_*`, `scim_*`, `groups`, `group_*`, `workspaces`, `workspace_members`, `invitations`, `embed_tokens` | Identity left |
| `provider_instances`, `instance_models`, `default_models`, `model_groups`, `usage_events`, `usage_daily` | Prism Gateway |
| `audit_events` | The audit sink |
| Every table of Agents, Conversations and Channels | Prism AI Studio |
| `metadata_fields`, `tags`, `dataset_commits`, `dataset_commit_items` | Designed by the platform and never built |

The design also left out `host_data_protection_keys` (the hosts' key ring, encrypted in the database) and `host_heartbeats`. The baseline keeps both, in Access and Platform, because the hosts use them: the key ring protects passage handles and the heartbeats feed `GET /admin/status` (C7.1, logged).

## 10. Queries that must stay fast

| Query | Supported by |
|---|---|
| The transition set of some datasets | `ix_documents_transition_set`, a partial index of the few documents in transition |
| One active run for a document | `ix_ingestion_runs_active_document` |
| A dataset's run changes after a version, for the event stream | `ix_ingestion_runs_dataset_version` |
| A reference to a template version | The primary key; by identity, `ix_template_versions_identity` |
| A dataset's pins, in order | The unique index on (`dataset_id`, `position`) of `dataset_templates` |
| A principal's grants | `ix_grants_principal`, on the principal's kind and identifier |
| An entity's neighbours | `ix_edges_from`, `ix_edges_to` |
| Artifacts that rest on a document, when its access changes or it is removed | `ix_artifacts_source_documents` |
| A user's memory, to forget it | The indexes on (`tenant_id`, `end_user`) |
| Cache lookups | Primary keys |

## 11. Partitions and retention

| Table | Partition | Kept |
|---|---|---|
| `ingestion_messages` | Month: the baseline creates 24 monthly partitions and a default partition, and the partition job adds the next months | 30 days by default; a tenant's setting may differ; old partitions are dropped |
| `embedding_cache`, `enrichment_cache`, `compilation_cache` | — | 90 days from creation |
| `webhook_deliveries` | — | 30 days |
| `quarantined_uploads` | — | 30 days |
| `ingestion_runs` and their stage rows | — | With their document; runs of a document beyond the last 20 are deleted |
| `evaluation_runs` | — | The last 50 for a set |
