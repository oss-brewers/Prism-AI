# L02 — Database

The schema `prism_studio` in the deployment's one PostgreSQL database. This document is the baseline migration, `0001_baseline.sql`, written out. [Design 02](../design/02-domain-and-data-design.md) explains the model.

## 1. Conventions

| Topic | Rule |
|---|---|
| Names | Snake case. A table is a plural noun. A foreign key column is `<table singular>_id` |
| Keys | `uuid`, version 7, made by the application. A natural key where one is stated |
| Tenant column | `workspace_id text NOT NULL` on every table a workspace owns. It is the workspace's slug, so a row carries the same value the components know the tenant by |
| Times | `timestamptz`, to the microsecond |
| JSON | `jsonb`. A document that is hashed is stored beside its hash; the hash is of the canonical bytes, not of what `jsonb` returns |
| Deletion | Hard, except where a row has `deleted_at`, which hides it and keeps what refers to it |
| Text | `text` with a `CHECK` on length where a limit is a rule |
| Enumerations | `text` with a `CHECK`, never a PostgreSQL enum type, so that adding a value is one statement |

## 2. Tenancy

```sql
CREATE SCHEMA prism_studio;

CREATE FUNCTION prism_studio.current_workspace() RETURNS text
    LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('prism.tenant_id', true), '') $$;

CREATE FUNCTION prism_studio.is_system() RETURNS boolean
    LANGUAGE sql STABLE AS $$ SELECT coalesce(current_setting('prism.system_scope', true), '') = 'on' $$;
```

Every workspace-owned table gets the same policy, applied by a helper that the migration calls once for each table:

```sql
ALTER TABLE prism_studio.<t> ENABLE ROW LEVEL SECURITY;
ALTER TABLE prism_studio.<t> FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON prism_studio.<t>
    USING      (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system())
    WITH CHECK (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system());
```

| Rule | How |
|---|---|
| Setting the tenant | `SET LOCAL prism.tenant_id = $1` as the first statement of every transaction, from the ambient workspace. A connection is never returned to the pool with a tenant set, because the setting is local to the transaction |
| The system scope | `SET LOCAL prism.system_scope = 'on'`, only inside `SystemScope.Begin(reason)`, which writes an audit record with the reason. Used by the scheduler, retention, the operator's views and the runtime artefact route |
| The infrastructure transaction | The store's own lease polls, job queue, outbox and audit-outbox deliveries and artefact sweep see every workspace through a system transaction that writes no audit record, since an audited scope opened every second would flood the trail. Only `Prism.Studio.Stores.PostgreSql` can open one (`StudioDataSource.BeginInfrastructureAsync`, internal) |
| The application's role | Owns no table and is not a superuser, so `FORCE` applies to it. The migrator's role owns the tables |
| The two setting names | Those Prism-Agents proposes for the suite. They are constants of `Prism.Studio.Stores.PostgreSql`, to change in one place when the suite contract fixes them |
| A table without `workspace_id` | Must be on the list of section 9. A convention test compares the catalogue with that list |

## 3. Identity and workspaces

*Moved* tables keep the columns they have in Prism-RAG. Only what changes or is new is written out.

```sql
CREATE TABLE prism_studio.users (                      -- moved
    id uuid PRIMARY KEY,
    email text NOT NULL, email_normalised text NOT NULL UNIQUE,
    display_name text NOT NULL, locale text NOT NULL DEFAULT 'en',
    password_hash text, mfa_required boolean NOT NULL DEFAULT false,
    state text NOT NULL DEFAULT 'active' CHECK (state IN ('active','disabled','deleted')),
    is_operator boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL, last_sign_in_at timestamptz);
-- moved unchanged: user_logins, user_passkeys, user_tokens, user_sessions,
--                  scim_tokens, scim_users, groups, group_members, host_data_protection_keys

CREATE TABLE prism_studio.workspaces (                 -- moved; the slug becomes the key
    id text PRIMARY KEY CHECK (id ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(id) BETWEEN 3 AND 40
                               AND id NOT IN ('default','0','system','admin','api','public')),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    state text NOT NULL DEFAULT 'provisioning' CHECK (state IN ('provisioning','active','suspended','deleting')),
    created_by uuid NOT NULL,                           -- no foreign key: single mode's implicit owner is no account
    created_at timestamptz NOT NULL, state_changed_at timestamptz NOT NULL);
-- Row-level security runs on id, the slug, since the table has no workspace_id column (section 9).

CREATE TABLE prism_studio.workspace_members (          -- moved; role values change
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    user_id uuid NOT NULL,                              -- no foreign key to users, as created_by
    role text NOT NULL CHECK (role IN ('viewer','builder','admin','owner')),
    joined_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, user_id));
CREATE INDEX ix_members_user ON prism_studio.workspace_members (user_id);
-- moved, with workspace_id as text: invitations (email, role, token_hash, expiry, accepted, revoked), group_workspace_roles,
-- api_keys, embed_tokens
-- memberships_of(person), role_of(person, workspace) and invitation_by_token(hash): SECURITY DEFINER functions that read across
-- workspaces for one person or one token, opening the system scope for their own query only (L08, section 2)

CREATE TABLE prism_studio.resource_grants (            -- moved; resource kinds change
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    resource_kind text NOT NULL CHECK (resource_kind IN ('solution','design','app','tool','mcp_server','skill','prompt','sandbox_profile','context_binding')),
    resource_id text NOT NULL,
    principal_kind text NOT NULL CHECK (principal_kind IN ('user','group')),
    principal_id uuid NOT NULL,
    role text NOT NULL CHECK (role IN ('reader','editor','owner')),
    granted_by text NOT NULL,                           -- the granting principal's subject
    granted_at timestamptz NOT NULL,
    UNIQUE (workspace_id, resource_kind, resource_id, principal_kind, principal_id));

CREATE TABLE prism_studio.workspace_groups (           -- new; the directory groups a workspace shows, with a role or none
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    group_id uuid NOT NULL REFERENCES prism_studio.groups(id) ON DELETE CASCADE,
    added_by text NOT NULL, added_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, group_id));

CREATE TABLE prism_studio.workspace_policies (         -- new
    workspace_id text PRIMARY KEY REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    version integer NOT NULL CHECK (version > 0),
    policy jsonb NOT NULL,                              -- WorkspacePolicy, L08 section 4
    updated_by uuid NOT NULL, updated_at timestamptz NOT NULL);

CREATE TABLE prism_studio.workspace_policy_history (   -- new; every version, for "which policy was this published under"
    workspace_id text NOT NULL, version integer NOT NULL, policy jsonb NOT NULL,
    updated_by uuid NOT NULL, updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, version));

CREATE TABLE prism_studio.workspace_provisioning (     -- new
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    target text NOT NULL,                               -- 'gateway', 'agents', 'workflow', 'context:<binding>'
    wanted_version bigint NOT NULL,                     -- the settings revision Studio wants applied
    applied_version bigint NOT NULL DEFAULT 0,
    component_version integer,                          -- the version the component answered with
    state text NOT NULL CHECK (state IN ('pending','applied','failed')),
    last_error text, attempts integer NOT NULL DEFAULT 0, next_attempt_at timestamptz,
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, target));
CREATE INDEX ix_provisioning_due ON prism_studio.workspace_provisioning (next_attempt_at) WHERE state <> 'applied';
```

## 4. Design and publishing

```sql
CREATE TABLE prism_studio.solutions (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 24),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text CHECK (length(description) <= 2000),
    owner_user_id uuid NOT NULL, sharing_scope text NOT NULL DEFAULT 'private' CHECK (sharing_scope IN ('private','workspace')),
    tags text[] NOT NULL DEFAULT '{}',
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL, deleted_at timestamptz);
CREATE UNIQUE INDEX ux_solutions_slug ON prism_studio.solutions (workspace_id, slug) WHERE deleted_at IS NULL;

CREATE TABLE prism_studio.designs (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    solution_id uuid NOT NULL REFERENCES prism_studio.solutions(id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('agent','team','flow','context')),
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 36),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text, latest_version integer,
    live_version integer,                               -- context layers only: the activated version
    owner_user_id uuid NOT NULL, sharing_scope text NOT NULL DEFAULT 'private',
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL, deleted_at timestamptz);
CREATE UNIQUE INDEX ux_designs_slug ON prism_studio.designs (solution_id, slug) WHERE deleted_at IS NULL;

CREATE TABLE prism_studio.drafts (
    design_id uuid PRIMARY KEY REFERENCES prism_studio.designs(id) ON DELETE CASCADE,
    workspace_id text NOT NULL,
    document jsonb NOT NULL, document_hash text NOT NULL CHECK (length(document_hash) = 64),
    revision bigint NOT NULL DEFAULT 1,                 -- rises by one with every accepted save
    updated_by uuid NOT NULL, updated_at timestamptz NOT NULL,
    lock_holder uuid, lock_until timestamptz,
    findings jsonb, findings_hash text);                -- the last server checklist, and the document hash it was made for

CREATE TABLE prism_studio.draft_history (
    design_id uuid NOT NULL REFERENCES prism_studio.designs(id) ON DELETE CASCADE,
    revision bigint NOT NULL, workspace_id text NOT NULL,
    document jsonb NOT NULL, document_hash text NOT NULL,
    saved_by uuid NOT NULL, saved_at timestamptz NOT NULL,
    PRIMARY KEY (design_id, revision));

CREATE TABLE prism_studio.releases (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    solution_id uuid NOT NULL REFERENCES prism_studio.solutions(id),
    number integer NOT NULL, notes text CHECK (length(notes) <= 4000),
    published_by uuid NOT NULL, published_at timestamptz NOT NULL,
    UNIQUE (solution_id, number));

CREATE TABLE prism_studio.design_versions (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    design_id uuid NOT NULL REFERENCES prism_studio.designs(id),
    number integer NOT NULL CHECK (number > 0),
    document jsonb NOT NULL, document_hash text NOT NULL,
    notes text CHECK (length(notes) <= 4000),
    pins jsonb NOT NULL,                                -- design 02, section 6
    artefacts jsonb NOT NULL,                           -- [{kind,name,version,hash}], and for a context layer its template identities
    policy_version integer NOT NULL, studio_version text NOT NULL,
    release_id uuid REFERENCES prism_studio.releases(id),
    published_by uuid NOT NULL, published_at timestamptz NOT NULL,
    UNIQUE (design_id, number));
CREATE INDEX ix_versions_hash ON prism_studio.design_versions (design_id, document_hash);

CREATE TABLE prism_studio.published_artefacts (
    workspace_id text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('agent','workflow')),
    name text NOT NULL CHECK (length(name) <= 64),
    version text NOT NULL CHECK (length(version) <= 96),
    schema text NOT NULL,                               -- 'prism.studio/agent/1'
    content bytea NOT NULL,                             -- canonical JSON, UTF-8, exactly what was hashed
    content_hash text NOT NULL CHECK (length(content_hash) = 64),
    design_version_id uuid REFERENCES prism_studio.design_versions(id),
    published_at timestamptz NOT NULL,
    test_expires_at timestamptz,
    PRIMARY KEY (workspace_id, kind, name, version));
CREATE INDEX ix_artefacts_expiry ON prism_studio.published_artefacts (test_expires_at) WHERE test_expires_at IS NOT NULL;
CREATE INDEX ix_artefacts_version ON prism_studio.published_artefacts (design_version_id);

CREATE TABLE prism_studio.solution_templates (       -- the gallery's templates of a workspace's own
    id uuid PRIMARY KEY, workspace_id text,             -- null would be visible to all; the deployment's templates are not rows (below)
    slug text NOT NULL, name text NOT NULL, category text NOT NULL, description text,
    requires text[] NOT NULL DEFAULT '{}',              -- capabilities, e.g. {'context'}
    package jsonb NOT NULL,                             -- {"format":"prism.studio/solution-package/1","blob":"<the package, base64>"}
    created_at timestamptz NOT NULL);
CREATE UNIQUE INDEX ux_solution_templates_slug ON prism_studio.solution_templates (coalesce(workspace_id, ''), slug);
```

The gallery has four sources: Studio's own templates, embedded in the Design module as unpacked folders (a manifest and the designs' documents) that are zipped into a solution package at first use, with the documents' hashes computed then; the packages an operator names in `Prism:Studio:Gallery:Files`; the templates of extension packages (`ISolutionTemplateSource`, L01 section 8); and a workspace's own, the rows of `solution_templates`. Only the last are stored. A row keeps the package exactly as `POST /gallery` received it, the archive `POST /solutions/{solution}:export` writes, in base64 under `blob` beside the format's name, so that creating a solution from it imports the same bytes. `slug` is the template's identifier in the gallery: the manifest's `gallery.id`, or the solution's slug. An identifier that any source already holds, the deployment's included, is refused as `studio.validation` on the field `id`; the unique index catches two adds that race.

`content` is `bytea` and not `jsonb`, because `jsonb` does not return the bytes it was given, and a runtime that reads an artefact over HTTP checks the bytes against `content_hash`. An update trigger on `published_artefacts` and on `design_versions` raises an exception: the application never updates either, and the database refuses if it tries.

```sql
CREATE FUNCTION prism_studio.refuse_update() RETURNS trigger LANGUAGE plpgsql AS
$$ BEGIN RAISE EXCEPTION 'rows of % are immutable', TG_TABLE_NAME USING ERRCODE = 'restrict_violation'; END $$;
CREATE TRIGGER immutable BEFORE UPDATE ON prism_studio.published_artefacts FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_update();
CREATE TRIGGER immutable BEFORE UPDATE ON prism_studio.design_versions   FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_update();
```

## 5. Catalogue

```sql
CREATE TABLE prism_studio.tools (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    slug text NOT NULL, name text NOT NULL, description text NOT NULL,
    source_kind text NOT NULL,                          -- 'builtin','http','openapi','context', or an extension's
    source_settings jsonb NOT NULL,
    descriptor jsonb NOT NULL,                          -- ToolDescriptorPlan
    registration_hash text NOT NULL,                    -- SHA-256 of canonical {source_kind, source_settings, descriptor}
    credential_kind text, default_credential text,      -- a tool_credentials.name
    enabled boolean NOT NULL DEFAULT true,
    owner_user_id uuid NOT NULL, sharing_scope text NOT NULL DEFAULT 'workspace',
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));

CREATE TABLE prism_studio.tool_credentials (            -- moved
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    name text NOT NULL, kind text NOT NULL,             -- 'api_key','basic','oauth2','database', …
    secret_name text NOT NULL,                          -- where the value is, in the secret store
    public_fields jsonb NOT NULL DEFAULT '{}',          -- non-secret parts: a user name, a token URL
    set_by uuid NOT NULL, set_at timestamptz NOT NULL,
    UNIQUE (workspace_id, name));

CREATE TABLE prism_studio.mcp_servers (                 -- moved
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    slug text NOT NULL, name text NOT NULL, url text NOT NULL,
    headers jsonb NOT NULL DEFAULT '{}',                -- header name -> secret name
    default_risk text NOT NULL DEFAULT 'StateChanging' CHECK (default_risk IN ('ReadOnly','StateChanging','Destructive')),
    tool_risks jsonb NOT NULL DEFAULT '{}',             -- tool name -> risk, where it differs
    allowed_tools text[],                               -- null: all
    tools jsonb NOT NULL DEFAULT '[]',                  -- the list last read: name, description, schema
    tools_hash text,                                    -- of the list last read
    accepted_tools_hash text,                           -- the list an administrator accepted; pinned in plans
    refreshed_at timestamptz, enabled boolean NOT NULL DEFAULT true,
    UNIQUE (workspace_id, slug));

CREATE TABLE prism_studio.skills (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    slug text NOT NULL CHECK (length(slug) <= 64), description text NOT NULL CHECK (length(description) <= 1024),
    latest_version text, owner_user_id uuid NOT NULL, sharing_scope text NOT NULL DEFAULT 'workspace',
    created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));

CREATE TABLE prism_studio.skill_versions (
    skill_id uuid NOT NULL REFERENCES prism_studio.skills(id) ON DELETE CASCADE,
    version text NOT NULL,                              -- SHA-256 over the sorted (path, blob hash) pairs
    workspace_id text NOT NULL, label text,
    front_matter jsonb NOT NULL,                        -- name, description, licence, compatibility
    has_scripts boolean NOT NULL,
    created_by uuid NOT NULL, created_at timestamptz NOT NULL,
    PRIMARY KEY (skill_id, version));

CREATE TABLE prism_studio.skill_files (
    skill_id uuid NOT NULL, version text NOT NULL, path text NOT NULL CHECK (length(path) <= 400 AND path !~ '(^|/)\.\.(/|$)'),
    workspace_id text NOT NULL,
    role text NOT NULL CHECK (role IN ('skill','resource','script')),
    blob_hash text NOT NULL, size_bytes bigint NOT NULL, media_type text NOT NULL,
    PRIMARY KEY (skill_id, version, path),
    FOREIGN KEY (skill_id, version) REFERENCES prism_studio.skill_versions(skill_id, version) ON DELETE CASCADE);

CREATE TABLE prism_studio.prompts (
    id uuid PRIMARY KEY, workspace_id text NOT NULL, slug text NOT NULL, name text NOT NULL,
    latest_version integer, UNIQUE (workspace_id, slug));
CREATE TABLE prism_studio.prompt_versions (
    prompt_id uuid NOT NULL REFERENCES prism_studio.prompts(id) ON DELETE CASCADE, number integer NOT NULL,
    workspace_id text NOT NULL, text text NOT NULL, variables jsonb NOT NULL DEFAULT '[]',
    created_by uuid NOT NULL, created_at timestamptz NOT NULL, PRIMARY KEY (prompt_id, number));

CREATE TABLE prism_studio.guardrail_choices (
    workspace_id text NOT NULL, slug text NOT NULL,
    guardrail_id text NOT NULL,                         -- 'pii.mask'
    stage text NOT NULL CHECK (stage IN ('input','toolCall','output')),
    settings jsonb NOT NULL DEFAULT '{}', on_finding text NOT NULL CHECK (on_finding IN ('block','change','escalate')),
    escalate_to text[] NOT NULL DEFAULT '{}',
    required boolean NOT NULL DEFAULT false,            -- every agent of the workspace gets it
    registration_hash text NOT NULL, updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, slug));

CREATE TABLE prism_studio.sandbox_profiles (
    workspace_id text NOT NULL, slug text NOT NULL, name text NOT NULL,
    isolation text NOT NULL CHECK (isolation IN ('SharedKernel','UserSpaceKernel','VirtualMachine')),
    limits jsonb NOT NULL,                              -- cpu, memoryMb, timeoutSeconds, outputBytes, files
    allowed_destinations text[] NOT NULL DEFAULT '{}',
    idle_limit_seconds integer NOT NULL DEFAULT 600,
    registration_hash text NOT NULL, updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, slug));

CREATE TABLE prism_studio.secrets (                     -- names only
    workspace_id text NOT NULL, name text NOT NULL CHECK (name ~ '^[a-z][a-z0-9-]{0,62}$'),
    kind text NOT NULL, set_by uuid NOT NULL, set_at timestamptz NOT NULL, rotated_at timestamptz,
    PRIMARY KEY (workspace_id, name));

CREATE TABLE prism_studio.context_bindings (
    workspace_id text NOT NULL, slug text NOT NULL, name text NOT NULL,
    mode text NOT NULL CHECK (mode IN ('inprocess','http')),
    endpoint text, credential_secret text,              -- http only
    api_version text, state text NOT NULL DEFAULT 'unchecked' CHECK (state IN ('unchecked','ready','unreachable','unsupported')),
    checked_at timestamptz,
    PRIMARY KEY (workspace_id, slug),
    CHECK ((mode = 'http') = (endpoint IS NOT NULL)));

CREATE TABLE prism_studio.blobs (                       -- content-addressed; the bytes are kept here (STU-PLT-2)
    workspace_id text NOT NULL, hash text NOT NULL CHECK (length(hash) = 64),
    size_bytes bigint NOT NULL, media_type text NOT NULL,
    content bytea NOT NULL,
    reference_count integer NOT NULL DEFAULT 0, created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, hash));
```

A blob's bytes are in its row (`blobs.content`), not in a separate blob store, so that Studio needs PostgreSQL and nothing else.

## 6. Apps

```sql
CREATE TABLE prism_studio.apps (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    solution_id uuid NOT NULL REFERENCES prism_studio.solutions(id),
    design_id uuid NOT NULL REFERENCES prism_studio.designs(id),
    slug text NOT NULL, name text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('chat','api','schedule','webhook','channel','search')),
    live_version integer,                               -- null: not live
    access text NOT NULL DEFAULT 'members' CHECK (access IN ('members','named','link','key')),
    settings jsonb NOT NULL DEFAULT '{}',               -- by kind: greeting, citation display, cancel-on-leave, rate limits
    evaluation_gates uuid[] NOT NULL DEFAULT '{}',
    app_principal_scope jsonb NOT NULL DEFAULT '{}',    -- what the app's own identity may do
    state text NOT NULL DEFAULT 'enabled' CHECK (state IN ('enabled','disabled')),
    owner_user_id uuid NOT NULL, created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));

CREATE TABLE prism_studio.app_live_history (
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    from_version integer, to_version integer NOT NULL,
    state text NOT NULL CHECK (state IN ('applied','pending','refused','withdrawn')),
    requested_by uuid NOT NULL, requested_at timestamptz NOT NULL,
    decided_by uuid, decided_at timestamptz, reason text);
CREATE INDEX ix_live_pending ON prism_studio.app_live_history (workspace_id) WHERE state = 'pending';

CREATE TABLE prism_studio.sessions (                    -- moved: agent_sessions and conversations, merged
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    user_id uuid, visitor_id text,                      -- exactly one
    title text, component_session text,                 -- the SessionId given to Prism-Agents
    variables jsonb NOT NULL DEFAULT '{}',              -- conversation variables that persist between turns
    busy_run text,                                      -- the run in progress, for one-at-a-time
    message_count integer NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL, last_activity_at timestamptz NOT NULL,
    CHECK ((user_id IS NULL) <> (visitor_id IS NULL)));
CREATE INDEX ix_sessions_user ON prism_studio.sessions (workspace_id, app_id, user_id, last_activity_at DESC);
CREATE INDEX ix_sessions_retention ON prism_studio.sessions (workspace_id, last_activity_at);

CREATE TABLE prism_studio.messages (                    -- the transcript; partitioned by month on created_at
    id uuid NOT NULL, workspace_id text NOT NULL, session_id uuid NOT NULL,
    ordinal integer NOT NULL, role text NOT NULL CHECK (role IN ('user','assistant','system','notice')),
    text text NOT NULL, citations jsonb, attachments jsonb,
    run_id text, usage jsonb,
    feedback smallint CHECK (feedback IN (-1, 1)), feedback_comment text,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (id, created_at)) PARTITION BY RANGE (created_at);
CREATE INDEX ix_messages_session ON prism_studio.messages (session_id, ordinal);
-- no foreign key to sessions: a partitioned table's rows are deleted by session, in the transaction that deletes the session or its app

CREATE TABLE prism_studio.run_links (                   -- partitioned by month on started_at
    run_id text NOT NULL, workspace_id text NOT NULL,
    component text NOT NULL CHECK (component IN ('agents','workflow')),
    component_ref text NOT NULL,                        -- the agent run id, or the workflow instance id
    app_id uuid, design_id uuid NOT NULL, design_version_id uuid,   -- null version: a test of a draft
    artefact_kind text NOT NULL, artefact_name text NOT NULL, artefact_version text NOT NULL,
    session_id uuid, mode text NOT NULL CHECK (mode IN ('live','test','evaluation')),
    trigger text NOT NULL CHECK (trigger IN ('chat','api','schedule','webhook','channel','editor','evaluation')),
    started_by_kind text NOT NULL, started_by text NOT NULL,
    started_at timestamptz NOT NULL,
    final_status text, finished_at timestamptz, cost numeric(18,6),  -- written once, when the run ends; a cache of what the components hold
    PRIMARY KEY (run_id, started_at)) PARTITION BY RANGE (started_at);
CREATE INDEX ix_runs_app ON prism_studio.run_links (workspace_id, app_id, started_at DESC);
CREATE INDEX ix_runs_design ON prism_studio.run_links (workspace_id, design_id, started_at DESC);
CREATE INDEX ix_runs_starter ON prism_studio.run_links (workspace_id, started_by, started_at DESC);
CREATE INDEX ix_runs_open ON prism_studio.run_links (workspace_id, started_at) WHERE final_status IS NULL;

CREATE TABLE prism_studio.schedules (                   -- moved
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    cron text NOT NULL, time_zone text NOT NULL, input jsonb NOT NULL DEFAULT '{}',
    on_missed text NOT NULL DEFAULT 'run_once' CHECK (on_missed IN ('run_once','skip')),
    enabled boolean NOT NULL DEFAULT true,
    next_due_at timestamptz, last_fired_at timestamptz, last_run_id text, consecutive_failures integer NOT NULL DEFAULT 0);
CREATE INDEX ix_schedules_due ON prism_studio.schedules (next_due_at) WHERE enabled;

CREATE TABLE prism_studio.webhooks (                    -- moved
    app_id uuid PRIMARY KEY REFERENCES prism_studio.apps(id) ON DELETE CASCADE, workspace_id text NOT NULL,
    token_prefix text NOT NULL UNIQUE, token_hash text NOT NULL,     -- the path token
    methods text[] NOT NULL DEFAULT '{POST}',
    security text NOT NULL CHECK (security IN ('none','token','basic','hmac','jwt')),
    secret_name text, allowed_addresses cidr[] NOT NULL DEFAULT '{}',
    replay_window_seconds integer NOT NULL DEFAULT 300,
    respond text NOT NULL DEFAULT 'accepted' CHECK (respond IN ('accepted','result')), result_timeout_seconds integer NOT NULL DEFAULT 30);

CREATE TABLE prism_studio.webhook_calls (               -- moved; also the replay store
    id uuid PRIMARY KEY, workspace_id text NOT NULL, app_id uuid NOT NULL,
    signature_hash text, received_at timestamptz NOT NULL, source_address inet,
    outcome text NOT NULL, run_id text,
    UNIQUE (app_id, signature_hash));
-- moved unchanged apart from app_id: channels, channel_conversations, attachments

CREATE TABLE prism_studio.run_watch (                   -- the open streams of a run whose app cancels on leave, on any instance
    workspace_id text NOT NULL, run_id text NOT NULL, app_id uuid NOT NULL,
    streams integer NOT NULL DEFAULT 0 CHECK (streams >= 0),
    left_at timestamptz,                                -- set when the last stream closes, cleared when one opens
    PRIMARY KEY (workspace_id, run_id));
CREATE INDEX ix_run_watch_left ON prism_studio.run_watch (left_at) WHERE left_at IS NOT NULL;
```

As built (T3.1, T3.4): the apps tables arrive with `0006_apps.sql` and `run_watch` with `0007_following.sql`. Each monthly partition of `messages` and `run_links` gets the parent's forced row-level security, since default privileges would otherwise give the application role a partition as a table of its own. There is no default partition: a row beyond the partitions made is refused, so that a missing partition job is seen. `create_month_partitions` runs as the schema's owner (`SECURITY DEFINER`), so that the apps role, which cannot create tables, keeps two months ahead by calling it. A turn's rows are written once by an identifier derived from the run and the component's event (L07, section 3), not by session and ordinal.

## 7. Operate and infrastructure

```sql
CREATE TABLE prism_studio.evaluation_sets (           -- a set in the form of PrismAI.Agents.Evaluation, evaluating one design
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    solution_id uuid NOT NULL, solution_slug text NOT NULL, design_id uuid NOT NULL, design_slug text NOT NULL,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 60),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 200),
    agent text CHECK (agent IS NULL OR length(agent) <= 200),          -- the agent the component's files name, kept for their export
    graders text[] NOT NULL DEFAULT '{}',                               -- the component's named quality graders, which the model grader judges
    pass_rule jsonb NOT NULL DEFAULT '{"minPassRate":1.0}',
    created_by text NOT NULL, created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
CREATE INDEX ix_evalsets_design ON prism_studio.evaluation_sets (workspace_id, design_id);
CREATE TABLE prism_studio.evaluation_cases (            -- the component's case: input, conversation, tags and expectations as it writes them
    id uuid PRIMARY KEY, workspace_id text NOT NULL, set_id uuid NOT NULL REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE,
    ordinal integer NOT NULL, key text NOT NULL CHECK (length(key) BETWEEN 1 AND 200),   -- key: the case's id in the component's files
    input text NOT NULL CHECK (length(input) <= 100000), history jsonb NOT NULL DEFAULT '[]', tags text[] NOT NULL DEFAULT '{}',
    expect jsonb, enabled boolean NOT NULL DEFAULT true,
    source_run text,                                    -- the run a case was made from, for one made from a run
    created_at timestamptz NOT NULL, UNIQUE (set_id, key));
CREATE INDEX ix_evalcases_set ON prism_studio.evaluation_cases (set_id, ordinal);
CREATE TABLE prism_studio.evaluation_runs (             -- the job evaluation-run
    id uuid PRIMARY KEY, workspace_id text NOT NULL, set_id uuid NOT NULL REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE,
    design_version_id uuid, version integer CHECK (version IS NULL OR version > 0),     -- a version's run; both null for a draft's
    document_hash text,                                 -- the draft's document, for a draft's run
    entry jsonb NOT NULL,                               -- the entry artefact each case runs: the version's, or the test publication's
    min_pass_rate numeric(5,4) NOT NULL CHECK (min_pass_rate BETWEEN 0 AND 1),
    state text NOT NULL CHECK (state IN ('queued','running','passed','failed','cancelled')),
    passed integer NOT NULL DEFAULT 0, failed integer NOT NULL DEFAULT 0, not_graded integer NOT NULL DEFAULT 0,
    total integer NOT NULL CHECK (total >= 0),
    case_ids uuid[] NOT NULL,                           -- the cases it was started with: a case added while it goes is not run by it
    cost numeric(18,6), cancel_requested boolean NOT NULL DEFAULT false,
    error text CHECK (error IS NULL OR length(error) <= 1000),
    started_by text NOT NULL, started_at timestamptz NOT NULL, finished_at timestamptz,
    CHECK ((version IS NULL) = (design_version_id IS NULL)),
    CHECK (version IS NOT NULL OR document_hash IS NOT NULL));
CREATE INDEX ix_evalruns_gate ON prism_studio.evaluation_runs (set_id, version, finished_at DESC) WHERE state IN ('passed','failed');
CREATE INDEX ix_evalruns_set ON prism_studio.evaluation_runs (workspace_id, set_id, started_at DESC);
CREATE TABLE prism_studio.evaluation_results (          -- written case by case, so that a run taken up again repeats no finished case
    run_id uuid NOT NULL REFERENCES prism_studio.evaluation_runs(id) ON DELETE CASCADE, case_id uuid NOT NULL,
    workspace_id text NOT NULL, case_key text NOT NULL, input text NOT NULL,           -- the case as it was run, should it change after
    outcome text NOT NULL CHECK (outcome IN ('passed','failed','not_graded','error')),
    checks jsonb NOT NULL, output text CHECK (output IS NULL OR length(output) <= 4000),
    component_run_id text, cost numeric(18,6), duration_ms integer, finished_at timestamptz NOT NULL,
    PRIMARY KEY (run_id, case_id));

CREATE TABLE prism_studio.jobs (                        -- moved: the queue
    id uuid PRIMARY KEY, workspace_id text, queue text NOT NULL, kind text NOT NULL, payload jsonb NOT NULL,
    fair_key text, state text NOT NULL DEFAULT 'ready', attempts integer NOT NULL DEFAULT 0,
    available_at timestamptz NOT NULL, leased_by text, lease_until timestamptz,
    trace_parent text, created_at timestamptz NOT NULL);
CREATE INDEX ix_jobs_ready ON prism_studio.jobs (queue, available_at) WHERE state = 'ready';

CREATE TABLE prism_studio.leases (                      -- singletons
    name text PRIMARY KEY, holder text NOT NULL, until timestamptz NOT NULL);

CREATE TABLE prism_studio.rate_counters (               -- fixed windows, section L08.6
    key text NOT NULL, window_start timestamptz NOT NULL, count integer NOT NULL,
    PRIMARY KEY (key, window_start));

CREATE TABLE prism_studio.run_effects (                 -- the runtime pack's effect ledger, L05 section 5
    workspace_id text NOT NULL, run_id text NOT NULL, key text NOT NULL,   -- key: <run>/<node>/<step>/<call>
    state text NOT NULL CHECK (state IN ('begun','completed')),
    begun_at timestamptz NOT NULL, completed_at timestamptz,
    PRIMARY KEY (workspace_id, run_id, key));

CREATE TABLE prism_studio.runtime_timers (              -- the delay node, until Prism AI Workflow ships a timer service
    id uuid PRIMARY KEY, workspace_id text NOT NULL,
    instance_id text NOT NULL, node_id text NOT NULL, step integer NOT NULL,
    due_at timestamptz NOT NULL, fired_at timestamptz,
    UNIQUE (workspace_id, instance_id, node_id, step));
CREATE INDEX ix_timers_due ON prism_studio.runtime_timers (due_at) WHERE fired_at IS NULL;

CREATE TABLE prism_studio.audit_outbox (                -- records waiting for the audit writer, in order for each workspace
    sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workspace_id text, entry jsonb NOT NULL, created_at timestamptz NOT NULL, delivered_at timestamptz);
CREATE INDEX ix_audit_outbox_pending ON prism_studio.audit_outbox (workspace_id, sequence) WHERE delivered_at IS NULL;
-- moved unchanged: outbox_messages, inbox_messages, idempotency_records, schema_info,
--                  operations, settings, workspace_settings, retention_rules, webhook_subscriptions, webhook_deliveries
```

The evaluation tables hold a set in the form of Prism-Agents' evaluation package, so that a set exported as JSON Lines reads back unchanged; the Operate module mirrors that form, since a module references no component package, and only a test reads the component's package to prove the round trip. A set carries the slugs of its solution and design beside their identifiers, so that its files and a run's view name them without a join. A run is either of a version (`version` and `design_version_id`) or of a draft (`document_hash`); a draft's run uses the test publication made when it starts, whose artefacts expire after an hour as every test publication's do, and `entry` keeps the artefact the cases run either way. A run keeps the cases it started with in `case_ids`, and writes each case's result as it finishes, so that a run taken up again after a restart repeats no finished case; cancelling sets `cancel_requested`, which the job reads before each case starts and every two seconds while cases run, stopping those in flight. A run copies the set's threshold into `min_pass_rate` when it starts. A case's outcome is `not_graded` when the model grader could not judge it and `error` when the case could not be run; a run passes when its passed cases, over all its cases, reach `min_pass_rate`, so a case not graded or in error does not count as passed, and `failed` counts the errors with the failures. The gate of an app's live version reads the latest finished run of a named set against the version through `ix_evalruns_gate`.

## 8. Partitions and retention

| Table | Partition | Kept |
|---|---|---|
| `messages` | Month, on `created_at`. A job makes the next two months' partitions | By the workspace's session retention: rows are deleted by session; a partition older than the longest retention of any workspace is dropped whole. A deleted session takes its rows in the same transaction, and so does a deleted app for every session it had (L07, section 2), since `messages` has no foreign key to cascade from |
| `run_links` | Month, on `started_at` | As long as the workspace keeps runs. A link is deleted with its run in the component |
| `draft_history` | — | The last 50 revisions and 30 days, for each design |
| `published_artefacts` with `test_expires_at` | — | Deleted by a leased job every 5 minutes, one hour after they were made |
| `webhook_calls` | — | 30 days; within the replay window a row is also the replay check |
| `rate_counters` | — | Windows older than an hour are deleted |
| `audit_outbox` | — | Delivered rows are deleted after a day |
| `run_effects` | — | Deleted with the run's link, and at the latest 30 days after the run ended |
| `runtime_timers` | — | Fired rows are deleted after a day |
| `evaluation_runs` and `evaluation_results` | — | As long as the workspace keeps runs, except the latest finished run of each set against each version, which a gate reads. A set an app's gate names is not deleted (`studio.evaluation.set_in_use`) |

## 9. Tables without a workspace

`workspaces` (its key is the slug, and its row-level security runs on that key), `users`, `user_logins`, `user_passkeys`, `user_tokens`, `user_sessions`, `scim_tokens`, `scim_users`, `groups` (deployment groups) and `group_members`, `settings`, `host_data_protection_keys`, `signing_keys`, `schema_info`, `leases`, `rate_counters`, and the nullable-workspace tables `solution_templates`, `jobs` and `audit_outbox`. On the last three the policy allows a row whose `workspace_id` is null to the system scope only for writes, and for `solution_templates` to everyone for reads.

## 10. Queries that must stay fast

| Query | Supported by | Budget |
|---|---|---|
| The runtime's artefact lookup | The primary key of `published_artefacts` | One index probe; it is then cached for the process's life |
| A draft save | The primary key of `drafts`, with `WHERE document_hash = $expected` | One row update |
| The run list of a workspace, newest first, filtered by app | `ix_runs_app` | 50 rows from one or two partitions |
| Due schedules | `ix_schedules_due` | A range scan of what is due |
| A session's transcript | `ix_messages_session` | By session, in order |
| Pending provisioning | `ix_provisioning_due` | A partial index of what is not applied |
| The gate's latest finished run of a set against a version | `ix_evalruns_gate` | One index probe |
