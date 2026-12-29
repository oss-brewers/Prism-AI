-- 0033_baseline (T12.7; L02; L11, section 6): the schema prism_studio as the scripts 0001 to 0033 make it, for a database with no
-- script applied. The migrator applies it in one transaction and records each of those scripts in schema_info with its own name and checksum,
-- so that the database is the one the scripts would have made; a database with any script applied never meets it. Written from pg_dump of a
-- database migrated script by script, by BaselineEqualsIncrementalTests with PRISM_STUDIO_UPDATE_BASELINE=1, which also holds the two equal.
-- Never edit it by hand: change the schema with a new script, and write the baseline again for the next release.
-- equals: 8d0891b9b6fb082a31cc7b3f99e53e3c61bb85864d864dc57067ecba43b4b3e0

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_studio_app') THEN
        CREATE ROLE prism_studio_app NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
    END IF;
END $$;

CREATE EXTENSION IF NOT EXISTS citext;

SET LOCAL check_function_bodies = false;
SELECT pg_catalog.set_config('search_path', '', true);

-- FUNCTION: api_key_workspace(text)
CREATE FUNCTION prism_studio.api_key_workspace(key_prefix text) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
    found text;
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        SELECT k.workspace_id INTO found FROM api_keys k
         WHERE k.prefix = key_prefix AND k.revoked_at IS NULL AND (k.expires_at IS NULL OR k.expires_at > now());
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
    RETURN found;
END $$;

-- FUNCTION: channel_workspace(uuid)
CREATE FUNCTION prism_studio.channel_workspace(channel uuid) RETURNS text
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
    found text;
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    SELECT c.workspace_id INTO found FROM channels c WHERE c.id = channel AND c.enabled;
    PERFORM set_config('prism.system_scope', previous, true);
    RETURN found;
END $$;

-- FUNCTION: create_month_partitions(text, date, integer)
CREATE FUNCTION prism_studio.create_month_partitions(parent text, first_month date, months integer) RETURNS integer
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'prism_studio'
    AS $$
DECLARE
    month date := date_trunc('month', first_month)::date;
    name text;
    made integer := 0;
BEGIN
    FOR i IN 1..months LOOP
        name := parent || '_' || to_char(month, 'YYYYMM');
        IF to_regclass('prism_studio.' || name) IS NULL THEN
            EXECUTE format('CREATE TABLE prism_studio.%I PARTITION OF prism_studio.%I FOR VALUES FROM (%L) TO (%L)', name, parent, month, (month + interval '1 month')::date);
            PERFORM prism_studio.enable_tenant_isolation(('prism_studio.' || name)::regclass);
            made := made + 1;
        END IF;
        month := (month + interval '1 month')::date;
    END LOOP;
    RETURN made;
END $$;

-- FUNCTION: current_workspace()
CREATE FUNCTION prism_studio.current_workspace() RETURNS text
    LANGUAGE sql STABLE
    AS $$ SELECT nullif(current_setting('prism.tenant_id', true), '') $$;

-- FUNCTION: drop_month_partitions(text, date)
CREATE FUNCTION prism_studio.drop_month_partitions(parent text, before date) RETURNS integer
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'pg_catalog', 'prism_studio'
    AS $_$
DECLARE
    child record;
    month date;
    dropped integer := 0;
BEGIN
    FOR child IN
        SELECT c.relname FROM pg_inherits i
        JOIN pg_class c ON c.oid = i.inhrelid
        JOIN pg_class p ON p.oid = i.inhparent
        JOIN pg_namespace n ON n.oid = p.relnamespace
        WHERE n.nspname = 'prism_studio' AND p.relname = parent AND c.relname ~ ('^' || parent || '_[0-9]{6}$')
    LOOP
        month := to_date(right(child.relname, 6), 'YYYYMM');
        IF (month + interval '1 month')::date <= before THEN
            EXECUTE format('DROP TABLE prism_studio.%I', child.relname);
            dropped := dropped + 1;
        END IF;
    END LOOP;
    RETURN dropped;
END $_$;

-- FUNCTION: enable_tenant_isolation(regclass)
CREATE FUNCTION prism_studio.enable_tenant_isolation(target regclass) RETURNS void
    LANGUAGE plpgsql
    AS $$
BEGIN
    EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY', target);
    EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', target);
    EXECUTE format('CREATE POLICY tenant_isolation ON %s USING (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system()) WITH CHECK (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system())', target);
END $$;

-- FUNCTION: enabled_channels()
CREATE FUNCTION prism_studio.enabled_channels() RETURNS TABLE(id uuid, workspace_id text, platform text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    RETURN QUERY SELECT c.id, c.workspace_id, c.platform FROM channels c WHERE c.enabled ORDER BY c.id;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;

-- FUNCTION: invitation_by_token(text)
CREATE FUNCTION prism_studio.invitation_by_token(hash text) RETURNS TABLE(id uuid, workspace_id text, email public.citext, role text, expires_at timestamp with time zone)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        RETURN QUERY
        SELECT i.id, i.workspace_id, i.email, i.role, i.expires_at FROM invitations i
         WHERE i.token_hash = hash AND i.accepted_at IS NULL AND i.revoked_at IS NULL;
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;

-- FUNCTION: is_system()
CREATE FUNCTION prism_studio.is_system() RETURNS boolean
    LANGUAGE sql STABLE
    AS $$ SELECT coalesce(current_setting('prism.system_scope', true), '') = 'on' $$;

-- FUNCTION: memberships_of(uuid)
CREATE FUNCTION prism_studio.memberships_of(person uuid) RETURNS TABLE(workspace_id text, name text, state text, role text)
    LANGUAGE plpgsql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        RETURN QUERY
        SELECT w.id, w.name, w.state, r.role
          FROM (SELECT DISTINCT ON (roles.workspace_id) roles.workspace_id, roles.role
                  FROM (SELECT m.workspace_id, m.role FROM workspace_members m WHERE m.user_id = person
                        UNION ALL
                        SELECT g.workspace_id, g.role FROM group_workspace_roles g JOIN group_members gm ON gm.group_id = g.group_id
                         WHERE gm.user_id = person) roles
                 ORDER BY roles.workspace_id, role_rank(roles.role) DESC) r
          JOIN workspaces w ON w.id = r.workspace_id;
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;

-- FUNCTION: refuse_artefact_change()
CREATE FUNCTION prism_studio.refuse_artefact_change() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NEW.workspace_id IS DISTINCT FROM OLD.workspace_id OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.name IS DISTINCT FROM OLD.name
       OR NEW.version IS DISTINCT FROM OLD.version OR NEW.schema IS DISTINCT FROM OLD.schema OR NEW.content IS DISTINCT FROM OLD.content
       OR NEW.content_hash IS DISTINCT FROM OLD.content_hash OR NEW.published_at IS DISTINCT FROM OLD.published_at
       OR (NEW.design_version_id IS DISTINCT FROM OLD.design_version_id AND OLD.design_version_id IS NOT NULL)
       OR (NEW.test_expires_at IS NOT NULL AND NEW.test_expires_at IS DISTINCT FROM OLD.test_expires_at) THEN
        RAISE EXCEPTION 'A published artefact never changes (% % %).', OLD.kind, OLD.name, OLD.version USING ERRCODE = 'P0001';
    END IF;
    RETURN NEW;
END $$;

-- FUNCTION: refuse_update()
CREATE FUNCTION prism_studio.refuse_update() RETURNS trigger
    LANGUAGE plpgsql
    AS $$ BEGIN RAISE EXCEPTION 'rows of % are immutable', TG_TABLE_NAME USING ERRCODE = 'restrict_violation'; END $$;

-- FUNCTION: role_of(uuid, text)
CREATE FUNCTION prism_studio.role_of(person uuid, workspace text) RETURNS text
    LANGUAGE sql SECURITY DEFINER
    SET search_path TO 'prism_studio', 'pg_temp'
    AS $$
    SELECT m.role FROM memberships_of(person) m WHERE m.workspace_id = workspace
$$;

-- FUNCTION: role_rank(text)
CREATE FUNCTION prism_studio.role_rank(role text) RETURNS integer
    LANGUAGE sql IMMUTABLE
    AS $$ SELECT CASE role WHEN 'owner' THEN 4 WHEN 'admin' THEN 3 WHEN 'builder' THEN 2 WHEN 'viewer' THEN 1 ELSE 0 END $$;

-- TABLE: api_keys
CREATE TABLE prism_studio.api_keys (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    name text NOT NULL,
    prefix text NOT NULL,
    hash bytea NOT NULL,
    permissions text[] DEFAULT '{}'::text[] NOT NULL,
    apps uuid[] DEFAULT '{}'::uuid[] NOT NULL,
    user_id uuid,
    expires_at timestamp with time zone,
    last_used_at timestamp with time zone,
    revoked_at timestamp with time zone,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT api_keys_hash_check CHECK ((length(hash) = 32)),
    CONSTRAINT api_keys_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT api_keys_prefix_check CHECK ((prefix ~ '^[a-z0-9]{12}$'::text))
);

ALTER TABLE ONLY prism_studio.api_keys FORCE ROW LEVEL SECURITY;

-- TABLE: app_live_history
CREATE TABLE prism_studio.app_live_history (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    from_version integer,
    to_version integer NOT NULL,
    state text NOT NULL,
    requested_by uuid NOT NULL,
    requested_at timestamp with time zone NOT NULL,
    decided_by uuid,
    decided_at timestamp with time zone,
    reason text,
    CONSTRAINT app_live_history_state_check CHECK ((state = ANY (ARRAY['applied'::text, 'pending'::text, 'refused'::text, 'withdrawn'::text])))
);

ALTER TABLE ONLY prism_studio.app_live_history FORCE ROW LEVEL SECURITY;

-- TABLE: apps
CREATE TABLE prism_studio.apps (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    design_id uuid NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    kind text NOT NULL,
    live_version integer,
    access text DEFAULT 'members'::text NOT NULL,
    settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    evaluation_gates uuid[] DEFAULT '{}'::uuid[] NOT NULL,
    app_principal_scope jsonb DEFAULT '{}'::jsonb NOT NULL,
    state text DEFAULT 'enabled'::text NOT NULL,
    owner_user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT apps_access_check CHECK ((access = ANY (ARRAY['members'::text, 'named'::text, 'link'::text, 'key'::text]))),
    CONSTRAINT apps_kind_check CHECK ((kind = ANY (ARRAY['chat'::text, 'api'::text, 'schedule'::text, 'webhook'::text, 'channel'::text, 'search'::text, 'a2a'::text, 'agui'::text]))),
    CONSTRAINT apps_live_version_check CHECK (((live_version IS NULL) OR (live_version > 0))),
    CONSTRAINT apps_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT apps_slug_check CHECK (((slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$'::text) AND (length(slug) <= 40))),
    CONSTRAINT apps_state_check CHECK ((state = ANY (ARRAY['enabled'::text, 'disabled'::text])))
);

ALTER TABLE ONLY prism_studio.apps FORCE ROW LEVEL SECURITY;

-- TABLE: attachments
CREATE TABLE prism_studio.attachments (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    session_id uuid,
    user_id uuid,
    visitor_id text,
    name text NOT NULL,
    media_type text NOT NULL,
    size_bytes bigint NOT NULL,
    blob_hash text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT attachments_blob_hash_check CHECK ((length(blob_hash) = 64)),
    CONSTRAINT attachments_check CHECK (((user_id IS NULL) <> (visitor_id IS NULL))),
    CONSTRAINT attachments_name_check CHECK (((length(name) >= 1) AND (length(name) <= 255))),
    CONSTRAINT attachments_size_bytes_check CHECK ((size_bytes > 0))
);

ALTER TABLE ONLY prism_studio.attachments FORCE ROW LEVEL SECURITY;

-- TABLE: audit_exports
CREATE TABLE prism_studio.audit_exports (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    state text DEFAULT 'queued'::text NOT NULL,
    from_sequence bigint DEFAULT 1 NOT NULL,
    to_sequence bigint,
    from_at timestamp with time zone,
    to_at timestamp with time zone,
    requested_by text NOT NULL,
    requested_by_kind text NOT NULL,
    requested_role text,
    content bytea,
    size_bytes bigint,
    error text,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    completed_at timestamp with time zone,
    expires_at timestamp with time zone NOT NULL,
    CONSTRAINT audit_exports_check CHECK (((to_sequence IS NULL) OR (to_sequence >= from_sequence))),
    CONSTRAINT audit_exports_check1 CHECK (((to_at IS NULL) OR (from_at IS NULL) OR (to_at > from_at))),
    CONSTRAINT audit_exports_error_check CHECK (((error IS NULL) OR (length(error) <= 1000))),
    CONSTRAINT audit_exports_from_sequence_check CHECK ((from_sequence >= 1)),
    CONSTRAINT audit_exports_size_bytes_check CHECK (((size_bytes IS NULL) OR (size_bytes >= 0))),
    CONSTRAINT audit_exports_state_check CHECK ((state = ANY (ARRAY['queued'::text, 'running'::text, 'succeeded'::text, 'failed'::text])))
);

ALTER TABLE ONLY prism_studio.audit_exports FORCE ROW LEVEL SECURITY;

-- TABLE: audit_outbox
CREATE TABLE prism_studio.audit_outbox (
    id bigint NOT NULL,
    workspace_id text,
    entry jsonb NOT NULL,
    created_at timestamp with time zone NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    delivered_at timestamp with time zone,
    last_error text,
    CONSTRAINT audit_outbox_last_error_check CHECK (((last_error IS NULL) OR (length(last_error) <= 1000)))
);

ALTER TABLE ONLY prism_studio.audit_outbox FORCE ROW LEVEL SECURITY;

-- SEQUENCE: audit_outbox_id_seq
CREATE SEQUENCE prism_studio.audit_outbox_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;

-- SEQUENCE OWNED BY: audit_outbox_id_seq
ALTER SEQUENCE prism_studio.audit_outbox_id_seq OWNED BY prism_studio.audit_outbox.id;

-- TABLE: blobs
CREATE TABLE prism_studio.blobs (
    workspace_id text NOT NULL,
    hash text NOT NULL,
    size_bytes bigint NOT NULL,
    media_type text NOT NULL,
    content bytea NOT NULL,
    reference_count integer DEFAULT 0 NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT blobs_hash_check CHECK ((length(hash) = 64))
);

ALTER TABLE ONLY prism_studio.blobs FORCE ROW LEVEL SECURITY;

-- TABLE: channel_conversations
CREATE TABLE prism_studio.channel_conversations (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    channel_id uuid NOT NULL,
    conversation_key text NOT NULL,
    session_id uuid,
    created_at timestamp with time zone NOT NULL,
    last_message_at timestamp with time zone NOT NULL,
    CONSTRAINT channel_conversations_conversation_key_check CHECK (((length(conversation_key) >= 1) AND (length(conversation_key) <= 512)))
);

ALTER TABLE ONLY prism_studio.channel_conversations FORCE ROW LEVEL SECURITY;

-- TABLE: channels
CREATE TABLE prism_studio.channels (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    platform text NOT NULL,
    name text NOT NULL,
    settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    secret_name text,
    secret_settings text[] DEFAULT '{}'::text[] NOT NULL,
    enabled boolean DEFAULT false NOT NULL,
    group_mode text DEFAULT 'mention'::text NOT NULL,
    identity text DEFAULT 'visitor'::text NOT NULL,
    runtime_state text DEFAULT 'idle'::text NOT NULL,
    runtime_error text,
    runtime_connected_at timestamp with time zone,
    runtime_next_attempt_at timestamp with time zone,
    runtime_updated_at timestamp with time zone NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT channels_group_mode_check CHECK ((group_mode = ANY (ARRAY['mention'::text, 'all'::text]))),
    CONSTRAINT channels_identity_check CHECK ((identity = ANY (ARRAY['visitor'::text, 'directory'::text]))),
    CONSTRAINT channels_name_check CHECK (((length(name) >= 1) AND (length(name) <= 128))),
    CONSTRAINT channels_platform_check CHECK (((length(platform) >= 1) AND (length(platform) <= 64))),
    CONSTRAINT channels_runtime_state_check CHECK ((runtime_state = ANY (ARRAY['idle'::text, 'connected'::text, 'reconnecting'::text, 'failed'::text])))
);

ALTER TABLE ONLY prism_studio.channels FORCE ROW LEVEL SECURITY;

-- TABLE: content_keys
CREATE TABLE prism_studio.content_keys (
    workspace_id text NOT NULL,
    purpose text NOT NULL,
    key_id text NOT NULL,
    protected_key text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    retired_at timestamp with time zone,
    CONSTRAINT content_keys_key_id_check CHECK ((length(key_id) <= 100)),
    CONSTRAINT content_keys_purpose_check CHECK ((length(purpose) <= 100))
);

ALTER TABLE ONLY prism_studio.content_keys FORCE ROW LEVEL SECURITY;

-- TABLE: context_bindings
CREATE TABLE prism_studio.context_bindings (
    workspace_id text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    mode text NOT NULL,
    endpoint text,
    credential_secret text,
    api_version text,
    state text DEFAULT 'unchecked'::text NOT NULL,
    state_detail text,
    checked_at timestamp with time zone,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT context_bindings_api_version_check CHECK (((api_version IS NULL) OR (length(api_version) <= 100))),
    CONSTRAINT context_bindings_check CHECK (((mode = 'http'::text) = (endpoint IS NOT NULL))),
    CONSTRAINT context_bindings_check1 CHECK (((mode = 'http'::text) OR (credential_secret IS NULL))),
    CONSTRAINT context_bindings_credential_secret_check CHECK (((credential_secret IS NULL) OR (credential_secret ~ '^[a-z][a-z0-9-]{0,62}$'::text))),
    CONSTRAINT context_bindings_endpoint_check CHECK (((endpoint IS NULL) OR (length(endpoint) <= 2000))),
    CONSTRAINT context_bindings_mode_check CHECK ((mode = ANY (ARRAY['inprocess'::text, 'http'::text]))),
    CONSTRAINT context_bindings_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT context_bindings_slug_check CHECK ((slug ~ '^[a-z][a-z0-9-]{0,62}$'::text)),
    CONSTRAINT context_bindings_state_check CHECK ((state = ANY (ARRAY['unchecked'::text, 'ready'::text, 'unreachable'::text, 'unsupported'::text]))),
    CONSTRAINT context_bindings_state_detail_check CHECK (((state_detail IS NULL) OR (length(state_detail) <= 1000)))
);

ALTER TABLE ONLY prism_studio.context_bindings FORCE ROW LEVEL SECURITY;

-- TABLE: design_versions
CREATE TABLE prism_studio.design_versions (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    design_id uuid NOT NULL,
    number integer NOT NULL,
    document jsonb NOT NULL,
    document_hash text NOT NULL,
    notes text,
    pins jsonb NOT NULL,
    artefacts jsonb NOT NULL,
    policy_version integer NOT NULL,
    studio_version text NOT NULL,
    release_id uuid,
    published_by uuid NOT NULL,
    published_at timestamp with time zone NOT NULL,
    CONSTRAINT design_versions_notes_check CHECK ((length(notes) <= 4000)),
    CONSTRAINT design_versions_number_check CHECK ((number > 0))
);

ALTER TABLE ONLY prism_studio.design_versions FORCE ROW LEVEL SECURITY;

-- TABLE: designs
CREATE TABLE prism_studio.designs (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    kind text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    description text,
    latest_version integer,
    live_version integer,
    owner_user_id uuid NOT NULL,
    sharing_scope text DEFAULT 'private'::text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    updated_by uuid NOT NULL,
    deleted_at timestamp with time zone,
    CONSTRAINT designs_description_check CHECK ((length(description) <= 2000)),
    CONSTRAINT designs_kind_check CHECK ((kind = ANY (ARRAY['agent'::text, 'team'::text, 'flow'::text, 'context'::text]))),
    CONSTRAINT designs_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT designs_sharing_scope_check CHECK ((sharing_scope = ANY (ARRAY['private'::text, 'workspace'::text]))),
    CONSTRAINT designs_slug_check CHECK (((slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$'::text) AND (length(slug) <= 36)))
);

ALTER TABLE ONLY prism_studio.designs FORCE ROW LEVEL SECURITY;

-- TABLE: draft_history
CREATE TABLE prism_studio.draft_history (
    design_id uuid NOT NULL,
    revision bigint NOT NULL,
    workspace_id text NOT NULL,
    document jsonb NOT NULL,
    document_hash text NOT NULL,
    saved_by uuid NOT NULL,
    saved_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.draft_history FORCE ROW LEVEL SECURITY;

-- TABLE: drafts
CREATE TABLE prism_studio.drafts (
    design_id uuid NOT NULL,
    workspace_id text NOT NULL,
    document jsonb NOT NULL,
    document_hash text NOT NULL,
    revision bigint DEFAULT 1 NOT NULL,
    updated_by uuid NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    lock_holder uuid,
    lock_until timestamp with time zone,
    findings jsonb,
    findings_hash text,
    CONSTRAINT drafts_document_hash_check CHECK ((length(document_hash) = 64))
);

ALTER TABLE ONLY prism_studio.drafts FORCE ROW LEVEL SECURITY;

-- TABLE: embed_tokens
CREATE TABLE prism_studio.embed_tokens (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    name text NOT NULL,
    prefix text NOT NULL,
    hash bytea NOT NULL,
    origins text[] NOT NULL,
    expires_at timestamp with time zone,
    last_used_at timestamp with time zone,
    revoked_at timestamp with time zone,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT embed_tokens_hash_check CHECK ((length(hash) = 32)),
    CONSTRAINT embed_tokens_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT embed_tokens_origins_check CHECK (((cardinality(origins) >= 1) AND (cardinality(origins) <= 20))),
    CONSTRAINT embed_tokens_prefix_check CHECK ((prefix ~ '^[a-z0-9]{12}$'::text))
);

ALTER TABLE ONLY prism_studio.embed_tokens FORCE ROW LEVEL SECURITY;

-- TABLE: evaluation_cases
CREATE TABLE prism_studio.evaluation_cases (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    set_id uuid NOT NULL,
    ordinal integer NOT NULL,
    key text NOT NULL,
    input text NOT NULL,
    history jsonb DEFAULT '[]'::jsonb NOT NULL,
    tags text[] DEFAULT '{}'::text[] NOT NULL,
    expect jsonb,
    enabled boolean DEFAULT true NOT NULL,
    source_run text,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT evaluation_cases_input_check CHECK ((length(input) <= 100000)),
    CONSTRAINT evaluation_cases_key_check CHECK (((length(key) >= 1) AND (length(key) <= 200)))
);

ALTER TABLE ONLY prism_studio.evaluation_cases FORCE ROW LEVEL SECURITY;

-- TABLE: evaluation_results
CREATE TABLE prism_studio.evaluation_results (
    run_id uuid NOT NULL,
    case_id uuid NOT NULL,
    workspace_id text NOT NULL,
    case_key text NOT NULL,
    input text NOT NULL,
    outcome text NOT NULL,
    checks jsonb NOT NULL,
    output text,
    component_run_id text,
    cost numeric(18,6),
    duration_ms integer,
    finished_at timestamp with time zone NOT NULL,
    CONSTRAINT evaluation_results_outcome_check CHECK ((outcome = ANY (ARRAY['passed'::text, 'failed'::text, 'not_graded'::text, 'error'::text]))),
    CONSTRAINT evaluation_results_output_check CHECK (((output IS NULL) OR (length(output) <= 4000)))
);

ALTER TABLE ONLY prism_studio.evaluation_results FORCE ROW LEVEL SECURITY;

-- TABLE: evaluation_runs
CREATE TABLE prism_studio.evaluation_runs (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    set_id uuid NOT NULL,
    design_version_id uuid,
    version integer,
    document_hash text,
    entry jsonb NOT NULL,
    min_pass_rate numeric(5,4) NOT NULL,
    state text NOT NULL,
    passed integer DEFAULT 0 NOT NULL,
    failed integer DEFAULT 0 NOT NULL,
    not_graded integer DEFAULT 0 NOT NULL,
    total integer NOT NULL,
    case_ids uuid[] NOT NULL,
    cost numeric(18,6),
    cancel_requested boolean DEFAULT false NOT NULL,
    error text,
    started_by text NOT NULL,
    started_at timestamp with time zone NOT NULL,
    finished_at timestamp with time zone,
    CONSTRAINT evaluation_runs_check CHECK (((version IS NULL) = (design_version_id IS NULL))),
    CONSTRAINT evaluation_runs_check1 CHECK (((version IS NOT NULL) OR (document_hash IS NOT NULL))),
    CONSTRAINT evaluation_runs_error_check CHECK (((error IS NULL) OR (length(error) <= 1000))),
    CONSTRAINT evaluation_runs_min_pass_rate_check CHECK (((min_pass_rate >= (0)::numeric) AND (min_pass_rate <= (1)::numeric))),
    CONSTRAINT evaluation_runs_state_check CHECK ((state = ANY (ARRAY['queued'::text, 'running'::text, 'passed'::text, 'failed'::text, 'cancelled'::text]))),
    CONSTRAINT evaluation_runs_total_check CHECK ((total >= 0)),
    CONSTRAINT evaluation_runs_version_check CHECK (((version IS NULL) OR (version > 0)))
);

ALTER TABLE ONLY prism_studio.evaluation_runs FORCE ROW LEVEL SECURITY;

-- TABLE: evaluation_sets
CREATE TABLE prism_studio.evaluation_sets (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    solution_slug text NOT NULL,
    design_id uuid NOT NULL,
    design_slug text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    agent text,
    graders text[] DEFAULT '{}'::text[] NOT NULL,
    pass_rule jsonb DEFAULT '{"minPassRate": 1.0}'::jsonb NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT evaluation_sets_agent_check CHECK (((agent IS NULL) OR (length(agent) <= 200))),
    CONSTRAINT evaluation_sets_name_check CHECK (((length(name) >= 1) AND (length(name) <= 200))),
    CONSTRAINT evaluation_sets_slug_check CHECK (((slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$'::text) AND (length(slug) <= 60)))
);

ALTER TABLE ONLY prism_studio.evaluation_sets FORCE ROW LEVEL SECURITY;

-- TABLE: group_members
CREATE TABLE prism_studio.group_members (
    group_id uuid NOT NULL,
    user_id uuid NOT NULL
);

-- TABLE: group_workspace_roles
CREATE TABLE prism_studio.group_workspace_roles (
    group_id uuid NOT NULL,
    workspace_id text NOT NULL,
    role text NOT NULL,
    granted_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT group_workspace_roles_role_check CHECK ((role = ANY (ARRAY['viewer'::text, 'builder'::text, 'admin'::text])))
);

ALTER TABLE ONLY prism_studio.group_workspace_roles FORCE ROW LEVEL SECURITY;

-- TABLE: groups
CREATE TABLE prism_studio.groups (
    id uuid NOT NULL,
    display_name character varying(256) NOT NULL,
    external_id character varying(300),
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

-- TABLE: guardrail_choices
CREATE TABLE prism_studio.guardrail_choices (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    guardrail text NOT NULL,
    stage text NOT NULL,
    settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    on_finding text DEFAULT 'block'::text NOT NULL,
    escalate_to text[] DEFAULT '{}'::text[] NOT NULL,
    required boolean DEFAULT false NOT NULL,
    registration_hash text NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT guardrail_choices_guardrail_check CHECK (((length(guardrail) >= 1) AND (length(guardrail) <= 100))),
    CONSTRAINT guardrail_choices_on_finding_check CHECK ((on_finding = ANY (ARRAY['block'::text, 'change'::text, 'escalate'::text]))),
    CONSTRAINT guardrail_choices_slug_check CHECK ((slug ~ '^[a-z][a-z0-9-]{0,62}$'::text)),
    CONSTRAINT guardrail_choices_stage_check CHECK ((stage = ANY (ARRAY['input'::text, 'toolCall'::text, 'output'::text])))
);

ALTER TABLE ONLY prism_studio.guardrail_choices FORCE ROW LEVEL SECURITY;

-- TABLE: host_data_protection_keys
CREATE TABLE prism_studio.host_data_protection_keys (
    id integer NOT NULL,
    friendly_name text,
    xml text NOT NULL
);

-- SEQUENCE: host_data_protection_keys_id_seq
CREATE SEQUENCE prism_studio.host_data_protection_keys_id_seq
    AS integer
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;

-- SEQUENCE OWNED BY: host_data_protection_keys_id_seq
ALTER SEQUENCE prism_studio.host_data_protection_keys_id_seq OWNED BY prism_studio.host_data_protection_keys.id;

-- TABLE: idempotency_records
CREATE TABLE prism_studio.idempotency_records (
    workspace_id text NOT NULL,
    scope text NOT NULL,
    key text NOT NULL,
    request_hash text NOT NULL,
    status integer,
    response jsonb,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    CONSTRAINT idempotency_records_key_check CHECK ((length(key) <= 200))
);

ALTER TABLE ONLY prism_studio.idempotency_records FORCE ROW LEVEL SECURITY;

-- TABLE: inbox_messages
CREATE TABLE prism_studio.inbox_messages (
    consumer text NOT NULL,
    message_id uuid NOT NULL,
    workspace_id text,
    processed_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.inbox_messages FORCE ROW LEVEL SECURITY;

-- TABLE: invitations
CREATE TABLE prism_studio.invitations (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    email public.citext NOT NULL,
    role text NOT NULL,
    token_hash character varying(64) NOT NULL,
    invited_by uuid NOT NULL,
    invited_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone,
    accepted_by uuid,
    revoked_at timestamp with time zone,
    CONSTRAINT invitations_email_check CHECK (((length((email)::text) >= 3) AND (length((email)::text) <= 254))),
    CONSTRAINT invitations_role_check CHECK ((role = ANY (ARRAY['viewer'::text, 'builder'::text, 'admin'::text])))
);

ALTER TABLE ONLY prism_studio.invitations FORCE ROW LEVEL SECURITY;

-- TABLE: jobs
CREATE TABLE prism_studio.jobs (
    id uuid NOT NULL,
    workspace_id text,
    queue text NOT NULL,
    kind text NOT NULL,
    payload jsonb NOT NULL,
    fair_key text,
    state text DEFAULT 'ready'::text NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    available_at timestamp with time zone NOT NULL,
    leased_by text,
    lease_until timestamp with time zone,
    trace_parent text,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT jobs_state_check CHECK ((state = ANY (ARRAY['ready'::text, 'leased'::text, 'done'::text, 'dead'::text])))
);

ALTER TABLE ONLY prism_studio.jobs FORCE ROW LEVEL SECURITY;

-- TABLE: leases
CREATE TABLE prism_studio.leases (
    name text NOT NULL,
    holder text NOT NULL,
    until timestamp with time zone NOT NULL
);

-- TABLE: mcp_servers
CREATE TABLE prism_studio.mcp_servers (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    url text NOT NULL,
    headers jsonb DEFAULT '{}'::jsonb NOT NULL,
    default_risk text DEFAULT 'StateChanging'::text NOT NULL,
    tool_risks jsonb DEFAULT '{}'::jsonb NOT NULL,
    allowed_tools text[],
    tools jsonb DEFAULT '[]'::jsonb NOT NULL,
    tools_hash text,
    accepted_tools_hash text,
    refreshed_at timestamp with time zone,
    enabled boolean DEFAULT true NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    accepted_tools jsonb DEFAULT '[]'::jsonb NOT NULL,
    accepted_at timestamp with time zone,
    accepted_by text,
    refresh_error text,
    CONSTRAINT mcp_servers_default_risk_check CHECK ((default_risk = ANY (ARRAY['ReadOnly'::text, 'StateChanging'::text, 'Destructive'::text]))),
    CONSTRAINT mcp_servers_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT mcp_servers_refresh_error_check CHECK (((refresh_error IS NULL) OR (length(refresh_error) <= 2000))),
    CONSTRAINT mcp_servers_slug_check CHECK (((slug ~ '^[a-z][a-z0-9_]{0,31}$'::text) AND (slug !~ '__'::text) AND (slug !~ '_$'::text))),
    CONSTRAINT mcp_servers_url_check CHECK ((length(url) <= 2000))
);

ALTER TABLE ONLY prism_studio.mcp_servers FORCE ROW LEVEL SECURITY;

-- TABLE: messages
CREATE TABLE prism_studio.messages (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    session_id uuid NOT NULL,
    ordinal integer NOT NULL,
    role text NOT NULL,
    text text NOT NULL,
    citations jsonb,
    attachments jsonb,
    run_id text,
    usage jsonb,
    feedback smallint,
    feedback_comment text,
    created_at timestamp with time zone NOT NULL,
    suggestions jsonb,
    CONSTRAINT messages_feedback_check CHECK ((feedback = ANY (ARRAY['-1'::integer, 1]))),
    CONSTRAINT messages_role_check CHECK ((role = ANY (ARRAY['user'::text, 'assistant'::text, 'system'::text, 'notice'::text])))
)
PARTITION BY RANGE (created_at);

ALTER TABLE ONLY prism_studio.messages FORCE ROW LEVEL SECURITY;

-- TABLE: notification_settings
CREATE TABLE prism_studio.notification_settings (
    workspace_id text NOT NULL,
    user_id uuid NOT NULL,
    email boolean DEFAULT true NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.notification_settings FORCE ROW LEVEL SECURITY;

-- TABLE: notifications
CREATE TABLE prism_studio.notifications (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    user_id uuid NOT NULL,
    item_id text NOT NULL,
    run_id text NOT NULL,
    kind text NOT NULL,
    title text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    read_at timestamp with time zone,
    done_at timestamp with time zone,
    CONSTRAINT notifications_item_id_check CHECK (((length(item_id) >= 1) AND (length(item_id) <= 1024))),
    CONSTRAINT notifications_kind_check CHECK ((kind = ANY (ARRAY['toolApproval'::text, 'stepApproval'::text, 'question'::text]))),
    CONSTRAINT notifications_run_id_check CHECK (((length(run_id) >= 1) AND (length(run_id) <= 128))),
    CONSTRAINT notifications_title_check CHECK ((length(title) <= 200))
);

ALTER TABLE ONLY prism_studio.notifications FORCE ROW LEVEL SECURITY;

-- TABLE: outbox_messages
CREATE TABLE prism_studio.outbox_messages (
    id uuid NOT NULL,
    workspace_id text,
    type text NOT NULL,
    payload jsonb NOT NULL,
    occurred_at timestamp with time zone NOT NULL,
    trace_parent text,
    attempts integer DEFAULT 0 NOT NULL,
    available_at timestamp with time zone NOT NULL,
    delivered_at timestamp with time zone,
    last_error text,
    CONSTRAINT outbox_messages_type_check CHECK ((length(type) <= 200))
);

ALTER TABLE ONLY prism_studio.outbox_messages FORCE ROW LEVEL SECURITY;

-- TABLE: pending_changes
CREATE TABLE prism_studio.pending_changes (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    kind text NOT NULL,
    solution text NOT NULL,
    design text NOT NULL,
    request jsonb NOT NULL,
    requested_by text NOT NULL,
    requested_at timestamp with time zone NOT NULL,
    decision text,
    decided_by text,
    decided_at timestamp with time zone,
    comment text,
    outcome jsonb,
    CONSTRAINT pending_changes_comment_check CHECK (((comment IS NULL) OR (length(comment) <= 2000))),
    CONSTRAINT pending_changes_decision_check CHECK ((decision = ANY (ARRAY['approved'::text, 'rejected'::text]))),
    CONSTRAINT pending_changes_kind_check CHECK ((kind = 'publication'::text))
);

ALTER TABLE ONLY prism_studio.pending_changes FORCE ROW LEVEL SECURITY;

-- TABLE: privacy_requests
CREATE TABLE prism_studio.privacy_requests (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    subject text NOT NULL,
    kind text NOT NULL,
    state text NOT NULL,
    report jsonb DEFAULT '[]'::jsonb NOT NULL,
    export jsonb,
    error text,
    requested_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    completed_at timestamp with time zone,
    CONSTRAINT privacy_requests_error_check CHECK (((error IS NULL) OR (length(error) <= 1000))),
    CONSTRAINT privacy_requests_kind_check CHECK ((kind = ANY (ARRAY['export'::text, 'delete'::text]))),
    CONSTRAINT privacy_requests_state_check CHECK ((state = ANY (ARRAY['queued'::text, 'running'::text, 'succeeded'::text, 'failed'::text]))),
    CONSTRAINT privacy_requests_subject_check CHECK (((length(subject) >= 1) AND (length(subject) <= 200)))
);

ALTER TABLE ONLY prism_studio.privacy_requests FORCE ROW LEVEL SECURITY;

-- TABLE: prompt_versions
CREATE TABLE prism_studio.prompt_versions (
    workspace_id text NOT NULL,
    prompt_id uuid NOT NULL,
    number integer NOT NULL,
    text text NOT NULL,
    variables text[] DEFAULT '{}'::text[] NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT prompt_versions_number_check CHECK ((number >= 1)),
    CONSTRAINT prompt_versions_text_check CHECK (((length(text) >= 1) AND (length(text) <= 100000)))
);

ALTER TABLE ONLY prism_studio.prompt_versions FORCE ROW LEVEL SECURITY;

-- TABLE: prompts
CREATE TABLE prism_studio.prompts (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    description text,
    latest_version integer DEFAULT 0 NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT prompts_description_check CHECK (((description IS NULL) OR (length(description) <= 500))),
    CONSTRAINT prompts_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT prompts_slug_check CHECK ((slug ~ '^[a-z][a-z0-9-]{0,62}$'::text))
);

ALTER TABLE ONLY prism_studio.prompts FORCE ROW LEVEL SECURITY;

-- TABLE: published_artefacts
CREATE TABLE prism_studio.published_artefacts (
    workspace_id text NOT NULL,
    kind text NOT NULL,
    name text NOT NULL,
    version text NOT NULL,
    schema text NOT NULL,
    content bytea NOT NULL,
    content_hash text NOT NULL,
    design_version_id uuid,
    published_at timestamp with time zone NOT NULL,
    test_expires_at timestamp with time zone,
    CONSTRAINT published_artefacts_content_hash_check CHECK ((length(content_hash) = 64)),
    CONSTRAINT published_artefacts_kind_check CHECK ((kind = ANY (ARRAY['agent'::text, 'workflow'::text]))),
    CONSTRAINT published_artefacts_name_check CHECK (((length(name) <= 64) AND (name ~ '^[a-z][a-z0-9-]*$'::text))),
    CONSTRAINT published_artefacts_version_check CHECK ((length(version) <= 96))
);

ALTER TABLE ONLY prism_studio.published_artefacts FORCE ROW LEVEL SECURITY;

-- TABLE: rate_counters
CREATE TABLE prism_studio.rate_counters (
    key text NOT NULL,
    window_start timestamp with time zone NOT NULL,
    count integer NOT NULL,
    CONSTRAINT rate_counters_key_check CHECK ((length(key) <= 200))
);

-- TABLE: releases
CREATE TABLE prism_studio.releases (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    number integer NOT NULL,
    notes text,
    published_by uuid NOT NULL,
    published_at timestamp with time zone NOT NULL,
    CONSTRAINT releases_notes_check CHECK ((length(notes) <= 4000))
);

ALTER TABLE ONLY prism_studio.releases FORCE ROW LEVEL SECURITY;

-- TABLE: resource_grants
CREATE TABLE prism_studio.resource_grants (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    resource_kind text NOT NULL,
    resource_id text NOT NULL,
    principal_kind text NOT NULL,
    principal_id uuid NOT NULL,
    role text NOT NULL,
    granted_by text NOT NULL,
    granted_at timestamp with time zone NOT NULL,
    CONSTRAINT resource_grants_principal_kind_check CHECK ((principal_kind = ANY (ARRAY['user'::text, 'group'::text]))),
    CONSTRAINT resource_grants_resource_id_check CHECK (((length(resource_id) >= 1) AND (length(resource_id) <= 200))),
    CONSTRAINT resource_grants_resource_kind_check CHECK ((resource_kind = ANY (ARRAY['solution'::text, 'design'::text, 'app'::text, 'tool'::text, 'mcp_server'::text, 'skill'::text, 'prompt'::text, 'sandbox_profile'::text, 'context_binding'::text]))),
    CONSTRAINT resource_grants_role_check CHECK ((role = ANY (ARRAY['reader'::text, 'editor'::text, 'owner'::text])))
);

ALTER TABLE ONLY prism_studio.resource_grants FORCE ROW LEVEL SECURITY;

-- TABLE: run_children
CREATE TABLE prism_studio.run_children (
    workspace_id text NOT NULL,
    child_run_id text NOT NULL,
    run_id text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT run_children_child_run_id_check CHECK (((length(child_run_id) >= 1) AND (length(child_run_id) <= 200))),
    CONSTRAINT run_children_run_id_check CHECK (((length(run_id) >= 1) AND (length(run_id) <= 200)))
);

ALTER TABLE ONLY prism_studio.run_children FORCE ROW LEVEL SECURITY;

-- TABLE: run_effects
CREATE TABLE prism_studio.run_effects (
    workspace_id text NOT NULL,
    run_id text NOT NULL,
    key text NOT NULL,
    state text NOT NULL,
    begun_at timestamp with time zone NOT NULL,
    completed_at timestamp with time zone,
    CONSTRAINT run_effects_key_check CHECK (((length(key) >= 1) AND (length(key) <= 400))),
    CONSTRAINT run_effects_state_check CHECK ((state = ANY (ARRAY['begun'::text, 'completed'::text])))
);

ALTER TABLE ONLY prism_studio.run_effects FORCE ROW LEVEL SECURITY;

-- TABLE: run_links
CREATE TABLE prism_studio.run_links (
    run_id text NOT NULL,
    workspace_id text NOT NULL,
    component text NOT NULL,
    component_ref text NOT NULL,
    app_id uuid,
    design_id uuid NOT NULL,
    design_version_id uuid,
    artefact_kind text NOT NULL,
    artefact_name text NOT NULL,
    artefact_version text NOT NULL,
    session_id uuid,
    mode text NOT NULL,
    trigger text NOT NULL,
    started_by_kind text NOT NULL,
    started_by text NOT NULL,
    started_at timestamp with time zone NOT NULL,
    final_status text,
    finished_at timestamp with time zone,
    cost numeric(18,6),
    version integer,
    CONSTRAINT run_links_component_check CHECK ((component = ANY (ARRAY['agents'::text, 'workflow'::text]))),
    CONSTRAINT run_links_mode_check CHECK ((mode = ANY (ARRAY['live'::text, 'test'::text, 'evaluation'::text]))),
    CONSTRAINT run_links_trigger_check CHECK ((trigger = ANY (ARRAY['chat'::text, 'api'::text, 'schedule'::text, 'webhook'::text, 'event'::text, 'channel'::text, 'editor'::text, 'evaluation'::text]))),
    CONSTRAINT run_links_version_check CHECK (((version IS NULL) OR (version > 0)))
)
PARTITION BY RANGE (started_at);

ALTER TABLE ONLY prism_studio.run_links FORCE ROW LEVEL SECURITY;

-- TABLE: run_passages
CREATE TABLE prism_studio.run_passages (
    workspace_id text NOT NULL,
    run_id text NOT NULL,
    number integer NOT NULL,
    binding text NOT NULL,
    chunk text NOT NULL,
    ref text,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT run_passages_binding_check CHECK ((binding ~ '^[a-z][a-z0-9-]{0,62}$'::text)),
    CONSTRAINT run_passages_chunk_check CHECK ((length(chunk) <= 500)),
    CONSTRAINT run_passages_number_check CHECK ((number > 0)),
    CONSTRAINT run_passages_ref_check CHECK (((ref IS NULL) OR (length(ref) <= 4000))),
    CONSTRAINT run_passages_run_id_check CHECK ((length(run_id) <= 200))
);

ALTER TABLE ONLY prism_studio.run_passages FORCE ROW LEVEL SECURITY;

-- TABLE: run_watch
CREATE TABLE prism_studio.run_watch (
    workspace_id text NOT NULL,
    run_id text NOT NULL,
    app_id uuid NOT NULL,
    streams integer DEFAULT 0 NOT NULL,
    left_at timestamp with time zone,
    CONSTRAINT run_watch_streams_check CHECK ((streams >= 0))
);

ALTER TABLE ONLY prism_studio.run_watch FORCE ROW LEVEL SECURITY;

-- TABLE: runtime_timers
CREATE TABLE prism_studio.runtime_timers (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    instance_id text NOT NULL,
    node_id text NOT NULL,
    step integer NOT NULL,
    due_at timestamp with time zone NOT NULL,
    fired_at timestamp with time zone
);

ALTER TABLE ONLY prism_studio.runtime_timers FORCE ROW LEVEL SECURITY;

-- TABLE: sandbox_profiles
CREATE TABLE prism_studio.sandbox_profiles (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    isolation text NOT NULL,
    limits jsonb DEFAULT '{}'::jsonb NOT NULL,
    allowed_destinations text[] DEFAULT '{}'::text[] NOT NULL,
    idle_limit_seconds integer DEFAULT 300 NOT NULL,
    registration_hash text NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT sandbox_profiles_idle_limit_seconds_check CHECK (((idle_limit_seconds >= 1) AND (idle_limit_seconds <= 86400))),
    CONSTRAINT sandbox_profiles_isolation_check CHECK ((isolation = ANY (ARRAY['SharedKernel'::text, 'UserSpaceKernel'::text, 'VirtualMachine'::text]))),
    CONSTRAINT sandbox_profiles_slug_check CHECK ((slug ~ '^[a-z][a-z0-9-]{0,62}$'::text))
);

ALTER TABLE ONLY prism_studio.sandbox_profiles FORCE ROW LEVEL SECURITY;

-- TABLE: schedules
CREATE TABLE prism_studio.schedules (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    cron text NOT NULL,
    time_zone text NOT NULL,
    input jsonb DEFAULT '{}'::jsonb NOT NULL,
    on_missed text DEFAULT 'run_once'::text NOT NULL,
    enabled boolean DEFAULT true NOT NULL,
    next_due_at timestamp with time zone,
    last_fired_at timestamp with time zone,
    last_run_id text,
    last_ended_run_id text,
    consecutive_failures integer DEFAULT 0 NOT NULL,
    last_skipped_at timestamp with time zone,
    last_error text,
    created_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT schedules_cron_check CHECK (((length(cron) >= 1) AND (length(cron) <= 200))),
    CONSTRAINT schedules_on_missed_check CHECK ((on_missed = ANY (ARRAY['run_once'::text, 'skip'::text]))),
    CONSTRAINT schedules_time_zone_check CHECK (((length(time_zone) >= 1) AND (length(time_zone) <= 100)))
);

ALTER TABLE ONLY prism_studio.schedules FORCE ROW LEVEL SECURITY;

-- TABLE: scim_tokens
CREATE TABLE prism_studio.scim_tokens (
    id uuid NOT NULL,
    name character varying(100) NOT NULL,
    prefix character varying(12) NOT NULL,
    token_hash character varying(64) NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone,
    last_used_at timestamp with time zone,
    revoked_at timestamp with time zone
);

-- TABLE: scim_users
CREATE TABLE prism_studio.scim_users (
    user_id uuid NOT NULL,
    user_name character varying(300) NOT NULL,
    external_id character varying(300),
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

-- TABLE: secret_values
CREATE TABLE prism_studio.secret_values (
    workspace_id text NOT NULL,
    name text NOT NULL,
    protected text NOT NULL,
    version integer NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.secret_values FORCE ROW LEVEL SECURITY;

-- TABLE: secrets
CREATE TABLE prism_studio.secrets (
    workspace_id text NOT NULL,
    name text NOT NULL,
    description text,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    kind text DEFAULT 'opaque'::text NOT NULL,
    version integer DEFAULT 1 NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT secrets_description_check CHECK (((description IS NULL) OR (length(description) <= 500))),
    CONSTRAINT secrets_kind_check CHECK ((kind = ANY (ARRAY['opaque'::text, 'api-key'::text, 'password'::text, 'token'::text, 'certificate'::text, 'connection-string'::text]))),
    CONSTRAINT secrets_name_check CHECK ((name ~ '^[a-z][a-z0-9-]{0,62}$'::text))
);

ALTER TABLE ONLY prism_studio.secrets FORCE ROW LEVEL SECURITY;

-- TABLE: sessions
CREATE TABLE prism_studio.sessions (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    user_id uuid,
    visitor_id text,
    title text,
    component_session text,
    variables jsonb DEFAULT '{}'::jsonb NOT NULL,
    busy_run text,
    message_count integer DEFAULT 0 NOT NULL,
    created_at timestamp with time zone NOT NULL,
    last_activity_at timestamp with time zone NOT NULL,
    pinned boolean DEFAULT false NOT NULL,
    title_by_user boolean DEFAULT false NOT NULL,
    CONSTRAINT sessions_check CHECK (((user_id IS NULL) <> (visitor_id IS NULL)))
);

ALTER TABLE ONLY prism_studio.sessions FORCE ROW LEVEL SECURITY;

-- TABLE: settings
CREATE TABLE prism_studio.settings (
    key text NOT NULL,
    value jsonb NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

-- TABLE: signing_keys
CREATE TABLE prism_studio.signing_keys (
    kid text NOT NULL,
    algorithm text DEFAULT 'ES256'::text NOT NULL,
    private_key text NOT NULL,
    public_jwk jsonb NOT NULL,
    created_at timestamp with time zone NOT NULL,
    retires_at timestamp with time zone NOT NULL,
    CONSTRAINT signing_keys_algorithm_check CHECK ((algorithm = 'ES256'::text))
);

-- TABLE: skill_files
CREATE TABLE prism_studio.skill_files (
    skill_id uuid NOT NULL,
    version text NOT NULL,
    path text NOT NULL,
    workspace_id text NOT NULL,
    role text NOT NULL,
    blob_hash text NOT NULL,
    size_bytes bigint NOT NULL,
    media_type text NOT NULL,
    CONSTRAINT skill_files_blob_hash_check CHECK ((length(blob_hash) = 64)),
    CONSTRAINT skill_files_path_check CHECK ((((length(path) >= 1) AND (length(path) <= 400)) AND (path !~ '(^|/)\.\.?(/|$)'::text) AND (path !~ '^/'::text) AND (path !~ '\\'::text))),
    CONSTRAINT skill_files_role_check CHECK ((role = ANY (ARRAY['skill'::text, 'resource'::text, 'script'::text]))),
    CONSTRAINT skill_files_size_bytes_check CHECK ((size_bytes >= 0))
);

ALTER TABLE ONLY prism_studio.skill_files FORCE ROW LEVEL SECURITY;

-- TABLE: skill_versions
CREATE TABLE prism_studio.skill_versions (
    skill_id uuid NOT NULL,
    version text NOT NULL,
    workspace_id text NOT NULL,
    number integer NOT NULL,
    label text,
    front_matter jsonb NOT NULL,
    has_scripts boolean NOT NULL,
    size_bytes bigint NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT skill_versions_label_check CHECK ((length(label) <= 100)),
    CONSTRAINT skill_versions_number_check CHECK ((number >= 1)),
    CONSTRAINT skill_versions_size_bytes_check CHECK ((size_bytes >= 0)),
    CONSTRAINT skill_versions_version_check CHECK ((length(version) = 64))
);

ALTER TABLE ONLY prism_studio.skill_versions FORCE ROW LEVEL SECURITY;

-- TABLE: skills
CREATE TABLE prism_studio.skills (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    description text NOT NULL,
    latest_version text,
    latest_number integer DEFAULT 0 NOT NULL,
    owner_user_id text NOT NULL,
    sharing_scope text DEFAULT 'workspace'::text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT skills_description_check CHECK (((length(description) >= 1) AND (length(description) <= 1024))),
    CONSTRAINT skills_latest_number_check CHECK ((latest_number >= 0)),
    CONSTRAINT skills_latest_version_check CHECK ((length(latest_version) = 64)),
    CONSTRAINT skills_sharing_scope_check CHECK ((sharing_scope = 'workspace'::text)),
    CONSTRAINT skills_slug_check CHECK (((length(slug) <= 64) AND (slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'::text)))
);

ALTER TABLE ONLY prism_studio.skills FORCE ROW LEVEL SECURITY;

-- TABLE: solution_templates
CREATE TABLE prism_studio.solution_templates (
    id uuid NOT NULL,
    workspace_id text,
    slug text NOT NULL,
    name text NOT NULL,
    category text NOT NULL,
    description text,
    requires text[] DEFAULT '{}'::text[] NOT NULL,
    package jsonb NOT NULL,
    created_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.solution_templates FORCE ROW LEVEL SECURITY;

-- TABLE: solutions
CREATE TABLE prism_studio.solutions (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    description text,
    owner_user_id uuid NOT NULL,
    sharing_scope text DEFAULT 'private'::text NOT NULL,
    tags text[] DEFAULT '{}'::text[] NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    updated_by uuid NOT NULL,
    deleted_at timestamp with time zone,
    CONSTRAINT solutions_description_check CHECK ((length(description) <= 2000)),
    CONSTRAINT solutions_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT solutions_sharing_scope_check CHECK ((sharing_scope = ANY (ARRAY['private'::text, 'workspace'::text]))),
    CONSTRAINT solutions_slug_check CHECK (((slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$'::text) AND (length(slug) <= 24)))
);

ALTER TABLE ONLY prism_studio.solutions FORCE ROW LEVEL SECURITY;

-- TABLE: tool_credentials
CREATE TABLE prism_studio.tool_credentials (
    workspace_id text NOT NULL,
    name text NOT NULL,
    kind text NOT NULL,
    secret_name text NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    public_fields jsonb DEFAULT '{}'::jsonb NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT tool_credentials_kind_check CHECK ((kind = ANY (ARRAY['bearer'::text, 'header'::text, 'query'::text, 'basic'::text, 'oauth2'::text]))),
    CONSTRAINT tool_credentials_name_check CHECK ((name ~ '^[a-z][a-z0-9-]{0,62}$'::text))
);

ALTER TABLE ONLY prism_studio.tool_credentials FORCE ROW LEVEL SECURITY;

-- TABLE: tools
CREATE TABLE prism_studio.tools (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    slug text NOT NULL,
    name text NOT NULL,
    description text NOT NULL,
    source_kind text NOT NULL,
    source_settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    descriptor jsonb NOT NULL,
    registration_hash text NOT NULL,
    origin jsonb,
    credential_kind text,
    default_credential text,
    builtin boolean DEFAULT false NOT NULL,
    enabled boolean DEFAULT true NOT NULL,
    sharing_scope text DEFAULT 'workspace'::text NOT NULL,
    created_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT tools_credential_kind_check CHECK (((credential_kind IS NULL) OR (length(credential_kind) <= 100))),
    CONSTRAINT tools_default_credential_check CHECK (((default_credential IS NULL) OR (default_credential ~ '^[a-z][a-z0-9-]{0,62}$'::text))),
    CONSTRAINT tools_description_check CHECK ((length(description) <= 4000)),
    CONSTRAINT tools_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT tools_sharing_scope_check CHECK ((sharing_scope = ANY (ARRAY['workspace'::text, 'private'::text]))),
    CONSTRAINT tools_slug_check CHECK ((slug ~ '^[a-z][a-z0-9-]{0,62}$'::text)),
    CONSTRAINT tools_source_kind_check CHECK (((length(source_kind) >= 1) AND (length(source_kind) <= 100)))
);

ALTER TABLE ONLY prism_studio.tools FORCE ROW LEVEL SECURITY;

-- TABLE: user_logins
CREATE TABLE prism_studio.user_logins (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    provider character varying(100) NOT NULL,
    provider_subject character varying(300) NOT NULL
);

-- TABLE: user_passkeys
CREATE TABLE prism_studio.user_passkeys (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    credential_id bytea NOT NULL,
    public_key bytea NOT NULL,
    name character varying(100) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    sign_count bigint NOT NULL,
    transports text[],
    is_user_verified boolean NOT NULL,
    is_backup_eligible boolean NOT NULL,
    is_backed_up boolean NOT NULL,
    attestation_object bytea NOT NULL,
    client_data_json bytea NOT NULL,
    last_used_at timestamp with time zone
);

-- TABLE: user_sessions
CREATE TABLE prism_studio.user_sessions (
    id character varying(64) NOT NULL,
    user_id uuid NOT NULL,
    ticket bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    last_seen_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    absolute_expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    agent character varying(300),
    address character varying(45)
);

-- TABLE: user_tokens
CREATE TABLE prism_studio.user_tokens (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    purpose character varying(30) NOT NULL,
    token_hash character varying(64) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone
);

-- TABLE: users
CREATE TABLE prism_studio.users (
    id uuid NOT NULL,
    email public.citext NOT NULL,
    display_name character varying(100) NOT NULL,
    password_hash character varying(500),
    status character varying(20) NOT NULL,
    is_operator boolean DEFAULT false NOT NULL,
    email_confirmed boolean NOT NULL,
    locale character varying(35) NOT NULL,
    time_zone character varying(64) NOT NULL,
    theme character varying(10) NOT NULL,
    avatar_blob character varying(1024),
    failed_sign_ins integer NOT NULL,
    failures_since timestamp with time zone,
    locked_until timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    last_sign_in_at timestamp with time zone,
    mfa_state jsonb NOT NULL,
    CONSTRAINT users_status_check CHECK (((status)::text = ANY ((ARRAY['Active'::character varying, 'Disabled'::character varying, 'Deleted'::character varying])::text[])))
);

-- TABLE: webhook_calls
CREATE TABLE prism_studio.webhook_calls (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL,
    signature_hash text,
    received_at timestamp with time zone NOT NULL,
    source_address inet,
    method text NOT NULL,
    status integer NOT NULL,
    outcome text NOT NULL,
    run_id text
);

ALTER TABLE ONLY prism_studio.webhook_calls FORCE ROW LEVEL SECURITY;

-- TABLE: webhook_deliveries
CREATE TABLE prism_studio.webhook_deliveries (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    subscription_id uuid NOT NULL,
    event_id uuid NOT NULL,
    event_type text NOT NULL,
    payload jsonb NOT NULL,
    state text DEFAULT 'pending'::text NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    next_attempt_at timestamp with time zone NOT NULL,
    log jsonb DEFAULT '[]'::jsonb NOT NULL,
    created_at timestamp with time zone NOT NULL,
    delivered_at timestamp with time zone,
    CONSTRAINT webhook_deliveries_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'delivered'::text, 'failed'::text])))
);

ALTER TABLE ONLY prism_studio.webhook_deliveries FORCE ROW LEVEL SECURITY;

-- TABLE: webhook_subscriptions
CREATE TABLE prism_studio.webhook_subscriptions (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    url text NOT NULL,
    events text[] NOT NULL,
    description text,
    secret_name text NOT NULL,
    previous_secret_name text,
    previous_expires_at timestamp with time zone,
    enabled boolean DEFAULT true NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT webhook_subscriptions_description_check CHECK (((description IS NULL) OR (length(description) <= 500))),
    CONSTRAINT webhook_subscriptions_url_check CHECK (((length(url) >= 1) AND (length(url) <= 2000)))
);

ALTER TABLE ONLY prism_studio.webhook_subscriptions FORCE ROW LEVEL SECURITY;

-- TABLE: webhooks
CREATE TABLE prism_studio.webhooks (
    app_id uuid NOT NULL,
    workspace_id text NOT NULL,
    token_prefix text NOT NULL,
    token_hash text NOT NULL,
    methods text[] DEFAULT '{POST}'::text[] NOT NULL,
    security text NOT NULL,
    secret_name text,
    previous_secret_name text,
    previous_expires_at timestamp with time zone,
    header text,
    username text,
    issuer text,
    audience text,
    allowed_addresses cidr[] DEFAULT '{}'::cidr[] NOT NULL,
    replay_window_seconds integer DEFAULT 300 NOT NULL,
    respond text DEFAULT 'accepted'::text NOT NULL,
    result_timeout_seconds integer DEFAULT 30 NOT NULL,
    enabled boolean DEFAULT true NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    rotated_at timestamp with time zone NOT NULL,
    CONSTRAINT webhooks_replay_window_seconds_check CHECK (((replay_window_seconds >= 1) AND (replay_window_seconds <= 3600))),
    CONSTRAINT webhooks_respond_check CHECK ((respond = ANY (ARRAY['accepted'::text, 'result'::text]))),
    CONSTRAINT webhooks_result_timeout_seconds_check CHECK (((result_timeout_seconds >= 1) AND (result_timeout_seconds <= 300))),
    CONSTRAINT webhooks_security_check CHECK ((security = ANY (ARRAY['none'::text, 'token'::text, 'basic'::text, 'hmac'::text, 'jwt'::text]))),
    CONSTRAINT webhooks_token_hash_check CHECK ((length(token_hash) = 64)),
    CONSTRAINT webhooks_token_prefix_check CHECK ((length(token_prefix) = 12))
);

ALTER TABLE ONLY prism_studio.webhooks FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_groups
CREATE TABLE prism_studio.workspace_groups (
    workspace_id text NOT NULL,
    group_id uuid NOT NULL,
    added_by text NOT NULL,
    added_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY prism_studio.workspace_groups FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_members
CREATE TABLE prism_studio.workspace_members (
    workspace_id text NOT NULL,
    user_id uuid NOT NULL,
    role text NOT NULL,
    joined_at timestamp with time zone NOT NULL,
    CONSTRAINT workspace_members_role_check CHECK ((role = ANY (ARRAY['viewer'::text, 'builder'::text, 'admin'::text, 'owner'::text])))
);

ALTER TABLE ONLY prism_studio.workspace_members FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_operations
CREATE TABLE prism_studio.workspace_operations (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    kind text NOT NULL,
    state text DEFAULT 'running'::text NOT NULL,
    steps jsonb DEFAULT '[]'::jsonb NOT NULL,
    requested_by text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    completed_at timestamp with time zone,
    seq bigint NOT NULL,
    CONSTRAINT workspace_operations_kind_check CHECK ((kind = ANY (ARRAY['create'::text, 'delete'::text, 'suspend'::text, 'resume'::text]))),
    CONSTRAINT workspace_operations_state_check CHECK ((state = ANY (ARRAY['running'::text, 'completed'::text, 'failed'::text])))
);

ALTER TABLE ONLY prism_studio.workspace_operations FORCE ROW LEVEL SECURITY;

-- SEQUENCE: workspace_operations_seq_seq
ALTER TABLE prism_studio.workspace_operations ALTER COLUMN seq ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME prism_studio.workspace_operations_seq_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

-- TABLE: workspace_policies
CREATE TABLE prism_studio.workspace_policies (
    workspace_id text NOT NULL,
    version integer NOT NULL,
    policy jsonb NOT NULL,
    updated_by text NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT workspace_policies_version_check CHECK ((version >= 1))
);

ALTER TABLE ONLY prism_studio.workspace_policies FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_policy_history
CREATE TABLE prism_studio.workspace_policy_history (
    workspace_id text NOT NULL,
    version integer NOT NULL,
    policy jsonb NOT NULL,
    changed_by text NOT NULL,
    changed_at timestamp with time zone NOT NULL,
    CONSTRAINT workspace_policy_history_version_check CHECK ((version >= 1))
);

ALTER TABLE ONLY prism_studio.workspace_policy_history FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_provisioning
CREATE TABLE prism_studio.workspace_provisioning (
    workspace_id text NOT NULL,
    target text NOT NULL,
    state text DEFAULT 'pending'::text NOT NULL,
    wanted_version integer DEFAULT 1 NOT NULL,
    applied_version integer DEFAULT 0 NOT NULL,
    component_version integer,
    attempts integer DEFAULT 0 NOT NULL,
    next_attempt_at timestamp with time zone NOT NULL,
    last_error text,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT workspace_provisioning_applied_version_check CHECK ((applied_version >= 0)),
    CONSTRAINT workspace_provisioning_last_error_check CHECK (((last_error IS NULL) OR (length(last_error) <= 1000))),
    CONSTRAINT workspace_provisioning_state_check CHECK ((state = ANY (ARRAY['pending'::text, 'applied'::text, 'failed'::text]))),
    CONSTRAINT workspace_provisioning_target_check CHECK (((target = ANY (ARRAY['gateway'::text, 'agents'::text, 'agents-approvals'::text, 'workflow'::text])) OR (target ~ '^context:[a-z][a-z0-9-]{0,62}$'::text))),
    CONSTRAINT workspace_provisioning_wanted_version_check CHECK ((wanted_version >= 1))
);

ALTER TABLE ONLY prism_studio.workspace_provisioning FORCE ROW LEVEL SECURITY;

-- TABLE: workspace_retention
CREATE TABLE prism_studio.workspace_retention (
    workspace_id text NOT NULL,
    runs_days integer,
    sessions_days integer,
    transcripts_days integer,
    updated_at timestamp with time zone NOT NULL,
    uploads_days integer,
    draft_history_days integer,
    webhook_calls_days integer,
    versions_days integer,
    CONSTRAINT workspace_retention_draft_history_days_check CHECK (((draft_history_days IS NULL) OR (draft_history_days > 0))),
    CONSTRAINT workspace_retention_runs_days_check CHECK (((runs_days IS NULL) OR (runs_days > 0))),
    CONSTRAINT workspace_retention_sessions_days_check CHECK (((sessions_days IS NULL) OR (sessions_days > 0))),
    CONSTRAINT workspace_retention_transcripts_days_check CHECK (((transcripts_days IS NULL) OR (transcripts_days > 0))),
    CONSTRAINT workspace_retention_uploads_days_check CHECK (((uploads_days IS NULL) OR (uploads_days > 0))),
    CONSTRAINT workspace_retention_versions_days_check CHECK (((versions_days IS NULL) OR (versions_days > 0))),
    CONSTRAINT workspace_retention_webhook_calls_days_check CHECK (((webhook_calls_days IS NULL) OR (webhook_calls_days > 0)))
);

ALTER TABLE ONLY prism_studio.workspace_retention FORCE ROW LEVEL SECURITY;

-- TABLE: workspaces
CREATE TABLE prism_studio.workspaces (
    id text NOT NULL,
    name text NOT NULL,
    state text DEFAULT 'provisioning'::text NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    state_changed_at timestamp with time zone NOT NULL,
    CONSTRAINT workspaces_id_check CHECK (((id ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$'::text) AND ((length(id) >= 3) AND (length(id) <= 40)) AND (id <> ALL (ARRAY['default'::text, '0'::text, 'system'::text, 'admin'::text, 'api'::text, 'public'::text])))),
    CONSTRAINT workspaces_name_check CHECK (((length(name) >= 1) AND (length(name) <= 100))),
    CONSTRAINT workspaces_state_check CHECK ((state = ANY (ARRAY['provisioning'::text, 'active'::text, 'suspended'::text, 'deleting'::text])))
);

ALTER TABLE ONLY prism_studio.workspaces FORCE ROW LEVEL SECURITY;

-- DEFAULT: audit_outbox id
ALTER TABLE ONLY prism_studio.audit_outbox ALTER COLUMN id SET DEFAULT nextval('prism_studio.audit_outbox_id_seq'::regclass);

-- DEFAULT: host_data_protection_keys id
ALTER TABLE ONLY prism_studio.host_data_protection_keys ALTER COLUMN id SET DEFAULT nextval('prism_studio.host_data_protection_keys_id_seq'::regclass);

-- CONSTRAINT: api_keys api_keys_pkey
ALTER TABLE ONLY prism_studio.api_keys
    ADD CONSTRAINT api_keys_pkey PRIMARY KEY (id);

-- CONSTRAINT: api_keys api_keys_prefix_key
ALTER TABLE ONLY prism_studio.api_keys
    ADD CONSTRAINT api_keys_prefix_key UNIQUE (prefix);

-- CONSTRAINT: app_live_history app_live_history_pkey
ALTER TABLE ONLY prism_studio.app_live_history
    ADD CONSTRAINT app_live_history_pkey PRIMARY KEY (id);

-- CONSTRAINT: apps apps_pkey
ALTER TABLE ONLY prism_studio.apps
    ADD CONSTRAINT apps_pkey PRIMARY KEY (id);

-- CONSTRAINT: apps apps_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.apps
    ADD CONSTRAINT apps_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: attachments attachments_pkey
ALTER TABLE ONLY prism_studio.attachments
    ADD CONSTRAINT attachments_pkey PRIMARY KEY (id);

-- CONSTRAINT: audit_exports audit_exports_pkey
ALTER TABLE ONLY prism_studio.audit_exports
    ADD CONSTRAINT audit_exports_pkey PRIMARY KEY (id);

-- CONSTRAINT: audit_outbox audit_outbox_pkey
ALTER TABLE ONLY prism_studio.audit_outbox
    ADD CONSTRAINT audit_outbox_pkey PRIMARY KEY (id);

-- CONSTRAINT: blobs blobs_pkey
ALTER TABLE ONLY prism_studio.blobs
    ADD CONSTRAINT blobs_pkey PRIMARY KEY (workspace_id, hash);

-- CONSTRAINT: channel_conversations channel_conversations_channel_id_conversation_key_key
ALTER TABLE ONLY prism_studio.channel_conversations
    ADD CONSTRAINT channel_conversations_channel_id_conversation_key_key UNIQUE (channel_id, conversation_key);

-- CONSTRAINT: channel_conversations channel_conversations_pkey
ALTER TABLE ONLY prism_studio.channel_conversations
    ADD CONSTRAINT channel_conversations_pkey PRIMARY KEY (id);

-- CONSTRAINT: channels channels_pkey
ALTER TABLE ONLY prism_studio.channels
    ADD CONSTRAINT channels_pkey PRIMARY KEY (id);

-- CONSTRAINT: channels channels_workspace_id_name_key
ALTER TABLE ONLY prism_studio.channels
    ADD CONSTRAINT channels_workspace_id_name_key UNIQUE (workspace_id, name);

-- CONSTRAINT: content_keys content_keys_pkey
ALTER TABLE ONLY prism_studio.content_keys
    ADD CONSTRAINT content_keys_pkey PRIMARY KEY (workspace_id, purpose, key_id);

-- CONSTRAINT: context_bindings context_bindings_pkey
ALTER TABLE ONLY prism_studio.context_bindings
    ADD CONSTRAINT context_bindings_pkey PRIMARY KEY (workspace_id, slug);

-- CONSTRAINT: design_versions design_versions_design_id_number_key
ALTER TABLE ONLY prism_studio.design_versions
    ADD CONSTRAINT design_versions_design_id_number_key UNIQUE (design_id, number);

-- CONSTRAINT: design_versions design_versions_pkey
ALTER TABLE ONLY prism_studio.design_versions
    ADD CONSTRAINT design_versions_pkey PRIMARY KEY (id);

-- CONSTRAINT: designs designs_pkey
ALTER TABLE ONLY prism_studio.designs
    ADD CONSTRAINT designs_pkey PRIMARY KEY (id);

-- CONSTRAINT: draft_history draft_history_pkey
ALTER TABLE ONLY prism_studio.draft_history
    ADD CONSTRAINT draft_history_pkey PRIMARY KEY (design_id, revision);

-- CONSTRAINT: drafts drafts_pkey
ALTER TABLE ONLY prism_studio.drafts
    ADD CONSTRAINT drafts_pkey PRIMARY KEY (design_id);

-- CONSTRAINT: embed_tokens embed_tokens_pkey
ALTER TABLE ONLY prism_studio.embed_tokens
    ADD CONSTRAINT embed_tokens_pkey PRIMARY KEY (id);

-- CONSTRAINT: embed_tokens embed_tokens_prefix_key
ALTER TABLE ONLY prism_studio.embed_tokens
    ADD CONSTRAINT embed_tokens_prefix_key UNIQUE (prefix);

-- CONSTRAINT: evaluation_cases evaluation_cases_pkey
ALTER TABLE ONLY prism_studio.evaluation_cases
    ADD CONSTRAINT evaluation_cases_pkey PRIMARY KEY (id);

-- CONSTRAINT: evaluation_cases evaluation_cases_set_id_key_key
ALTER TABLE ONLY prism_studio.evaluation_cases
    ADD CONSTRAINT evaluation_cases_set_id_key_key UNIQUE (set_id, key);

-- CONSTRAINT: evaluation_results evaluation_results_pkey
ALTER TABLE ONLY prism_studio.evaluation_results
    ADD CONSTRAINT evaluation_results_pkey PRIMARY KEY (run_id, case_id);

-- CONSTRAINT: evaluation_runs evaluation_runs_pkey
ALTER TABLE ONLY prism_studio.evaluation_runs
    ADD CONSTRAINT evaluation_runs_pkey PRIMARY KEY (id);

-- CONSTRAINT: evaluation_sets evaluation_sets_pkey
ALTER TABLE ONLY prism_studio.evaluation_sets
    ADD CONSTRAINT evaluation_sets_pkey PRIMARY KEY (id);

-- CONSTRAINT: evaluation_sets evaluation_sets_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.evaluation_sets
    ADD CONSTRAINT evaluation_sets_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: group_members group_members_pkey
ALTER TABLE ONLY prism_studio.group_members
    ADD CONSTRAINT group_members_pkey PRIMARY KEY (group_id, user_id);

-- CONSTRAINT: group_workspace_roles group_workspace_roles_pkey
ALTER TABLE ONLY prism_studio.group_workspace_roles
    ADD CONSTRAINT group_workspace_roles_pkey PRIMARY KEY (group_id, workspace_id);

-- CONSTRAINT: groups groups_pkey
ALTER TABLE ONLY prism_studio.groups
    ADD CONSTRAINT groups_pkey PRIMARY KEY (id);

-- CONSTRAINT: guardrail_choices guardrail_choices_pkey
ALTER TABLE ONLY prism_studio.guardrail_choices
    ADD CONSTRAINT guardrail_choices_pkey PRIMARY KEY (id);

-- CONSTRAINT: guardrail_choices guardrail_choices_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.guardrail_choices
    ADD CONSTRAINT guardrail_choices_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: host_data_protection_keys host_data_protection_keys_pkey
ALTER TABLE ONLY prism_studio.host_data_protection_keys
    ADD CONSTRAINT host_data_protection_keys_pkey PRIMARY KEY (id);

-- CONSTRAINT: idempotency_records idempotency_records_pkey
ALTER TABLE ONLY prism_studio.idempotency_records
    ADD CONSTRAINT idempotency_records_pkey PRIMARY KEY (workspace_id, scope, key);

-- CONSTRAINT: inbox_messages inbox_messages_pkey
ALTER TABLE ONLY prism_studio.inbox_messages
    ADD CONSTRAINT inbox_messages_pkey PRIMARY KEY (consumer, message_id);

-- CONSTRAINT: invitations invitations_pkey
ALTER TABLE ONLY prism_studio.invitations
    ADD CONSTRAINT invitations_pkey PRIMARY KEY (id);

-- CONSTRAINT: jobs jobs_pkey
ALTER TABLE ONLY prism_studio.jobs
    ADD CONSTRAINT jobs_pkey PRIMARY KEY (id);

-- CONSTRAINT: leases leases_pkey
ALTER TABLE ONLY prism_studio.leases
    ADD CONSTRAINT leases_pkey PRIMARY KEY (name);

-- CONSTRAINT: mcp_servers mcp_servers_pkey
ALTER TABLE ONLY prism_studio.mcp_servers
    ADD CONSTRAINT mcp_servers_pkey PRIMARY KEY (id);

-- CONSTRAINT: mcp_servers mcp_servers_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.mcp_servers
    ADD CONSTRAINT mcp_servers_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: messages messages_pkey
ALTER TABLE ONLY prism_studio.messages
    ADD CONSTRAINT messages_pkey PRIMARY KEY (id, created_at);

-- CONSTRAINT: notification_settings notification_settings_pkey
ALTER TABLE ONLY prism_studio.notification_settings
    ADD CONSTRAINT notification_settings_pkey PRIMARY KEY (workspace_id, user_id);

-- CONSTRAINT: notifications notifications_pkey
ALTER TABLE ONLY prism_studio.notifications
    ADD CONSTRAINT notifications_pkey PRIMARY KEY (id);

-- CONSTRAINT: notifications notifications_workspace_id_user_id_item_id_key
ALTER TABLE ONLY prism_studio.notifications
    ADD CONSTRAINT notifications_workspace_id_user_id_item_id_key UNIQUE (workspace_id, user_id, item_id);

-- CONSTRAINT: outbox_messages outbox_messages_pkey
ALTER TABLE ONLY prism_studio.outbox_messages
    ADD CONSTRAINT outbox_messages_pkey PRIMARY KEY (id);

-- CONSTRAINT: pending_changes pending_changes_pkey
ALTER TABLE ONLY prism_studio.pending_changes
    ADD CONSTRAINT pending_changes_pkey PRIMARY KEY (id);

-- CONSTRAINT: privacy_requests privacy_requests_pkey
ALTER TABLE ONLY prism_studio.privacy_requests
    ADD CONSTRAINT privacy_requests_pkey PRIMARY KEY (id);

-- CONSTRAINT: prompt_versions prompt_versions_pkey
ALTER TABLE ONLY prism_studio.prompt_versions
    ADD CONSTRAINT prompt_versions_pkey PRIMARY KEY (prompt_id, number);

-- CONSTRAINT: prompts prompts_pkey
ALTER TABLE ONLY prism_studio.prompts
    ADD CONSTRAINT prompts_pkey PRIMARY KEY (id);

-- CONSTRAINT: prompts prompts_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.prompts
    ADD CONSTRAINT prompts_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: published_artefacts published_artefacts_pkey
ALTER TABLE ONLY prism_studio.published_artefacts
    ADD CONSTRAINT published_artefacts_pkey PRIMARY KEY (workspace_id, kind, name, version);

-- CONSTRAINT: rate_counters rate_counters_pkey
ALTER TABLE ONLY prism_studio.rate_counters
    ADD CONSTRAINT rate_counters_pkey PRIMARY KEY (key, window_start);

-- CONSTRAINT: releases releases_pkey
ALTER TABLE ONLY prism_studio.releases
    ADD CONSTRAINT releases_pkey PRIMARY KEY (id);

-- CONSTRAINT: releases releases_solution_id_number_key
ALTER TABLE ONLY prism_studio.releases
    ADD CONSTRAINT releases_solution_id_number_key UNIQUE (solution_id, number);

-- CONSTRAINT: resource_grants resource_grants_pkey
ALTER TABLE ONLY prism_studio.resource_grants
    ADD CONSTRAINT resource_grants_pkey PRIMARY KEY (id);

-- CONSTRAINT: resource_grants resource_grants_workspace_id_resource_kind_resource_id_prin_key
ALTER TABLE ONLY prism_studio.resource_grants
    ADD CONSTRAINT resource_grants_workspace_id_resource_kind_resource_id_prin_key UNIQUE (workspace_id, resource_kind, resource_id, principal_kind, principal_id);

-- CONSTRAINT: run_children run_children_pkey
ALTER TABLE ONLY prism_studio.run_children
    ADD CONSTRAINT run_children_pkey PRIMARY KEY (workspace_id, child_run_id);

-- CONSTRAINT: run_effects run_effects_pkey
ALTER TABLE ONLY prism_studio.run_effects
    ADD CONSTRAINT run_effects_pkey PRIMARY KEY (workspace_id, run_id, key);

-- CONSTRAINT: run_links run_links_pkey
ALTER TABLE ONLY prism_studio.run_links
    ADD CONSTRAINT run_links_pkey PRIMARY KEY (run_id, started_at);

-- CONSTRAINT: run_passages run_passages_pkey
ALTER TABLE ONLY prism_studio.run_passages
    ADD CONSTRAINT run_passages_pkey PRIMARY KEY (workspace_id, run_id, number);

-- CONSTRAINT: run_watch run_watch_pkey
ALTER TABLE ONLY prism_studio.run_watch
    ADD CONSTRAINT run_watch_pkey PRIMARY KEY (workspace_id, run_id);

-- CONSTRAINT: runtime_timers runtime_timers_pkey
ALTER TABLE ONLY prism_studio.runtime_timers
    ADD CONSTRAINT runtime_timers_pkey PRIMARY KEY (id);

-- CONSTRAINT: runtime_timers runtime_timers_workspace_id_instance_id_node_id_step_key
ALTER TABLE ONLY prism_studio.runtime_timers
    ADD CONSTRAINT runtime_timers_workspace_id_instance_id_node_id_step_key UNIQUE (workspace_id, instance_id, node_id, step);

-- CONSTRAINT: sandbox_profiles sandbox_profiles_pkey
ALTER TABLE ONLY prism_studio.sandbox_profiles
    ADD CONSTRAINT sandbox_profiles_pkey PRIMARY KEY (id);

-- CONSTRAINT: sandbox_profiles sandbox_profiles_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.sandbox_profiles
    ADD CONSTRAINT sandbox_profiles_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: schedules schedules_pkey
ALTER TABLE ONLY prism_studio.schedules
    ADD CONSTRAINT schedules_pkey PRIMARY KEY (id);

-- CONSTRAINT: scim_tokens scim_tokens_pkey
ALTER TABLE ONLY prism_studio.scim_tokens
    ADD CONSTRAINT scim_tokens_pkey PRIMARY KEY (id);

-- CONSTRAINT: scim_users scim_users_pkey
ALTER TABLE ONLY prism_studio.scim_users
    ADD CONSTRAINT scim_users_pkey PRIMARY KEY (user_id);

-- CONSTRAINT: secret_values secret_values_pkey
ALTER TABLE ONLY prism_studio.secret_values
    ADD CONSTRAINT secret_values_pkey PRIMARY KEY (workspace_id, name);

-- CONSTRAINT: secrets secrets_pkey
ALTER TABLE ONLY prism_studio.secrets
    ADD CONSTRAINT secrets_pkey PRIMARY KEY (workspace_id, name);

-- CONSTRAINT: sessions sessions_pkey
ALTER TABLE ONLY prism_studio.sessions
    ADD CONSTRAINT sessions_pkey PRIMARY KEY (id);

-- CONSTRAINT: settings settings_pkey
ALTER TABLE ONLY prism_studio.settings
    ADD CONSTRAINT settings_pkey PRIMARY KEY (key);

-- CONSTRAINT: signing_keys signing_keys_pkey
ALTER TABLE ONLY prism_studio.signing_keys
    ADD CONSTRAINT signing_keys_pkey PRIMARY KEY (kid);

-- CONSTRAINT: skill_files skill_files_pkey
ALTER TABLE ONLY prism_studio.skill_files
    ADD CONSTRAINT skill_files_pkey PRIMARY KEY (skill_id, version, path);

-- CONSTRAINT: skill_versions skill_versions_pkey
ALTER TABLE ONLY prism_studio.skill_versions
    ADD CONSTRAINT skill_versions_pkey PRIMARY KEY (skill_id, version);

-- CONSTRAINT: skill_versions skill_versions_skill_id_number_key
ALTER TABLE ONLY prism_studio.skill_versions
    ADD CONSTRAINT skill_versions_skill_id_number_key UNIQUE (skill_id, number);

-- CONSTRAINT: skills skills_pkey
ALTER TABLE ONLY prism_studio.skills
    ADD CONSTRAINT skills_pkey PRIMARY KEY (id);

-- CONSTRAINT: skills skills_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.skills
    ADD CONSTRAINT skills_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: solution_templates solution_templates_pkey
ALTER TABLE ONLY prism_studio.solution_templates
    ADD CONSTRAINT solution_templates_pkey PRIMARY KEY (id);

-- CONSTRAINT: solutions solutions_pkey
ALTER TABLE ONLY prism_studio.solutions
    ADD CONSTRAINT solutions_pkey PRIMARY KEY (id);

-- CONSTRAINT: tool_credentials tool_credentials_pkey
ALTER TABLE ONLY prism_studio.tool_credentials
    ADD CONSTRAINT tool_credentials_pkey PRIMARY KEY (workspace_id, name);

-- CONSTRAINT: tools tools_pkey
ALTER TABLE ONLY prism_studio.tools
    ADD CONSTRAINT tools_pkey PRIMARY KEY (id);

-- CONSTRAINT: tools tools_workspace_id_slug_key
ALTER TABLE ONLY prism_studio.tools
    ADD CONSTRAINT tools_workspace_id_slug_key UNIQUE (workspace_id, slug);

-- CONSTRAINT: user_logins user_logins_pkey
ALTER TABLE ONLY prism_studio.user_logins
    ADD CONSTRAINT user_logins_pkey PRIMARY KEY (id);

-- CONSTRAINT: user_passkeys user_passkeys_pkey
ALTER TABLE ONLY prism_studio.user_passkeys
    ADD CONSTRAINT user_passkeys_pkey PRIMARY KEY (id);

-- CONSTRAINT: user_sessions user_sessions_pkey
ALTER TABLE ONLY prism_studio.user_sessions
    ADD CONSTRAINT user_sessions_pkey PRIMARY KEY (id);

-- CONSTRAINT: user_tokens user_tokens_pkey
ALTER TABLE ONLY prism_studio.user_tokens
    ADD CONSTRAINT user_tokens_pkey PRIMARY KEY (id);

-- CONSTRAINT: users users_pkey
ALTER TABLE ONLY prism_studio.users
    ADD CONSTRAINT users_pkey PRIMARY KEY (id);

-- CONSTRAINT: webhook_calls webhook_calls_app_id_signature_hash_key
ALTER TABLE ONLY prism_studio.webhook_calls
    ADD CONSTRAINT webhook_calls_app_id_signature_hash_key UNIQUE (app_id, signature_hash);

-- CONSTRAINT: webhook_calls webhook_calls_pkey
ALTER TABLE ONLY prism_studio.webhook_calls
    ADD CONSTRAINT webhook_calls_pkey PRIMARY KEY (id);

-- CONSTRAINT: webhook_deliveries webhook_deliveries_pkey
ALTER TABLE ONLY prism_studio.webhook_deliveries
    ADD CONSTRAINT webhook_deliveries_pkey PRIMARY KEY (id);

-- CONSTRAINT: webhook_deliveries webhook_deliveries_subscription_id_event_id_key
ALTER TABLE ONLY prism_studio.webhook_deliveries
    ADD CONSTRAINT webhook_deliveries_subscription_id_event_id_key UNIQUE (subscription_id, event_id);

-- CONSTRAINT: webhook_subscriptions webhook_subscriptions_pkey
ALTER TABLE ONLY prism_studio.webhook_subscriptions
    ADD CONSTRAINT webhook_subscriptions_pkey PRIMARY KEY (id);

-- CONSTRAINT: webhooks webhooks_pkey
ALTER TABLE ONLY prism_studio.webhooks
    ADD CONSTRAINT webhooks_pkey PRIMARY KEY (app_id);

-- CONSTRAINT: webhooks webhooks_token_prefix_key
ALTER TABLE ONLY prism_studio.webhooks
    ADD CONSTRAINT webhooks_token_prefix_key UNIQUE (token_prefix);

-- CONSTRAINT: workspace_groups workspace_groups_pkey
ALTER TABLE ONLY prism_studio.workspace_groups
    ADD CONSTRAINT workspace_groups_pkey PRIMARY KEY (workspace_id, group_id);

-- CONSTRAINT: workspace_members workspace_members_pkey
ALTER TABLE ONLY prism_studio.workspace_members
    ADD CONSTRAINT workspace_members_pkey PRIMARY KEY (workspace_id, user_id);

-- CONSTRAINT: workspace_operations workspace_operations_pkey
ALTER TABLE ONLY prism_studio.workspace_operations
    ADD CONSTRAINT workspace_operations_pkey PRIMARY KEY (id);

-- CONSTRAINT: workspace_policies workspace_policies_pkey
ALTER TABLE ONLY prism_studio.workspace_policies
    ADD CONSTRAINT workspace_policies_pkey PRIMARY KEY (workspace_id);

-- CONSTRAINT: workspace_policy_history workspace_policy_history_pkey
ALTER TABLE ONLY prism_studio.workspace_policy_history
    ADD CONSTRAINT workspace_policy_history_pkey PRIMARY KEY (workspace_id, version);

-- CONSTRAINT: workspace_provisioning workspace_provisioning_pkey
ALTER TABLE ONLY prism_studio.workspace_provisioning
    ADD CONSTRAINT workspace_provisioning_pkey PRIMARY KEY (workspace_id, target);

-- CONSTRAINT: workspace_retention workspace_retention_pkey
ALTER TABLE ONLY prism_studio.workspace_retention
    ADD CONSTRAINT workspace_retention_pkey PRIMARY KEY (workspace_id);

-- CONSTRAINT: workspaces workspaces_pkey
ALTER TABLE ONLY prism_studio.workspaces
    ADD CONSTRAINT workspaces_pkey PRIMARY KEY (id);

-- INDEX: ix_artefacts_expiry
CREATE INDEX ix_artefacts_expiry ON prism_studio.published_artefacts USING btree (test_expires_at) WHERE (test_expires_at IS NOT NULL);

-- INDEX: ix_artefacts_version
CREATE INDEX ix_artefacts_version ON prism_studio.published_artefacts USING btree (design_version_id);

-- INDEX: ix_attachments_session
CREATE INDEX ix_attachments_session ON prism_studio.attachments USING btree (workspace_id, session_id) WHERE (session_id IS NOT NULL);

-- INDEX: ix_attachments_unbound
CREATE INDEX ix_attachments_unbound ON prism_studio.attachments USING btree (workspace_id, created_at) WHERE (session_id IS NULL);

-- INDEX: ix_audit_exports_expiry
CREATE INDEX ix_audit_exports_expiry ON prism_studio.audit_exports USING btree (expires_at);

-- INDEX: ix_audit_exports_workspace
CREATE INDEX ix_audit_exports_workspace ON prism_studio.audit_exports USING btree (workspace_id, created_at DESC);

-- INDEX: ix_audit_outbox_pending
CREATE INDEX ix_audit_outbox_pending ON prism_studio.audit_outbox USING btree (id) WHERE (delivered_at IS NULL);

-- INDEX: ix_channels_app
CREATE INDEX ix_channels_app ON prism_studio.channels USING btree (workspace_id, app_id);

-- INDEX: ix_channels_enabled
CREATE INDEX ix_channels_enabled ON prism_studio.channels USING btree (platform) WHERE enabled;

-- INDEX: ix_designs_solution
CREATE INDEX ix_designs_solution ON prism_studio.designs USING btree (workspace_id, solution_id) WHERE (deleted_at IS NULL);

-- INDEX: ix_draft_history_age
CREATE INDEX ix_draft_history_age ON prism_studio.draft_history USING btree (saved_at);

-- INDEX: ix_evalcases_set
CREATE INDEX ix_evalcases_set ON prism_studio.evaluation_cases USING btree (set_id, ordinal);

-- INDEX: ix_evalruns_gate
CREATE INDEX ix_evalruns_gate ON prism_studio.evaluation_runs USING btree (set_id, version, finished_at DESC) WHERE (state = ANY (ARRAY['passed'::text, 'failed'::text]));

-- INDEX: ix_evalruns_set
CREATE INDEX ix_evalruns_set ON prism_studio.evaluation_runs USING btree (workspace_id, set_id, started_at DESC);

-- INDEX: ix_evalsets_design
CREATE INDEX ix_evalsets_design ON prism_studio.evaluation_sets USING btree (workspace_id, design_id);

-- INDEX: ix_group_members_user
CREATE INDEX ix_group_members_user ON prism_studio.group_members USING btree (user_id);

-- INDEX: ix_group_roles_workspace
CREATE INDEX ix_group_roles_workspace ON prism_studio.group_workspace_roles USING btree (workspace_id);

-- INDEX: ix_groups_display_name
CREATE INDEX ix_groups_display_name ON prism_studio.groups USING btree (display_name);

-- INDEX: ix_groups_external
CREATE INDEX ix_groups_external ON prism_studio.groups USING btree (external_id);

-- INDEX: ix_jobs_leased
CREATE INDEX ix_jobs_leased ON prism_studio.jobs USING btree (queue, lease_until) WHERE (state = 'leased'::text);

-- INDEX: ix_jobs_ready
CREATE INDEX ix_jobs_ready ON prism_studio.jobs USING btree (queue, available_at) WHERE (state = 'ready'::text);

-- INDEX: ix_live_history_app
CREATE INDEX ix_live_history_app ON prism_studio.app_live_history USING btree (workspace_id, app_id, requested_at DESC);

-- INDEX: ix_live_pending
CREATE INDEX ix_live_pending ON prism_studio.app_live_history USING btree (workspace_id) WHERE (state = 'pending'::text);

-- INDEX: ix_members_user
CREATE INDEX ix_members_user ON prism_studio.workspace_members USING btree (user_id);

-- INDEX: ix_messages_session
CREATE INDEX ix_messages_session ON ONLY prism_studio.messages USING btree (session_id, ordinal);

-- INDEX: ix_notifications_person
CREATE INDEX ix_notifications_person ON prism_studio.notifications USING btree (workspace_id, user_id, created_at DESC);

-- INDEX: ix_notifications_run
CREATE INDEX ix_notifications_run ON prism_studio.notifications USING btree (workspace_id, run_id) WHERE (done_at IS NULL);

-- INDEX: ix_operations_workspace
CREATE INDEX ix_operations_workspace ON prism_studio.workspace_operations USING btree (workspace_id, created_at DESC);

-- INDEX: ix_outbox_pending
CREATE INDEX ix_outbox_pending ON prism_studio.outbox_messages USING btree (available_at) WHERE (delivered_at IS NULL);

-- INDEX: ix_pending_open
CREATE INDEX ix_pending_open ON prism_studio.pending_changes USING btree (workspace_id, requested_at) WHERE (decision IS NULL);

-- INDEX: ix_privacy_requests_workspace
CREATE INDEX ix_privacy_requests_workspace ON prism_studio.privacy_requests USING btree (workspace_id, created_at DESC);

-- INDEX: ix_provisioning_due
CREATE INDEX ix_provisioning_due ON prism_studio.workspace_provisioning USING btree (next_attempt_at) WHERE (state <> 'applied'::text);

-- INDEX: ix_rate_counters_window
CREATE INDEX ix_rate_counters_window ON prism_studio.rate_counters USING btree (window_start);

-- INDEX: ix_resource_grants_principal
CREATE INDEX ix_resource_grants_principal ON prism_studio.resource_grants USING btree (workspace_id, principal_kind, principal_id);

-- INDEX: ix_run_children_run
CREATE INDEX ix_run_children_run ON prism_studio.run_children USING btree (workspace_id, run_id);

-- INDEX: ix_run_watch_left
CREATE INDEX ix_run_watch_left ON prism_studio.run_watch USING btree (left_at) WHERE (left_at IS NOT NULL);

-- INDEX: ix_runs_app
CREATE INDEX ix_runs_app ON ONLY prism_studio.run_links USING btree (workspace_id, app_id, started_at DESC);

-- INDEX: ix_runs_cost
CREATE INDEX ix_runs_cost ON ONLY prism_studio.run_links USING btree (workspace_id, cost) WHERE (cost IS NOT NULL);

-- INDEX: ix_runs_design
CREATE INDEX ix_runs_design ON ONLY prism_studio.run_links USING btree (workspace_id, design_id, started_at DESC);

-- INDEX: ix_runs_open
CREATE INDEX ix_runs_open ON ONLY prism_studio.run_links USING btree (workspace_id, started_at) WHERE (final_status IS NULL);

-- INDEX: ix_runs_recent
CREATE INDEX ix_runs_recent ON ONLY prism_studio.run_links USING btree (workspace_id, started_at DESC, run_id DESC);

-- INDEX: ix_runs_starter
CREATE INDEX ix_runs_starter ON ONLY prism_studio.run_links USING btree (workspace_id, started_by, started_at DESC);

-- INDEX: ix_runs_status
CREATE INDEX ix_runs_status ON ONLY prism_studio.run_links USING btree (workspace_id, final_status, started_at DESC);

-- INDEX: ix_runs_version
CREATE INDEX ix_runs_version ON ONLY prism_studio.run_links USING btree (workspace_id, design_version_id, started_at DESC) WHERE (design_version_id IS NOT NULL);

-- INDEX: ix_schedules_app
CREATE INDEX ix_schedules_app ON prism_studio.schedules USING btree (workspace_id, app_id, created_at);

-- INDEX: ix_schedules_due
CREATE INDEX ix_schedules_due ON prism_studio.schedules USING btree (next_due_at) WHERE enabled;

-- INDEX: ix_schedules_last_run
CREATE INDEX ix_schedules_last_run ON prism_studio.schedules USING btree (workspace_id, last_run_id) WHERE (last_run_id IS NOT NULL);

-- INDEX: ix_scim_users_external
CREATE INDEX ix_scim_users_external ON prism_studio.scim_users USING btree (external_id);

-- INDEX: ix_sessions_retention
CREATE INDEX ix_sessions_retention ON prism_studio.sessions USING btree (workspace_id, last_activity_at);

-- INDEX: ix_sessions_user
CREATE INDEX ix_sessions_user ON prism_studio.sessions USING btree (workspace_id, app_id, user_id, last_activity_at DESC);

-- INDEX: ix_timers_due
CREATE INDEX ix_timers_due ON prism_studio.runtime_timers USING btree (due_at) WHERE (fired_at IS NULL);

-- INDEX: ix_user_logins_user
CREATE INDEX ix_user_logins_user ON prism_studio.user_logins USING btree (user_id);

-- INDEX: ix_user_passkeys_user
CREATE INDEX ix_user_passkeys_user ON prism_studio.user_passkeys USING btree (user_id);

-- INDEX: ix_user_sessions_expiry
CREATE INDEX ix_user_sessions_expiry ON prism_studio.user_sessions USING btree (absolute_expires_at);

-- INDEX: ix_user_sessions_user
CREATE INDEX ix_user_sessions_user ON prism_studio.user_sessions USING btree (user_id);

-- INDEX: ix_user_tokens_user
CREATE INDEX ix_user_tokens_user ON prism_studio.user_tokens USING btree (user_id);

-- INDEX: ix_versions_hash
CREATE INDEX ix_versions_hash ON prism_studio.design_versions USING btree (design_id, document_hash);

-- INDEX: ix_webhook_calls_app
CREATE INDEX ix_webhook_calls_app ON prism_studio.webhook_calls USING btree (workspace_id, app_id, received_at DESC);

-- INDEX: ix_webhook_calls_received
CREATE INDEX ix_webhook_calls_received ON prism_studio.webhook_calls USING btree (received_at);

-- INDEX: ix_webhook_deliveries_due
CREATE INDEX ix_webhook_deliveries_due ON prism_studio.webhook_deliveries USING btree (next_attempt_at) WHERE (state = 'pending'::text);

-- INDEX: ix_webhook_deliveries_subscription
CREATE INDEX ix_webhook_deliveries_subscription ON prism_studio.webhook_deliveries USING btree (workspace_id, subscription_id, created_at DESC);

-- INDEX: ix_webhook_subscriptions_workspace
CREATE INDEX ix_webhook_subscriptions_workspace ON prism_studio.webhook_subscriptions USING btree (workspace_id, created_at);

-- INDEX: ux_content_keys_current
CREATE UNIQUE INDEX ux_content_keys_current ON prism_studio.content_keys USING btree (workspace_id, purpose) WHERE (retired_at IS NULL);

-- INDEX: ux_designs_slug
CREATE UNIQUE INDEX ux_designs_slug ON prism_studio.designs USING btree (solution_id, slug) WHERE (deleted_at IS NULL);

-- INDEX: ux_invitations_pending
CREATE UNIQUE INDEX ux_invitations_pending ON prism_studio.invitations USING btree (workspace_id, email) WHERE ((accepted_at IS NULL) AND (revoked_at IS NULL));

-- INDEX: ux_invitations_token
CREATE UNIQUE INDEX ux_invitations_token ON prism_studio.invitations USING btree (token_hash);

-- INDEX: ux_operations_running
CREATE UNIQUE INDEX ux_operations_running ON prism_studio.workspace_operations USING btree (workspace_id, kind) WHERE (state = 'running'::text);

-- INDEX: ux_scim_tokens_prefix
CREATE UNIQUE INDEX ux_scim_tokens_prefix ON prism_studio.scim_tokens USING btree (prefix);

-- INDEX: ux_solution_templates_slug
CREATE UNIQUE INDEX ux_solution_templates_slug ON prism_studio.solution_templates USING btree (COALESCE(workspace_id, ''::text), slug);

-- INDEX: ux_solutions_slug
CREATE UNIQUE INDEX ux_solutions_slug ON prism_studio.solutions USING btree (workspace_id, slug) WHERE (deleted_at IS NULL);

-- INDEX: ux_user_logins_subject
CREATE UNIQUE INDEX ux_user_logins_subject ON prism_studio.user_logins USING btree (provider, provider_subject);

-- INDEX: ux_user_passkeys_credential
CREATE UNIQUE INDEX ux_user_passkeys_credential ON prism_studio.user_passkeys USING btree (credential_id);

-- INDEX: ux_user_tokens_hash
CREATE UNIQUE INDEX ux_user_tokens_hash ON prism_studio.user_tokens USING btree (token_hash);

-- INDEX: ux_users_email
CREATE UNIQUE INDEX ux_users_email ON prism_studio.users USING btree (email);

-- TRIGGER: design_versions immutable
CREATE TRIGGER immutable BEFORE UPDATE ON prism_studio.design_versions FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_update();

-- TRIGGER: published_artefacts published_artefacts_immutable
CREATE TRIGGER published_artefacts_immutable BEFORE UPDATE ON prism_studio.published_artefacts FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_artefact_change();

-- FK CONSTRAINT: api_keys api_keys_workspace_id_fkey
ALTER TABLE ONLY prism_studio.api_keys
    ADD CONSTRAINT api_keys_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: app_live_history app_live_history_app_id_fkey
ALTER TABLE ONLY prism_studio.app_live_history
    ADD CONSTRAINT app_live_history_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: attachments attachments_app_id_fkey
ALTER TABLE ONLY prism_studio.attachments
    ADD CONSTRAINT attachments_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: audit_exports audit_exports_workspace_id_fkey
ALTER TABLE ONLY prism_studio.audit_exports
    ADD CONSTRAINT audit_exports_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: channel_conversations channel_conversations_channel_id_fkey
ALTER TABLE ONLY prism_studio.channel_conversations
    ADD CONSTRAINT channel_conversations_channel_id_fkey FOREIGN KEY (channel_id) REFERENCES prism_studio.channels(id) ON DELETE CASCADE;

-- FK CONSTRAINT: channel_conversations channel_conversations_session_id_fkey
ALTER TABLE ONLY prism_studio.channel_conversations
    ADD CONSTRAINT channel_conversations_session_id_fkey FOREIGN KEY (session_id) REFERENCES prism_studio.sessions(id) ON DELETE SET NULL;

-- FK CONSTRAINT: channels channels_app_id_fkey
ALTER TABLE ONLY prism_studio.channels
    ADD CONSTRAINT channels_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: context_bindings context_bindings_workspace_id_fkey
ALTER TABLE ONLY prism_studio.context_bindings
    ADD CONSTRAINT context_bindings_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: design_versions design_versions_design_id_fkey
ALTER TABLE ONLY prism_studio.design_versions
    ADD CONSTRAINT design_versions_design_id_fkey FOREIGN KEY (design_id) REFERENCES prism_studio.designs(id);

-- FK CONSTRAINT: design_versions design_versions_release_id_fkey
ALTER TABLE ONLY prism_studio.design_versions
    ADD CONSTRAINT design_versions_release_id_fkey FOREIGN KEY (release_id) REFERENCES prism_studio.releases(id);

-- FK CONSTRAINT: designs designs_solution_id_fkey
ALTER TABLE ONLY prism_studio.designs
    ADD CONSTRAINT designs_solution_id_fkey FOREIGN KEY (solution_id) REFERENCES prism_studio.solutions(id) ON DELETE CASCADE;

-- FK CONSTRAINT: designs designs_workspace_id_fkey
ALTER TABLE ONLY prism_studio.designs
    ADD CONSTRAINT designs_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: draft_history draft_history_design_id_fkey
ALTER TABLE ONLY prism_studio.draft_history
    ADD CONSTRAINT draft_history_design_id_fkey FOREIGN KEY (design_id) REFERENCES prism_studio.designs(id) ON DELETE CASCADE;

-- FK CONSTRAINT: drafts drafts_design_id_fkey
ALTER TABLE ONLY prism_studio.drafts
    ADD CONSTRAINT drafts_design_id_fkey FOREIGN KEY (design_id) REFERENCES prism_studio.designs(id) ON DELETE CASCADE;

-- FK CONSTRAINT: embed_tokens embed_tokens_app_id_fkey
ALTER TABLE ONLY prism_studio.embed_tokens
    ADD CONSTRAINT embed_tokens_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: embed_tokens embed_tokens_workspace_id_fkey
ALTER TABLE ONLY prism_studio.embed_tokens
    ADD CONSTRAINT embed_tokens_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: evaluation_cases evaluation_cases_set_id_fkey
ALTER TABLE ONLY prism_studio.evaluation_cases
    ADD CONSTRAINT evaluation_cases_set_id_fkey FOREIGN KEY (set_id) REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE;

-- FK CONSTRAINT: evaluation_results evaluation_results_run_id_fkey
ALTER TABLE ONLY prism_studio.evaluation_results
    ADD CONSTRAINT evaluation_results_run_id_fkey FOREIGN KEY (run_id) REFERENCES prism_studio.evaluation_runs(id) ON DELETE CASCADE;

-- FK CONSTRAINT: evaluation_runs evaluation_runs_set_id_fkey
ALTER TABLE ONLY prism_studio.evaluation_runs
    ADD CONSTRAINT evaluation_runs_set_id_fkey FOREIGN KEY (set_id) REFERENCES prism_studio.evaluation_sets(id) ON DELETE CASCADE;

-- FK CONSTRAINT: group_members group_members_group_id_fkey
ALTER TABLE ONLY prism_studio.group_members
    ADD CONSTRAINT group_members_group_id_fkey FOREIGN KEY (group_id) REFERENCES prism_studio.groups(id) ON DELETE CASCADE;

-- FK CONSTRAINT: group_members group_members_user_id_fkey
ALTER TABLE ONLY prism_studio.group_members
    ADD CONSTRAINT group_members_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: group_workspace_roles group_workspace_roles_group_id_fkey
ALTER TABLE ONLY prism_studio.group_workspace_roles
    ADD CONSTRAINT group_workspace_roles_group_id_fkey FOREIGN KEY (group_id) REFERENCES prism_studio.groups(id) ON DELETE CASCADE;

-- FK CONSTRAINT: group_workspace_roles group_workspace_roles_workspace_id_fkey
ALTER TABLE ONLY prism_studio.group_workspace_roles
    ADD CONSTRAINT group_workspace_roles_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: guardrail_choices guardrail_choices_workspace_id_fkey
ALTER TABLE ONLY prism_studio.guardrail_choices
    ADD CONSTRAINT guardrail_choices_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: invitations invitations_workspace_id_fkey
ALTER TABLE ONLY prism_studio.invitations
    ADD CONSTRAINT invitations_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: mcp_servers mcp_servers_workspace_id_fkey
ALTER TABLE ONLY prism_studio.mcp_servers
    ADD CONSTRAINT mcp_servers_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: pending_changes pending_changes_workspace_id_fkey
ALTER TABLE ONLY prism_studio.pending_changes
    ADD CONSTRAINT pending_changes_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: prompt_versions prompt_versions_prompt_id_fkey
ALTER TABLE ONLY prism_studio.prompt_versions
    ADD CONSTRAINT prompt_versions_prompt_id_fkey FOREIGN KEY (prompt_id) REFERENCES prism_studio.prompts(id) ON DELETE CASCADE;

-- FK CONSTRAINT: prompts prompts_workspace_id_fkey
ALTER TABLE ONLY prism_studio.prompts
    ADD CONSTRAINT prompts_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: releases releases_solution_id_fkey
ALTER TABLE ONLY prism_studio.releases
    ADD CONSTRAINT releases_solution_id_fkey FOREIGN KEY (solution_id) REFERENCES prism_studio.solutions(id);

-- FK CONSTRAINT: resource_grants resource_grants_workspace_id_fkey
ALTER TABLE ONLY prism_studio.resource_grants
    ADD CONSTRAINT resource_grants_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: sandbox_profiles sandbox_profiles_workspace_id_fkey
ALTER TABLE ONLY prism_studio.sandbox_profiles
    ADD CONSTRAINT sandbox_profiles_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: schedules schedules_app_id_fkey
ALTER TABLE ONLY prism_studio.schedules
    ADD CONSTRAINT schedules_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: scim_users scim_users_user_id_fkey
ALTER TABLE ONLY prism_studio.scim_users
    ADD CONSTRAINT scim_users_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: secret_values secret_values_workspace_id_name_fkey
ALTER TABLE ONLY prism_studio.secret_values
    ADD CONSTRAINT secret_values_workspace_id_name_fkey FOREIGN KEY (workspace_id, name) REFERENCES prism_studio.secrets(workspace_id, name) ON DELETE CASCADE;

-- FK CONSTRAINT: sessions sessions_app_id_fkey
ALTER TABLE ONLY prism_studio.sessions
    ADD CONSTRAINT sessions_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: skill_files skill_files_skill_id_version_fkey
ALTER TABLE ONLY prism_studio.skill_files
    ADD CONSTRAINT skill_files_skill_id_version_fkey FOREIGN KEY (skill_id, version) REFERENCES prism_studio.skill_versions(skill_id, version) ON DELETE CASCADE;

-- FK CONSTRAINT: skill_versions skill_versions_skill_id_fkey
ALTER TABLE ONLY prism_studio.skill_versions
    ADD CONSTRAINT skill_versions_skill_id_fkey FOREIGN KEY (skill_id) REFERENCES prism_studio.skills(id) ON DELETE CASCADE;

-- FK CONSTRAINT: skills skills_workspace_id_fkey
ALTER TABLE ONLY prism_studio.skills
    ADD CONSTRAINT skills_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: solutions solutions_workspace_id_fkey
ALTER TABLE ONLY prism_studio.solutions
    ADD CONSTRAINT solutions_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: tool_credentials tool_credentials_workspace_id_secret_name_fkey
ALTER TABLE ONLY prism_studio.tool_credentials
    ADD CONSTRAINT tool_credentials_workspace_id_secret_name_fkey FOREIGN KEY (workspace_id, secret_name) REFERENCES prism_studio.secrets(workspace_id, name);

-- FK CONSTRAINT: tools tools_workspace_id_fkey
ALTER TABLE ONLY prism_studio.tools
    ADD CONSTRAINT tools_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: user_logins user_logins_user_id_fkey
ALTER TABLE ONLY prism_studio.user_logins
    ADD CONSTRAINT user_logins_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: user_passkeys user_passkeys_user_id_fkey
ALTER TABLE ONLY prism_studio.user_passkeys
    ADD CONSTRAINT user_passkeys_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: user_sessions user_sessions_user_id_fkey
ALTER TABLE ONLY prism_studio.user_sessions
    ADD CONSTRAINT user_sessions_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: user_tokens user_tokens_user_id_fkey
ALTER TABLE ONLY prism_studio.user_tokens
    ADD CONSTRAINT user_tokens_user_id_fkey FOREIGN KEY (user_id) REFERENCES prism_studio.users(id) ON DELETE CASCADE;

-- FK CONSTRAINT: webhook_deliveries webhook_deliveries_subscription_id_fkey
ALTER TABLE ONLY prism_studio.webhook_deliveries
    ADD CONSTRAINT webhook_deliveries_subscription_id_fkey FOREIGN KEY (subscription_id) REFERENCES prism_studio.webhook_subscriptions(id) ON DELETE CASCADE;

-- FK CONSTRAINT: webhooks webhooks_app_id_fkey
ALTER TABLE ONLY prism_studio.webhooks
    ADD CONSTRAINT webhooks_app_id_fkey FOREIGN KEY (app_id) REFERENCES prism_studio.apps(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_groups workspace_groups_group_id_fkey
ALTER TABLE ONLY prism_studio.workspace_groups
    ADD CONSTRAINT workspace_groups_group_id_fkey FOREIGN KEY (group_id) REFERENCES prism_studio.groups(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_groups workspace_groups_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_groups
    ADD CONSTRAINT workspace_groups_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_members workspace_members_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_members
    ADD CONSTRAINT workspace_members_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_policies workspace_policies_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_policies
    ADD CONSTRAINT workspace_policies_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_policy_history workspace_policy_history_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_policy_history
    ADD CONSTRAINT workspace_policy_history_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_provisioning workspace_provisioning_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_provisioning
    ADD CONSTRAINT workspace_provisioning_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- FK CONSTRAINT: workspace_retention workspace_retention_workspace_id_fkey
ALTER TABLE ONLY prism_studio.workspace_retention
    ADD CONSTRAINT workspace_retention_workspace_id_fkey FOREIGN KEY (workspace_id) REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE;

-- ROW SECURITY: api_keys
ALTER TABLE prism_studio.api_keys ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: app_live_history
ALTER TABLE prism_studio.app_live_history ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: apps
ALTER TABLE prism_studio.apps ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: attachments
ALTER TABLE prism_studio.attachments ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: audit_exports
ALTER TABLE prism_studio.audit_exports ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: audit_outbox
ALTER TABLE prism_studio.audit_outbox ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: blobs
ALTER TABLE prism_studio.blobs ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: channel_conversations
ALTER TABLE prism_studio.channel_conversations ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: channels
ALTER TABLE prism_studio.channels ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: content_keys
ALTER TABLE prism_studio.content_keys ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: context_bindings
ALTER TABLE prism_studio.context_bindings ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: design_versions
ALTER TABLE prism_studio.design_versions ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: designs
ALTER TABLE prism_studio.designs ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: draft_history
ALTER TABLE prism_studio.draft_history ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: drafts
ALTER TABLE prism_studio.drafts ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: embed_tokens
ALTER TABLE prism_studio.embed_tokens ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: evaluation_cases
ALTER TABLE prism_studio.evaluation_cases ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: evaluation_results
ALTER TABLE prism_studio.evaluation_results ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: evaluation_runs
ALTER TABLE prism_studio.evaluation_runs ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: evaluation_sets
ALTER TABLE prism_studio.evaluation_sets ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: group_workspace_roles
ALTER TABLE prism_studio.group_workspace_roles ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: guardrail_choices
ALTER TABLE prism_studio.guardrail_choices ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: idempotency_records
ALTER TABLE prism_studio.idempotency_records ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: inbox_messages
ALTER TABLE prism_studio.inbox_messages ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: invitations
ALTER TABLE prism_studio.invitations ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: jobs
ALTER TABLE prism_studio.jobs ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: mcp_servers
ALTER TABLE prism_studio.mcp_servers ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: messages
ALTER TABLE prism_studio.messages ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: notification_settings
ALTER TABLE prism_studio.notification_settings ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: notifications
ALTER TABLE prism_studio.notifications ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: outbox_messages
ALTER TABLE prism_studio.outbox_messages ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: pending_changes
ALTER TABLE prism_studio.pending_changes ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: privacy_requests
ALTER TABLE prism_studio.privacy_requests ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: prompt_versions
ALTER TABLE prism_studio.prompt_versions ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: prompts
ALTER TABLE prism_studio.prompts ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: published_artefacts
ALTER TABLE prism_studio.published_artefacts ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: releases
ALTER TABLE prism_studio.releases ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: resource_grants
ALTER TABLE prism_studio.resource_grants ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: run_children
ALTER TABLE prism_studio.run_children ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: run_effects
ALTER TABLE prism_studio.run_effects ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: run_links
ALTER TABLE prism_studio.run_links ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: run_passages
ALTER TABLE prism_studio.run_passages ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: run_watch
ALTER TABLE prism_studio.run_watch ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: runtime_timers
ALTER TABLE prism_studio.runtime_timers ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: sandbox_profiles
ALTER TABLE prism_studio.sandbox_profiles ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: schedules
ALTER TABLE prism_studio.schedules ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: secret_values
ALTER TABLE prism_studio.secret_values ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: secrets
ALTER TABLE prism_studio.secrets ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: sessions
ALTER TABLE prism_studio.sessions ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: skill_files
ALTER TABLE prism_studio.skill_files ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: skill_versions
ALTER TABLE prism_studio.skill_versions ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: skills
ALTER TABLE prism_studio.skills ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: solution_templates
ALTER TABLE prism_studio.solution_templates ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: solutions
ALTER TABLE prism_studio.solutions ENABLE ROW LEVEL SECURITY;

-- POLICY: solution_templates templates_visible
CREATE POLICY templates_visible ON prism_studio.solution_templates USING (((workspace_id IS NULL) OR (workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: api_keys tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.api_keys USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: app_live_history tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.app_live_history USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: apps tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.apps USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: attachments tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.attachments USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: audit_exports tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.audit_exports USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: audit_outbox tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.audit_outbox USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: blobs tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.blobs USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: channel_conversations tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.channel_conversations USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: channels tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.channels USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: content_keys tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.content_keys USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: context_bindings tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.context_bindings USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: design_versions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.design_versions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: designs tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.designs USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: draft_history tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.draft_history USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: drafts tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.drafts USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: embed_tokens tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.embed_tokens USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: evaluation_cases tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.evaluation_cases USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: evaluation_results tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.evaluation_results USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: evaluation_runs tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.evaluation_runs USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: evaluation_sets tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.evaluation_sets USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: group_workspace_roles tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.group_workspace_roles USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: guardrail_choices tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.guardrail_choices USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: idempotency_records tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.idempotency_records USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: inbox_messages tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.inbox_messages USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: invitations tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.invitations USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: jobs tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.jobs USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: mcp_servers tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.mcp_servers USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: messages tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.messages USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: notification_settings tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.notification_settings USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: notifications tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.notifications USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: outbox_messages tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.outbox_messages USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: pending_changes tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.pending_changes USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: privacy_requests tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.privacy_requests USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: prompt_versions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.prompt_versions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: prompts tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.prompts USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: published_artefacts tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.published_artefacts USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: releases tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.releases USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: resource_grants tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.resource_grants USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: run_children tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.run_children USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: run_effects tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.run_effects USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: run_links tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.run_links USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: run_passages tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.run_passages USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: run_watch tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.run_watch USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: runtime_timers tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.runtime_timers USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: sandbox_profiles tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.sandbox_profiles USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: schedules tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.schedules USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: secret_values tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.secret_values USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: secrets tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.secrets USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: sessions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.sessions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: skill_files tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.skill_files USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: skill_versions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.skill_versions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: skills tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.skills USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: solutions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.solutions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: tool_credentials tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.tool_credentials USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: tools tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.tools USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: webhook_calls tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.webhook_calls USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: webhook_deliveries tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.webhook_deliveries USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: webhook_subscriptions tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.webhook_subscriptions USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: webhooks tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.webhooks USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_groups tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_groups USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_members tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_members USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_operations tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_operations USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_policies tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_policies USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_policy_history tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_policy_history USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_provisioning tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_provisioning USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspace_retention tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspace_retention USING (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((workspace_id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- POLICY: workspaces tenant_isolation
CREATE POLICY tenant_isolation ON prism_studio.workspaces USING (((id = prism_studio.current_workspace()) OR prism_studio.is_system())) WITH CHECK (((id = prism_studio.current_workspace()) OR prism_studio.is_system()));

-- ROW SECURITY: tool_credentials
ALTER TABLE prism_studio.tool_credentials ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: tools
ALTER TABLE prism_studio.tools ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: webhook_calls
ALTER TABLE prism_studio.webhook_calls ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: webhook_deliveries
ALTER TABLE prism_studio.webhook_deliveries ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: webhook_subscriptions
ALTER TABLE prism_studio.webhook_subscriptions ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: webhooks
ALTER TABLE prism_studio.webhooks ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_groups
ALTER TABLE prism_studio.workspace_groups ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_members
ALTER TABLE prism_studio.workspace_members ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_operations
ALTER TABLE prism_studio.workspace_operations ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_policies
ALTER TABLE prism_studio.workspace_policies ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_policy_history
ALTER TABLE prism_studio.workspace_policy_history ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_provisioning
ALTER TABLE prism_studio.workspace_provisioning ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspace_retention
ALTER TABLE prism_studio.workspace_retention ENABLE ROW LEVEL SECURITY;

-- ROW SECURITY: workspaces
ALTER TABLE prism_studio.workspaces ENABLE ROW LEVEL SECURITY;

-- ACL: SCHEMA prism_studio
GRANT USAGE ON SCHEMA prism_studio TO prism_studio_app;

-- ACL: FUNCTION api_key_workspace(key_prefix text)
REVOKE ALL ON FUNCTION prism_studio.api_key_workspace(key_prefix text) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.api_key_workspace(key_prefix text) TO prism_studio_app;

-- ACL: FUNCTION channel_workspace(channel uuid)
REVOKE ALL ON FUNCTION prism_studio.channel_workspace(channel uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.channel_workspace(channel uuid) TO prism_studio_app;

-- ACL: FUNCTION create_month_partitions(parent text, first_month date, months integer)
REVOKE ALL ON FUNCTION prism_studio.create_month_partitions(parent text, first_month date, months integer) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.create_month_partitions(parent text, first_month date, months integer) TO prism_studio_app;

-- ACL: FUNCTION drop_month_partitions(parent text, before date)
REVOKE ALL ON FUNCTION prism_studio.drop_month_partitions(parent text, before date) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.drop_month_partitions(parent text, before date) TO prism_studio_app;

-- ACL: FUNCTION enable_tenant_isolation(target regclass)
REVOKE ALL ON FUNCTION prism_studio.enable_tenant_isolation(target regclass) FROM PUBLIC;

-- ACL: FUNCTION enabled_channels()
REVOKE ALL ON FUNCTION prism_studio.enabled_channels() FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.enabled_channels() TO prism_studio_app;

-- ACL: FUNCTION invitation_by_token(hash text)
REVOKE ALL ON FUNCTION prism_studio.invitation_by_token(hash text) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.invitation_by_token(hash text) TO prism_studio_app;

-- ACL: FUNCTION memberships_of(person uuid)
REVOKE ALL ON FUNCTION prism_studio.memberships_of(person uuid) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.memberships_of(person uuid) TO prism_studio_app;

-- ACL: FUNCTION role_of(person uuid, workspace text)
REVOKE ALL ON FUNCTION prism_studio.role_of(person uuid, workspace text) FROM PUBLIC;
GRANT ALL ON FUNCTION prism_studio.role_of(person uuid, workspace text) TO prism_studio_app;

-- ACL: TABLE api_keys
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.api_keys TO prism_studio_app;

-- ACL: TABLE app_live_history
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.app_live_history TO prism_studio_app;

-- ACL: TABLE apps
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.apps TO prism_studio_app;

-- ACL: TABLE attachments
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.attachments TO prism_studio_app;

-- ACL: TABLE audit_exports
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.audit_exports TO prism_studio_app;

-- ACL: TABLE audit_outbox
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.audit_outbox TO prism_studio_app;

-- ACL: SEQUENCE audit_outbox_id_seq
GRANT SELECT,USAGE ON SEQUENCE prism_studio.audit_outbox_id_seq TO prism_studio_app;

-- ACL: TABLE blobs
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.blobs TO prism_studio_app;

-- ACL: TABLE channel_conversations
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.channel_conversations TO prism_studio_app;

-- ACL: TABLE channels
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.channels TO prism_studio_app;

-- ACL: TABLE content_keys
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.content_keys TO prism_studio_app;

-- ACL: TABLE context_bindings
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.context_bindings TO prism_studio_app;

-- ACL: TABLE design_versions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.design_versions TO prism_studio_app;

-- ACL: TABLE designs
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.designs TO prism_studio_app;

-- ACL: TABLE draft_history
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.draft_history TO prism_studio_app;

-- ACL: TABLE drafts
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.drafts TO prism_studio_app;

-- ACL: TABLE embed_tokens
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.embed_tokens TO prism_studio_app;

-- ACL: TABLE evaluation_cases
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.evaluation_cases TO prism_studio_app;

-- ACL: TABLE evaluation_results
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.evaluation_results TO prism_studio_app;

-- ACL: TABLE evaluation_runs
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.evaluation_runs TO prism_studio_app;

-- ACL: TABLE evaluation_sets
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.evaluation_sets TO prism_studio_app;

-- ACL: TABLE group_members
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.group_members TO prism_studio_app;

-- ACL: TABLE group_workspace_roles
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.group_workspace_roles TO prism_studio_app;

-- ACL: TABLE groups
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.groups TO prism_studio_app;

-- ACL: TABLE guardrail_choices
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.guardrail_choices TO prism_studio_app;

-- ACL: TABLE host_data_protection_keys
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.host_data_protection_keys TO prism_studio_app;

-- ACL: SEQUENCE host_data_protection_keys_id_seq
GRANT SELECT,USAGE ON SEQUENCE prism_studio.host_data_protection_keys_id_seq TO prism_studio_app;

-- ACL: TABLE idempotency_records
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.idempotency_records TO prism_studio_app;

-- ACL: TABLE inbox_messages
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.inbox_messages TO prism_studio_app;

-- ACL: TABLE invitations
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.invitations TO prism_studio_app;

-- ACL: TABLE jobs
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.jobs TO prism_studio_app;

-- ACL: TABLE leases
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.leases TO prism_studio_app;

-- ACL: TABLE mcp_servers
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.mcp_servers TO prism_studio_app;

-- ACL: TABLE messages
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.messages TO prism_studio_app;

-- ACL: TABLE notification_settings
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.notification_settings TO prism_studio_app;

-- ACL: TABLE notifications
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.notifications TO prism_studio_app;

-- ACL: TABLE outbox_messages
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.outbox_messages TO prism_studio_app;

-- ACL: TABLE pending_changes
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.pending_changes TO prism_studio_app;

-- ACL: TABLE privacy_requests
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.privacy_requests TO prism_studio_app;

-- ACL: TABLE prompt_versions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.prompt_versions TO prism_studio_app;

-- ACL: TABLE prompts
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.prompts TO prism_studio_app;

-- ACL: TABLE published_artefacts
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.published_artefacts TO prism_studio_app;

-- ACL: TABLE rate_counters
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.rate_counters TO prism_studio_app;

-- ACL: TABLE releases
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.releases TO prism_studio_app;

-- ACL: TABLE resource_grants
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.resource_grants TO prism_studio_app;

-- ACL: TABLE run_children
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.run_children TO prism_studio_app;

-- ACL: TABLE run_effects
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.run_effects TO prism_studio_app;

-- ACL: TABLE run_links
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.run_links TO prism_studio_app;

-- ACL: TABLE run_passages
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.run_passages TO prism_studio_app;

-- ACL: TABLE run_watch
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.run_watch TO prism_studio_app;

-- ACL: TABLE runtime_timers
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.runtime_timers TO prism_studio_app;

-- ACL: TABLE sandbox_profiles
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.sandbox_profiles TO prism_studio_app;

-- ACL: TABLE schedules
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.schedules TO prism_studio_app;

-- ACL: TABLE schema_info
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.schema_info TO prism_studio_app;

-- ACL: TABLE scim_tokens
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.scim_tokens TO prism_studio_app;

-- ACL: TABLE scim_users
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.scim_users TO prism_studio_app;

-- ACL: TABLE secret_values
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.secret_values TO prism_studio_app;

-- ACL: TABLE secrets
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.secrets TO prism_studio_app;

-- ACL: TABLE sessions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.sessions TO prism_studio_app;

-- ACL: TABLE settings
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.settings TO prism_studio_app;

-- ACL: TABLE signing_keys
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.signing_keys TO prism_studio_app;

-- ACL: TABLE skill_files
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.skill_files TO prism_studio_app;

-- ACL: TABLE skill_versions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.skill_versions TO prism_studio_app;

-- ACL: TABLE skills
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.skills TO prism_studio_app;

-- ACL: TABLE solution_templates
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.solution_templates TO prism_studio_app;

-- ACL: TABLE solutions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.solutions TO prism_studio_app;

-- ACL: TABLE tool_credentials
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.tool_credentials TO prism_studio_app;

-- ACL: TABLE tools
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.tools TO prism_studio_app;

-- ACL: TABLE user_logins
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.user_logins TO prism_studio_app;

-- ACL: TABLE user_passkeys
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.user_passkeys TO prism_studio_app;

-- ACL: TABLE user_sessions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.user_sessions TO prism_studio_app;

-- ACL: TABLE user_tokens
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.user_tokens TO prism_studio_app;

-- ACL: TABLE users
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.users TO prism_studio_app;

-- ACL: TABLE webhook_calls
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.webhook_calls TO prism_studio_app;

-- ACL: TABLE webhook_deliveries
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.webhook_deliveries TO prism_studio_app;

-- ACL: TABLE webhook_subscriptions
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.webhook_subscriptions TO prism_studio_app;

-- ACL: TABLE webhooks
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.webhooks TO prism_studio_app;

-- ACL: TABLE workspace_groups
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_groups TO prism_studio_app;

-- ACL: TABLE workspace_members
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_members TO prism_studio_app;

-- ACL: TABLE workspace_operations
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_operations TO prism_studio_app;

-- ACL: SEQUENCE workspace_operations_seq_seq
GRANT SELECT,USAGE ON SEQUENCE prism_studio.workspace_operations_seq_seq TO prism_studio_app;

-- ACL: TABLE workspace_policies
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_policies TO prism_studio_app;

-- ACL: TABLE workspace_policy_history
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_policy_history TO prism_studio_app;

-- ACL: TABLE workspace_provisioning
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_provisioning TO prism_studio_app;

-- ACL: TABLE workspace_retention
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspace_retention TO prism_studio_app;

-- ACL: TABLE workspaces
GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE prism_studio.workspaces TO prism_studio_app;

-- DEFAULT ACL: DEFAULT PRIVILEGES FOR SEQUENCES
ALTER DEFAULT PRIVILEGES IN SCHEMA prism_studio GRANT SELECT,USAGE ON SEQUENCES TO prism_studio_app;

-- DEFAULT ACL: DEFAULT PRIVILEGES FOR TABLES
ALTER DEFAULT PRIVILEGES IN SCHEMA prism_studio GRANT SELECT,INSERT,DELETE,UPDATE ON TABLES TO prism_studio_app;

-- The month partitions of messages and run_links: the current month and the next two, as 0006 makes them when it runs.
SELECT prism_studio.create_month_partitions('messages', current_date, 3);
SELECT prism_studio.create_month_partitions('run_links', current_date, 3);
