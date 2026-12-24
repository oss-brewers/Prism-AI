-- Prism-Agents, schema prism_agents, baseline (design 02, sections 2, 4, 6, 7 and 8).
-- Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once released (ADR-008): a change is a new script.
-- The roles prism_agents_owner and prism_agents_app exist before this script runs; the runner creates them.

CREATE SCHEMA IF NOT EXISTS prism_agents;
REVOKE ALL ON SCHEMA prism_agents FROM PUBLIC;
GRANT USAGE ON SCHEMA prism_agents TO prism_agents_app;

-- Creates the four policies of a tenant-owned table (design 02, section 7). The script of every tenant-owned table calls it, so that a table
-- cannot be added without them; the isolation suite fails a table that has fewer (WP-3.5).
CREATE FUNCTION prism_agents.enable_tenant_policies(table_name text) RETURNS void
LANGUAGE plpgsql AS $fn$
BEGIN
    EXECUTE format('ALTER TABLE prism_agents.%I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE prism_agents.%I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('CREATE POLICY tenant_select ON prism_agents.%I FOR SELECT USING (tenant_id = current_setting(''prism.tenant_id'', true) OR current_setting(''prism.scope'', true) IN (''management'', ''system''))', table_name);
    EXECUTE format('CREATE POLICY tenant_insert ON prism_agents.%I FOR INSERT WITH CHECK (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
    EXECUTE format('CREATE POLICY tenant_update ON prism_agents.%I FOR UPDATE USING (tenant_id = current_setting(''prism.tenant_id'', true)) WITH CHECK (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
    EXECUTE format('CREATE POLICY tenant_delete ON prism_agents.%I FOR DELETE USING (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
END
$fn$;
REVOKE ALL ON FUNCTION prism_agents.enable_tenant_policies(text) FROM PUBLIC;

-- Sets the tenant and the scope for the current transaction only (design 02, section 7). Every batch of a store begins with it, so that the setting
-- travels with the statements it protects in one round trip, also behind a pooler in transaction mode (design 02, section 12). A procedure, so that
-- it returns no result before the statements' own.
CREATE PROCEDURE prism_agents.enter_session(tenant text, scope text)
LANGUAGE plpgsql AS $fn$
BEGIN
    PERFORM set_config('prism.tenant_id', tenant, true);
    PERFORM set_config('prism.scope', scope, true);
END
$fn$;
REVOKE ALL ON PROCEDURE prism_agents.enter_session(text, text) FROM PUBLIC;
GRANT EXECUTE ON PROCEDURE prism_agents.enter_session(text, text) TO prism_agents_app;

-- 4.1 Tenancy ------------------------------------------------------------------------------------------------------------------------------------

CREATE TABLE prism_agents.tenants (
    tenant_id             text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    status                text NOT NULL CHECK (status IN ('active', 'suspended', 'deleting')),
    display_name          text,
    settings_version      integer NOT NULL DEFAULT 0 CHECK (settings_version >= 0),
    created_at            timestamptz NOT NULL,
    suspended_at          timestamptz,
    deletion_requested_at timestamptz,
    delete_after          timestamptz,
    PRIMARY KEY (tenant_id)
);
SELECT prism_agents.enable_tenant_policies('tenants');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.tenants TO prism_agents_app;

CREATE TABLE prism_agents.tenant_settings (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    version        integer NOT NULL CHECK (version >= 1),
    settings       jsonb NOT NULL,
    format_version smallint NOT NULL DEFAULT 1,
    changed_by     text NOT NULL,
    changed_at     timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, version)
);
SELECT prism_agents.enable_tenant_policies('tenant_settings');
GRANT SELECT, INSERT, DELETE ON prism_agents.tenant_settings TO prism_agents_app;

-- The one quota Prism-Agents owns is on concurrent runs; tokens and cost are Prism Gateway's (decision D14), so neither table has a period.
CREATE TABLE prism_agents.tenant_quotas (
    tenant_id   text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    kind        text NOT NULL CHECK (kind IN ('concurrent_runs')),
    limit_value bigint NOT NULL CHECK (limit_value >= 0),
    updated_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind)
);
SELECT prism_agents.enable_tenant_policies('tenant_quotas');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.tenant_quotas TO prism_agents_app;

CREATE TABLE prism_agents.quota_usage (
    tenant_id  text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    kind       text NOT NULL CHECK (kind IN ('concurrent_runs')),
    used       bigint NOT NULL DEFAULT 0 CHECK (used >= 0),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind)
);
SELECT prism_agents.enable_tenant_policies('quota_usage');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.quota_usage TO prism_agents_app;

-- 4.2 Agents: not tenant-owned. The runtime role reads, inserts, and moves last_seen_at alone. The definition is json, not jsonb, so that it keeps
-- the text that the configuration hash was made from (OBS-6).

CREATE TABLE prism_agents.agent_versions (
    agent_name    text COLLATE "C" NOT NULL,
    version       text COLLATE "C" NOT NULL,
    config_hash   text NOT NULL,
    definition    json NOT NULL,
    first_seen_at timestamptz NOT NULL,
    last_seen_at  timestamptz NOT NULL,
    PRIMARY KEY (agent_name, version)
);
GRANT SELECT, INSERT ON prism_agents.agent_versions TO prism_agents_app;
GRANT UPDATE (last_seen_at) ON prism_agents.agent_versions TO prism_agents_app;

-- 4.3 Sessions -----------------------------------------------------------------------------------------------------------------------------------
-- Content columns hold an envelope (design 02, section 9): a byte of format version, a byte of flags, then the payload. *_sha256 is the SHA-256 of
-- the content before any encryption, which audit records name.

CREATE TABLE prism_agents.sessions (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    id             text COLLATE "C" NOT NULL,
    user_id        text COLLATE "C",
    entry_agent    text NOT NULL,
    active_agent   text NOT NULL,
    state          bytea,
    next_seq       bigint NOT NULL DEFAULT 0 CHECK (next_seq >= 0),
    created_at     timestamptz NOT NULL,
    updated_at     timestamptz NOT NULL,
    expires_at     timestamptz,
    format_version smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX sessions_created ON prism_agents.sessions (tenant_id, created_at DESC, id DESC);
CREATE INDEX sessions_user ON prism_agents.sessions (tenant_id, user_id, created_at DESC, id DESC) WHERE user_id IS NOT NULL;
SELECT prism_agents.enable_tenant_policies('sessions');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.sessions TO prism_agents_app;

CREATE TABLE prism_agents.session_messages (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    session_id     text COLLATE "C" NOT NULL,
    seq            bigint NOT NULL CHECK (seq >= 0),
    run_id         text COLLATE "C",
    step_index     integer,
    ordinal        integer NOT NULL DEFAULT 0,
    role           text NOT NULL,
    author_agent   text,
    content        bytea NOT NULL,
    content_sha256 bytea NOT NULL CHECK (octet_length(content_sha256) = 32),
    tokens         integer,
    created_at     timestamptz NOT NULL,
    format_version smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, session_id, seq),
    FOREIGN KEY (tenant_id, session_id) REFERENCES prism_agents.sessions (tenant_id, id) ON DELETE CASCADE
);
-- One message per place of a step (STO-5). A message with no run or no step is not constrained.
CREATE UNIQUE INDEX session_messages_step ON prism_agents.session_messages (tenant_id, run_id, step_index, ordinal);
SELECT prism_agents.enable_tenant_policies('session_messages');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.session_messages TO prism_agents_app;

-- 4.4 Runs ---------------------------------------------------------------------------------------------------------------------------------------

CREATE TABLE prism_agents.runs (
    tenant_id          text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    id                 text COLLATE "C" NOT NULL,
    root_run_id        text COLLATE "C" NOT NULL,
    parent_run_id      text COLLATE "C",
    parent_call_id     text,
    depth              integer NOT NULL DEFAULT 0 CHECK (depth >= 0),
    session_id         text COLLATE "C" NOT NULL,
    user_id            text COLLATE "C",
    agent_name         text COLLATE "C" NOT NULL,
    agent_version      text COLLATE "C" NOT NULL,
    config_hash        text NOT NULL,
    active_agent       text,
    idempotency_key    text COLLATE "C",
    request_hash       text,
    settings_version   integer,
    limits             jsonb NOT NULL,
    dry_run            boolean NOT NULL DEFAULT false,
    trace_parent       text,
    mode               text NOT NULL CHECK (mode IN ('interactive', 'detached')),
    status             text NOT NULL CHECK (status IN ('pending', 'running', 'waiting_for_approval', 'waiting_for_input', 'suspended', 'completed', 'failed', 'cancelled')),
    status_at          timestamptz NOT NULL,
    projected_sequence bigint NOT NULL DEFAULT 0,
    host_id            text,
    host_ref           text,
    suspend_requested  boolean NOT NULL DEFAULT false,
    next_step          integer NOT NULL DEFAULT 0 CHECK (next_step >= 0),
    step_count         integer NOT NULL DEFAULT 0,
    input_tokens       bigint NOT NULL DEFAULT 0,
    output_tokens      bigint NOT NULL DEFAULT 0,
    cached_tokens      bigint NOT NULL DEFAULT 0,
    cost               numeric(18,6),
    currency           text,
    active_ms          bigint NOT NULL DEFAULT 0,
    output             bytea,
    output_sha256      bytea,
    -- The reasons a run ends grow with the runtime (design 04, section 6); the application writes the names of RunEndReason.
    end_reason         text,
    error              jsonb,
    created_at         timestamptz NOT NULL,
    started_at         timestamptz,
    finished_at        timestamptz,
    expires_at         timestamptz,
    format_version     smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, id),
    FOREIGN KEY (tenant_id, session_id) REFERENCES prism_agents.sessions (tenant_id, id) ON DELETE CASCADE
);
CREATE UNIQUE INDEX runs_idempotency ON prism_agents.runs (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
CREATE INDEX runs_created ON prism_agents.runs (tenant_id, created_at DESC, id DESC);
CREATE INDEX runs_session ON prism_agents.runs (tenant_id, session_id, created_at DESC, id DESC);
CREATE INDEX runs_status ON prism_agents.runs (tenant_id, status, created_at DESC, id DESC);
CREATE INDEX runs_agent ON prism_agents.runs (tenant_id, agent_name, created_at DESC, id DESC);
CREATE INDEX runs_root ON prism_agents.runs (tenant_id, root_run_id);
-- The sweeps of the system scope: runs that wait for a host, and runs in flight by agent version (design 08, section 3.9).
CREATE INDEX runs_unhosted ON prism_agents.runs (created_at) WHERE status = 'pending' AND host_ref IS NULL;
CREATE INDEX runs_in_flight ON prism_agents.runs (agent_name, agent_version) WHERE status NOT IN ('completed', 'failed', 'cancelled');
SELECT prism_agents.enable_tenant_policies('runs');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.runs TO prism_agents_app;

-- 4.5 The step journal ---------------------------------------------------------------------------------------------------------------------------

CREATE TABLE prism_agents.run_steps (
    tenant_id          text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    run_id             text COLLATE "C" NOT NULL,
    step_index         integer NOT NULL CHECK (step_index >= 0),
    agent_name         text NOT NULL,
    state              text NOT NULL CHECK (state IN ('responded', 'committed')),
    provider           text,
    model              text,
    request_manifest   jsonb,
    response           bytea NOT NULL,
    response_sha256    bytea NOT NULL CHECK (octet_length(response_sha256) = 32),
    -- With a redactor, the response's redacted form until the step's commit puts it in place of the response (design 02, section 9; ADR-017).
    response_redacted  bytea,
    finish_reason      text,
    input_tokens       bigint,
    output_tokens      bigint,
    cached_tokens      bigint,
    cache_write_tokens bigint,
    reasoning_tokens   bigint,
    cost               numeric(18,6),
    currency           text,
    price_version      text,
    model_attempts     integer NOT NULL DEFAULT 1,
    failed_over        boolean NOT NULL DEFAULT false,
    started_at         timestamptz NOT NULL,
    responded_at       timestamptz NOT NULL,
    committed_at       timestamptz,
    committed_by       text,
    format_version     smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, run_id, step_index),
    FOREIGN KEY (tenant_id, run_id) REFERENCES prism_agents.runs (tenant_id, id) ON DELETE CASCADE
);
SELECT prism_agents.enable_tenant_policies('run_steps');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.run_steps TO prism_agents_app;

CREATE TABLE prism_agents.run_tool_calls (
    tenant_id                 text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    run_id                    text COLLATE "C" NOT NULL,
    step_index                integer NOT NULL,
    call_id                   text COLLATE "C" NOT NULL,
    ordinal                   integer NOT NULL DEFAULT 0,
    tool                      text NOT NULL,
    risk                      text NOT NULL CHECK (risk IN ('read_only', 'state_changing', 'destructive')),
    origin                    text NOT NULL CHECK (origin IN ('model', 'sandbox', 'delegate', 'provider')),
    arguments                 bytea NOT NULL,
    arguments_sha256          bytea NOT NULL CHECK (octet_length(arguments_sha256) = 32),
    effective_arguments       bytea,
    -- With a redactor, the redacted forms of the arguments until the step's commit puts them in their place (design 02, section 9; ADR-017).
    arguments_redacted        bytea,
    effective_arguments_redacted bytea,
    proposed_arguments        bytea,
    proposed_arguments_sha256 bytea,
    verdict                   text NOT NULL CHECK (verdict IN ('allow', 'deny', 'approval')),
    verdict_reason            text,
    approval_ref              text,
    decision                  text CHECK (decision IN ('approved', 'rejected', 'expired')),
    decided_by                text,
    decided_at                timestamptz,
    state                     text NOT NULL CHECK (state IN ('proposed', 'started', 'completed', 'failed', 'denied', 'rejected')),
    attempts                  integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    result                    bytea,
    result_sha256             bytea,
    result_file_id            text COLLATE "C",
    truncated                 boolean NOT NULL DEFAULT false,
    error_code                text,
    started_at                timestamptz,
    completed_at              timestamptz,
    format_version            smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, run_id, step_index, call_id),
    FOREIGN KEY (tenant_id, run_id, step_index) REFERENCES prism_agents.run_steps (tenant_id, run_id, step_index) ON DELETE CASCADE
);
SELECT prism_agents.enable_tenant_policies('run_tool_calls');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.run_tool_calls TO prism_agents_app;

CREATE TABLE prism_agents.run_context_items (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    run_id         text COLLATE "C" NOT NULL,
    step_index     integer NOT NULL,
    provider_key   text COLLATE "C" NOT NULL,
    cadence        text NOT NULL CHECK (cadence IN ('run', 'step')),
    content        bytea NOT NULL,
    content_sha256 bytea NOT NULL CHECK (octet_length(content_sha256) = 32),
    sources        jsonb,
    tokens         integer,
    created_at     timestamptz NOT NULL,
    format_version smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, run_id, step_index, provider_key),
    FOREIGN KEY (tenant_id, run_id) REFERENCES prism_agents.runs (tenant_id, id) ON DELETE CASCADE
);
SELECT prism_agents.enable_tenant_policies('run_context_items');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.run_context_items TO prism_agents_app;

-- 4.7 Audit --------------------------------------------------------------------------------------------------------------------------------------
-- Append-only (SEC-14): the runtime role may insert and select, and a trigger refuses an update or a delete from every role but the owner. Partitioned
-- by month; the migration runner keeps 24 months ahead, and the default partition takes anything beyond.

CREATE TABLE prism_agents.audit_records (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    at             timestamptz NOT NULL,
    sequence       bigint NOT NULL CHECK (sequence >= 1),
    id             text COLLATE "C" NOT NULL,
    actor_kind     text NOT NULL,
    actor_id       text NOT NULL,
    action         text NOT NULL,
    target_kind    text NOT NULL,
    target_id      text NOT NULL,
    outcome        text NOT NULL,
    run_id         text COLLATE "C",
    trace_id       text,
    details        jsonb NOT NULL,
    prev_hash      bytea NOT NULL,
    hash           bytea NOT NULL CHECK (octet_length(hash) = 32),
    format_version smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, at, sequence)
) PARTITION BY RANGE (at);
CREATE TABLE prism_agents.audit_records_default PARTITION OF prism_agents.audit_records DEFAULT;
CREATE INDEX audit_records_sequence ON prism_agents.audit_records (tenant_id, sequence);
SELECT prism_agents.enable_tenant_policies('audit_records');
GRANT SELECT, INSERT ON prism_agents.audit_records TO prism_agents_app;

CREATE FUNCTION prism_agents.refuse_audit_change() RETURNS trigger
LANGUAGE plpgsql AS $fn$
BEGIN
    IF NOT pg_has_role(current_user, 'prism_agents_owner', 'MEMBER') THEN
        RAISE EXCEPTION 'Audit records are append-only: % is refused to %.', TG_OP, current_user USING ERRCODE = '42501';
    END IF;
    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
END
$fn$;
CREATE TRIGGER audit_records_append_only BEFORE UPDATE OR DELETE ON prism_agents.audit_records
    FOR EACH ROW EXECUTE FUNCTION prism_agents.refuse_audit_change();

CREATE TABLE prism_agents.audit_heads (
    tenant_id       text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    last_sequence   bigint NOT NULL DEFAULT 0,
    last_hash       bytea NOT NULL DEFAULT '\x'::bytea,
    anchor_sequence bigint,
    anchor_hash     bytea,
    anchor_at       timestamptz,
    PRIMARY KEY (tenant_id)
);
SELECT prism_agents.enable_tenant_policies('audit_heads');
GRANT SELECT, INSERT, UPDATE ON prism_agents.audit_heads TO prism_agents_app;

-- 4.8 Files: rows, not large objects, so that row-level security covers the content (ART-3). A file belongs to its run and its session, and goes with
-- them; the run and session stores delete it, because a file may be written before its run exists.

CREATE TABLE prism_agents.files (
    tenant_id      text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    id             text COLLATE "C" NOT NULL,
    run_id         text COLLATE "C",
    session_id     text COLLATE "C",
    name           text NOT NULL,
    media_type     text NOT NULL,
    size_bytes     bigint NOT NULL DEFAULT 0 CHECK (size_bytes >= 0),
    sha256         bytea,
    origin         text NOT NULL CHECK (origin IN ('input', 'tool', 'sandbox')),
    state          text NOT NULL CHECK (state IN ('writing', 'complete')),
    created_at     timestamptz NOT NULL,
    expires_at     timestamptz,
    format_version smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX files_created ON prism_agents.files (tenant_id, created_at DESC, id DESC);
CREATE INDEX files_run ON prism_agents.files (tenant_id, run_id, created_at DESC, id DESC) WHERE run_id IS NOT NULL;
CREATE INDEX files_session ON prism_agents.files (tenant_id, session_id, created_at DESC, id DESC) WHERE session_id IS NOT NULL;
SELECT prism_agents.enable_tenant_policies('files');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.files TO prism_agents_app;

CREATE TABLE prism_agents.file_chunks (
    tenant_id text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    file_id   text COLLATE "C" NOT NULL,
    ordinal   integer NOT NULL CHECK (ordinal >= 0),
    data      bytea NOT NULL,
    PRIMARY KEY (tenant_id, file_id, ordinal),
    FOREIGN KEY (tenant_id, file_id) REFERENCES prism_agents.files (tenant_id, id) ON DELETE CASCADE
);
SELECT prism_agents.enable_tenant_policies('file_chunks');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.file_chunks TO prism_agents_app;

-- 4.9 Operations and schema ----------------------------------------------------------------------------------------------------------------------

CREATE TABLE prism_agents.operations (
    tenant_id    text COLLATE "C" NOT NULL CHECK (tenant_id <> ''),
    id           text COLLATE "C" NOT NULL,
    kind         text NOT NULL CHECK (kind IN ('tenant_deletion', 'tenant_export', 'session_deletion', 'user_memory_deletion')),
    state        text NOT NULL CHECK (state IN ('pending', 'running', 'completed', 'failed')),
    progress     jsonb,
    requested_by text NOT NULL,
    requested_at timestamptz NOT NULL,
    completed_at timestamptz,
    error        jsonb,
    PRIMARY KEY (tenant_id, id)
);
SELECT prism_agents.enable_tenant_policies('operations');
GRANT SELECT, INSERT, UPDATE, DELETE ON prism_agents.operations TO prism_agents_app;

CREATE TABLE prism_agents.schema_info (
    component  text PRIMARY KEY,
    version    text NOT NULL,
    script     integer NOT NULL,
    applied_at timestamptz NOT NULL,
    applied_by text NOT NULL
);
GRANT SELECT ON prism_agents.schema_info TO prism_agents_app;

-- The checksums of applied scripts, so that a changed script stops the runner (ADR-008).
CREATE TABLE prism_agents.schema_history (
    script     integer PRIMARY KEY,
    name       text NOT NULL,
    checksum   text NOT NULL,
    applied_at timestamptz NOT NULL,
    applied_by text NOT NULL
);
GRANT SELECT ON prism_agents.schema_history TO prism_agents_app;

-- Creates the monthly partitions of audit_records from a month for a number of months. Safe to run again.
CREATE FUNCTION prism_agents.ensure_audit_partitions(from_month date, months integer) RETURNS integer
LANGUAGE plpgsql AS $fn$
DECLARE
    created integer := 0;
    start_day date;
    name text;
BEGIN
    FOR i IN 0..months - 1 LOOP
        start_day := (date_trunc('month', from_month) + make_interval(months => i))::date;
        name := format('audit_records_y%sm%s', to_char(start_day, 'YYYY'), to_char(start_day, 'MM'));
        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'prism_agents' AND c.relname = name) THEN
            EXECUTE format('CREATE TABLE prism_agents.%I PARTITION OF prism_agents.audit_records FOR VALUES FROM (%L) TO (%L)',
                name, start_day, (start_day + interval '1 month')::date);
            created := created + 1;
        END IF;
    END LOOP;
    RETURN created;
END
$fn$;
REVOKE ALL ON FUNCTION prism_agents.ensure_audit_partitions(date, integer) FROM PUBLIC;

-- The writes of the stores ----------------------------------------------------------------------------------------------------------------------
-- Each write of design 02, section 6 is one function, so that it is one round trip and one transaction, run with the caller's rights: row-level
-- security and the runtime role's privileges apply inside them as outside. Every statement names the tenant; the policies are the second layer.
-- A write out of sequence raises PA409, a missing row PA404, and a stale settings write PA412; the stores turn them into the contract's exceptions.

-- Appends one audit record to the tenant's chain (design 09, section 8.2): lock the head, hash from it, insert, move the head. The hash is the SHA-256
-- of the fields joined by U+001F; the writer passes the time in UTC ticks and the details as canonical JSON, the same text the verifier rebuilds.
CREATE FUNCTION prism_agents.append_audit(p_tenant text, p_id text, p_at timestamptz, p_at_ticks bigint, p_actor_kind text, p_actor_id text,
    p_action text, p_target_kind text, p_target_id text, p_outcome text, p_run text, p_trace text, p_details text)
RETURNS TABLE (sequence bigint, prev_hash bytea, hash bytea)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_sequence bigint;
    v_prev bytea;
    v_hash bytea;
BEGIN
    INSERT INTO prism_agents.audit_heads AS h (tenant_id) VALUES (p_tenant) ON CONFLICT (tenant_id) DO NOTHING;
    SELECT h.last_sequence, h.last_hash INTO v_sequence, v_prev FROM prism_agents.audit_heads h WHERE h.tenant_id = p_tenant FOR UPDATE;
    v_sequence := v_sequence + 1;
    v_hash := sha256(convert_to(concat_ws(chr(31), encode(v_prev, 'hex'), p_tenant, v_sequence::text, p_at_ticks::text, p_actor_kind, p_actor_id,
        p_action, p_target_kind, p_target_id, p_outcome, coalesce(p_run, ''), coalesce(p_trace, ''), p_details), 'UTF8'));
    INSERT INTO prism_agents.audit_records (tenant_id, at, sequence, id, actor_kind, actor_id, action, target_kind, target_id, outcome, run_id, trace_id,
        details, prev_hash, hash)
    VALUES (p_tenant, p_at, v_sequence, p_id, p_actor_kind, p_actor_id, p_action, p_target_kind, p_target_id, p_outcome, p_run, p_trace,
        p_details::jsonb, v_prev, v_hash);
    UPDATE prism_agents.audit_heads h SET last_sequence = v_sequence, last_hash = v_hash WHERE h.tenant_id = p_tenant;
    RETURN QUERY SELECT v_sequence, v_prev, v_hash;
END
$fn$;

-- T0: creates the run, its session when new and its input, in one transaction that also applies the quota on concurrent runs (AGT-14, TEN-6); or
-- returns the run that the same identifier or idempotency key created. A root run takes a slot of the tenant's counter in quota_usage, whose row
-- lock serialises that tenant's admissions alone.
CREATE FUNCTION prism_agents.create_run(p_tenant text, p_id text, p_root text, p_parent text, p_parent_call text, p_depth integer, p_session text,
    p_session_user text, p_entry_agent text, p_session_created timestamptz, p_session_expires timestamptz, p_user text, p_agent_name text,
    p_agent_version text, p_config_hash text, p_idempotency_key text, p_request_hash text, p_settings_version integer, p_limits jsonb,
    p_dry_run boolean, p_trace_parent text, p_mode text, p_concurrent_limit integer, p_created_at timestamptz,
    m_run text[], m_step integer[], m_ordinal integer[], m_role text[], m_author text[], m_content bytea[], m_sha bytea[], m_tokens integer[],
    m_created timestamptz[])
RETURNS TABLE (outcome text, run_id text, active_runs integer)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_id text;
    v_hash text;
    v_active integer;
    v_count integer := coalesce(cardinality(m_role), 0);
    v_first bigint;
    v_new_session boolean := false;
BEGIN
    SELECT r.id, r.request_hash INTO v_id, v_hash FROM prism_agents.runs r
    WHERE r.tenant_id = p_tenant AND (r.id = p_id OR (p_idempotency_key IS NOT NULL AND r.idempotency_key = p_idempotency_key))
    ORDER BY (r.id = p_id) DESC LIMIT 1;
    IF FOUND THEN
        RETURN QUERY SELECT CASE WHEN v_hash IS NOT DISTINCT FROM p_request_hash THEN 'existing' ELSE 'idempotency_conflict' END, v_id, 0;
        RETURN;
    END IF;

    -- The quota on concurrent runs (TEN-6, WP-3.4): the tenant's counter of root runs that are pending or running, taken by one conditional
    -- statement whose row lock serialises the tenant's admissions alone. A refused start looks again for the run, which a concurrent start with
    -- the same identifier or key may have created meanwhile. The trigger runs_concurrent_count releases and takes the slot as the run's status
    -- moves, in the transaction that moves it.
    IF p_parent IS NULL THEN
        IF p_concurrent_limit IS NULL OR p_concurrent_limit > 0 THEN
            INSERT INTO prism_agents.quota_usage AS q (tenant_id, kind, used, updated_at) VALUES (p_tenant, 'concurrent_runs', 1, p_created_at)
            ON CONFLICT (tenant_id, kind) DO UPDATE SET used = q.used + 1, updated_at = greatest(q.updated_at, excluded.updated_at)
            WHERE p_concurrent_limit IS NULL OR q.used < p_concurrent_limit
            RETURNING q.used::integer INTO v_active;
        END IF;
        IF v_active IS NULL THEN
            SELECT r.id, r.request_hash INTO v_id, v_hash FROM prism_agents.runs r
            WHERE r.tenant_id = p_tenant AND (r.id = p_id OR (p_idempotency_key IS NOT NULL AND r.idempotency_key = p_idempotency_key))
            ORDER BY (r.id = p_id) DESC LIMIT 1;
            IF FOUND THEN
                RETURN QUERY SELECT CASE WHEN v_hash IS NOT DISTINCT FROM p_request_hash THEN 'existing' ELSE 'idempotency_conflict' END, v_id, 0;
                RETURN;
            END IF;
            SELECT coalesce(max(q.used), 0)::integer INTO v_active FROM prism_agents.quota_usage q WHERE q.tenant_id = p_tenant AND q.kind = 'concurrent_runs';
            RETURN QUERY SELECT 'quota_exceeded'::text, NULL::text, v_active;
            RETURN;
        END IF;
    END IF;

    INSERT INTO prism_agents.sessions (tenant_id, id, user_id, entry_agent, active_agent, next_seq, created_at, updated_at, expires_at)
    VALUES (p_tenant, p_session, p_session_user, p_entry_agent, p_entry_agent, 0, p_session_created, p_session_created, p_session_expires)
    ON CONFLICT (tenant_id, id) DO NOTHING
    RETURNING true INTO v_new_session;

    INSERT INTO prism_agents.runs (tenant_id, id, root_run_id, parent_run_id, parent_call_id, depth, session_id, user_id, agent_name, agent_version,
        config_hash, idempotency_key, request_hash, settings_version, limits, dry_run, trace_parent, mode, status, status_at, created_at)
    VALUES (p_tenant, p_id, coalesce(p_root, p_id), p_parent, p_parent_call, p_depth, p_session, p_user, p_agent_name, p_agent_version, p_config_hash,
        p_idempotency_key, p_request_hash, p_settings_version, p_limits, p_dry_run, p_trace_parent, p_mode, 'pending', p_created_at, p_created_at)
    ON CONFLICT DO NOTHING;
    IF NOT FOUND THEN
        -- A concurrent create with the same identifier or key committed first: this one returns it, and leaves no session of its own behind.
        IF v_new_session THEN
            DELETE FROM prism_agents.sessions s WHERE s.tenant_id = p_tenant AND s.id = p_session;
        END IF;
        IF p_parent IS NULL THEN
            UPDATE prism_agents.quota_usage q SET used = greatest(q.used - 1, 0) WHERE q.tenant_id = p_tenant AND q.kind = 'concurrent_runs';
        END IF;
        SELECT r.id, r.request_hash INTO v_id, v_hash FROM prism_agents.runs r
        WHERE r.tenant_id = p_tenant AND (r.id = p_id OR (p_idempotency_key IS NOT NULL AND r.idempotency_key = p_idempotency_key))
        ORDER BY (r.id = p_id) DESC LIMIT 1;
        RETURN QUERY SELECT CASE WHEN v_hash IS NOT DISTINCT FROM p_request_hash THEN 'existing' ELSE 'idempotency_conflict' END, v_id, 0;
        RETURN;
    END IF;

    IF v_count > 0 THEN
        UPDATE prism_agents.sessions s SET next_seq = s.next_seq + v_count,
            updated_at = greatest(s.updated_at, (SELECT max(c) FROM unnest(m_created) AS c))
        WHERE s.tenant_id = p_tenant AND s.id = p_session
        RETURNING s.next_seq - v_count INTO v_first;
        INSERT INTO prism_agents.session_messages (tenant_id, session_id, seq, run_id, step_index, ordinal, role, author_agent, content, content_sha256,
            tokens, created_at)
        SELECT p_tenant, p_session, v_first + m.o - 1, m.run_id, m.step_index, m.ordinal, m.role, m.author, m.content, m.sha, m.tokens, m.created
        FROM unnest(m_run, m_step, m_ordinal, m_role, m_author, m_content, m_sha, m_tokens, m_created) WITH ORDINALITY
            AS m (run_id, step_index, ordinal, role, author, content, sha, tokens, created, o);
    END IF;

    RETURN QUERY SELECT 'created'::text, p_id, coalesce(v_active, 0);
END
$fn$;

-- The counter of concurrent runs follows each root run's status in the transaction that changes it (WP-3.4): a run that parks, is suspended,
-- ends or is deleted releases its slot, and one that resumes takes it again without a check, since the quota bounds admission, not resumption
-- (design 09, section 3). create_run takes the slot of a new run itself, conditionally on the limit.
CREATE FUNCTION prism_agents.count_concurrent_runs() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE
    v_delta integer := CASE WHEN OLD.status IN ('pending', 'running') THEN -1 ELSE 0 END;
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.status IN ('pending', 'running') THEN
        v_delta := v_delta + 1;
    END IF;
    IF v_delta <> 0 THEN
        UPDATE prism_agents.quota_usage q SET used = greatest(q.used + v_delta, 0), updated_at = greatest(q.updated_at, now())
        WHERE q.tenant_id = OLD.tenant_id AND q.kind = 'concurrent_runs';
    END IF;
    RETURN NULL;
END
$fn$;
CREATE TRIGGER runs_concurrent_count AFTER UPDATE OF status OR DELETE ON prism_agents.runs
    FOR EACH ROW WHEN (OLD.parent_run_id IS NULL) EXECUTE FUNCTION prism_agents.count_concurrent_runs();

-- QuotaReconciler: recounts a tenant's concurrent runs from its run records. The counter's row is locked first, so that no admission or change of
-- status of the tenant moves between the count, which a new snapshot reads once the lock is held, and the write.
CREATE FUNCTION prism_agents.reconcile_concurrent_runs(p_tenant text, p_at timestamptz) RETURNS TABLE (before_used bigint, after_used bigint)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_before bigint;
    v_count bigint;
BEGIN
    SELECT q.used INTO v_before FROM prism_agents.quota_usage q WHERE q.tenant_id = p_tenant AND q.kind = 'concurrent_runs' FOR UPDATE;
    SELECT count(*) INTO v_count FROM prism_agents.runs r
    WHERE r.tenant_id = p_tenant AND r.parent_run_id IS NULL AND r.status IN ('pending', 'running');
    INSERT INTO prism_agents.quota_usage AS q (tenant_id, kind, used, updated_at) VALUES (p_tenant, 'concurrent_runs', v_count, p_at)
    ON CONFLICT (tenant_id, kind) DO UPDATE SET used = excluded.used, updated_at = excluded.updated_at;
    RETURN QUERY SELECT coalesce(v_before, 0), v_count;
END
$fn$;

-- Appends messages to a session conditionally on its next sequence: one writer appends, the others learn the sequence to read from.
CREATE FUNCTION prism_agents.append_messages(p_tenant text, p_session text, p_expected bigint, m_run text[], m_step integer[], m_ordinal integer[],
    m_role text[], m_author text[], m_content bytea[], m_sha bytea[], m_tokens integer[], m_created timestamptz[])
RETURNS TABLE (appended boolean, next_seq bigint)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_count integer := coalesce(cardinality(m_role), 0);
    v_next bigint;
BEGIN
    UPDATE prism_agents.sessions s SET next_seq = s.next_seq + v_count,
        updated_at = greatest(s.updated_at, coalesce((SELECT max(c) FROM unnest(m_created) AS c), s.updated_at))
    WHERE s.tenant_id = p_tenant AND s.id = p_session AND s.next_seq = p_expected
    RETURNING s.next_seq INTO v_next;
    IF NOT FOUND THEN
        SELECT s.next_seq INTO v_next FROM prism_agents.sessions s WHERE s.tenant_id = p_tenant AND s.id = p_session;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'The tenant ''%'' has no session ''%''; create it before appending to it.', p_tenant, p_session USING ERRCODE = 'PA404';
        END IF;
        RETURN QUERY SELECT false, v_next;
        RETURN;
    END IF;

    INSERT INTO prism_agents.session_messages (tenant_id, session_id, seq, run_id, step_index, ordinal, role, author_agent, content, content_sha256,
        tokens, created_at)
    SELECT p_tenant, p_session, p_expected + m.o - 1, m.run_id, m.step_index, m.ordinal, m.role, m.author, m.content, m.sha, m.tokens, m.created
    FROM unnest(m_run, m_step, m_ordinal, m_role, m_author, m_content, m_sha, m_tokens, m_created) WITH ORDINALITY
        AS m (run_id, step_index, ordinal, role, author, content, sha, tokens, created, o);
    RETURN QUERY SELECT true, v_next;
END
$fn$;

-- Locks the run for a write of the journal and returns its next step and status; raises PA404 when the tenant has no such run.
CREATE FUNCTION prism_agents.lock_run(p_tenant text, p_run text, OUT next_step integer, OUT status text)
LANGUAGE plpgsql AS $fn$
BEGIN
    SELECT r.next_step, r.status INTO next_step, status FROM prism_agents.runs r WHERE r.tenant_id = p_tenant AND r.id = p_run FOR NO KEY UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'The tenant ''%'' has no run ''%''.', p_tenant, p_run USING ERRCODE = 'PA404';
    END IF;
END
$fn$;

-- Returns the state of a step that takes writes; raises PA409 when it has no response or is committed.
CREATE FUNCTION prism_agents.open_step(p_tenant text, p_run text, p_step integer) RETURNS text
LANGUAGE plpgsql AS $fn$
DECLARE
    v_state text;
BEGIN
    SELECT s.state INTO v_state FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Step % of the run ''%'' has no recorded response (T1).', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    IF v_state = 'committed' THEN
        RAISE EXCEPTION 'Step % of the run ''%'' is committed; it takes no further write.', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    RETURN v_state;
END
$fn$;

-- Raises PA409 unless the call may run: it was not denied or rejected, has no result, and, when it waits for a decision, was approved.
CREATE FUNCTION prism_agents.check_runnable(p_call text, p_state text, p_verdict text, p_decision text) RETURNS void
LANGUAGE plpgsql AS $fn$
BEGIN
    IF p_state IN ('denied', 'rejected') THEN
        RAISE EXCEPTION 'The call ''%'' was %; it does not run.', p_call, p_state USING ERRCODE = 'PA409';
    END IF;
    IF p_state IN ('completed', 'failed') THEN
        RAISE EXCEPTION 'The call ''%'' has a recorded result; it is not run again (STA-14).', p_call USING ERRCODE = 'PA409';
    END IF;
    IF p_verdict = 'approval' AND p_decision IS DISTINCT FROM 'approved' THEN
        RAISE EXCEPTION 'The call ''%'' waits for a decision; it does not run before it is approved.', p_call USING ERRCODE = 'PA409';
    END IF;
END
$fn$;

-- T1: the model's response and its calls with their verdicts (STA-13). A step that has a response keeps the first.
CREATE FUNCTION prism_agents.record_response(p_tenant text, p_run text, p_step integer, p_agent_name text, p_model text, p_response bytea,
    p_response_sha bytea, p_finish_reason text, p_input_tokens bigint, p_output_tokens bigint, p_cached_tokens bigint, p_cache_write_tokens bigint,
    p_reasoning_tokens bigint, p_cost numeric, p_currency text, p_price_version text, p_attempts integer, p_failed_over boolean, p_manifest jsonb,
    p_started_at timestamptz, p_responded_at timestamptz,
    c_id text[], c_ordinal integer[], c_tool text[], c_risk text[], c_origin text[], c_arguments bytea[], c_arguments_sha bytea[], c_verdict text[],
    c_reason text[], c_approval text[])
RETURNS void
LANGUAGE plpgsql AS $fn$
DECLARE
    v_run record;
    v_duplicate text;
BEGIN
    SELECT * INTO v_run FROM prism_agents.lock_run(p_tenant, p_run);
    IF EXISTS (SELECT 1 FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step) THEN
        RETURN;
    END IF;
    IF p_step <> v_run.next_step THEN
        RAISE EXCEPTION 'The run ''%'' is at step %; a response for step % is out of sequence.', p_run, v_run.next_step, p_step USING ERRCODE = 'PA409';
    END IF;
    IF v_run.status IN ('completed', 'failed', 'cancelled') THEN
        RAISE EXCEPTION 'The run ''%'' has ended; it takes no further step.', p_run USING ERRCODE = 'PA409';
    END IF;
    SELECT d INTO v_duplicate FROM unnest(c_id) AS d GROUP BY d HAVING count(*) > 1 LIMIT 1;
    IF v_duplicate IS NOT NULL THEN
        RAISE EXCEPTION 'The response of step % names the call ''%'' twice.', p_step, v_duplicate USING ERRCODE = 'PA409';
    END IF;

    INSERT INTO prism_agents.run_steps (tenant_id, run_id, step_index, agent_name, state, model, request_manifest, response, response_sha256,
        finish_reason, input_tokens, output_tokens, cached_tokens, cache_write_tokens, reasoning_tokens, cost, currency, price_version, model_attempts,
        failed_over, started_at, responded_at)
    VALUES (p_tenant, p_run, p_step, p_agent_name, 'responded', p_model, p_manifest, p_response, p_response_sha, p_finish_reason, p_input_tokens,
        p_output_tokens, p_cached_tokens, p_cache_write_tokens, p_reasoning_tokens, p_cost, p_currency, p_price_version, p_attempts, p_failed_over,
        p_started_at, p_responded_at);
    INSERT INTO prism_agents.run_tool_calls (tenant_id, run_id, step_index, call_id, ordinal, tool, risk, origin, arguments, arguments_sha256, verdict,
        verdict_reason, approval_ref, state)
    SELECT p_tenant, p_run, p_step, c.id, c.ordinal, c.tool, c.risk, c.origin, c.arguments, c.sha, c.verdict, c.reason, c.approval,
        CASE WHEN c.verdict = 'deny' THEN 'denied' ELSE 'proposed' END
    FROM unnest(c_id, c_ordinal, c_tool, c_risk, c_origin, c_arguments, c_arguments_sha, c_verdict, c_reason, c_approval)
        AS c (id, ordinal, tool, risk, origin, arguments, sha, verdict, reason, approval);
END
$fn$;

-- T2: the decisions on calls that waited (HIL-2). A call that has a decision keeps the first.
CREATE FUNCTION prism_agents.record_decisions(p_tenant text, p_run text, p_step integer, d_call text[], d_decision text[], d_by text[],
    d_effective bytea[], d_at timestamptz[])
RETURNS void
LANGUAGE plpgsql AS $fn$
DECLARE
    v_decision record;
    v_call record;
BEGIN
    PERFORM prism_agents.lock_run(p_tenant, p_run);
    PERFORM prism_agents.open_step(p_tenant, p_run, p_step);
    FOR v_decision IN SELECT * FROM unnest(d_call, d_decision, d_by, d_effective, d_at) AS d (call_id, decision, decided_by, effective, decided_at) LOOP
        SELECT c.verdict, c.decision, c.state INTO v_call FROM prism_agents.run_tool_calls c
        WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = v_decision.call_id;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'Step % has no call ''%''.', p_step, v_decision.call_id USING ERRCODE = 'PA409';
        END IF;
        IF v_call.verdict <> 'approval' THEN
            RAISE EXCEPTION 'The call ''%'' does not wait for a decision; its verdict is %.', v_decision.call_id, v_call.verdict USING ERRCODE = 'PA409';
        END IF;
        CONTINUE WHEN v_call.decision IS NOT NULL;
        UPDATE prism_agents.run_tool_calls c SET decision = v_decision.decision, decided_by = v_decision.decided_by, decided_at = v_decision.decided_at,
            effective_arguments = v_decision.effective, state = CASE WHEN v_decision.decision = 'approved' THEN c.state ELSE 'rejected' END
        WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = v_decision.call_id;
    END LOOP;
END
$fn$;

-- T3: a call that can change state is about to run (STA-4). Returns the attempt's number.
CREATE FUNCTION prism_agents.mark_call_started(p_tenant text, p_run text, p_step integer, p_call text, p_at timestamptz) RETURNS integer
LANGUAGE plpgsql AS $fn$
DECLARE
    v_call record;
    v_attempts integer;
BEGIN
    PERFORM prism_agents.lock_run(p_tenant, p_run);
    PERFORM prism_agents.open_step(p_tenant, p_run, p_step);
    SELECT c.state, c.verdict, c.decision INTO v_call FROM prism_agents.run_tool_calls c
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = p_call;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Step % has no call ''%''.', p_step, p_call USING ERRCODE = 'PA409';
    END IF;
    PERFORM prism_agents.check_runnable(p_call, v_call.state, v_call.verdict, v_call.decision);
    UPDATE prism_agents.run_tool_calls c SET state = 'started', attempts = c.attempts + 1, started_at = p_at
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = p_call
    RETURNING c.attempts INTO v_attempts;
    RETURN v_attempts;
END
$fn$;

-- T4: a call's result and its audit record, in one transaction (STA-14, SEC-7). A call that has a result keeps the first, and no second record is
-- written.
CREATE FUNCTION prism_agents.record_result(p_tenant text, p_run text, p_step integer, p_call text, p_succeeded boolean, p_result bytea,
    p_result_sha bytea, p_result_file text, p_truncated boolean, p_error_code text, p_completed_at timestamptz,
    a_id text, a_at timestamptz, a_at_ticks bigint, a_actor_kind text, a_actor_id text, a_action text, a_target_kind text, a_target_id text,
    a_outcome text, a_run text, a_trace text, a_details text)
RETURNS void
LANGUAGE plpgsql AS $fn$
DECLARE
    v_call record;
    v_state text;
BEGIN
    PERFORM prism_agents.lock_run(p_tenant, p_run);
    SELECT s.state INTO v_state FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Step % of the run ''%'' has no recorded response (T1).', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    SELECT c.state, c.verdict, c.decision INTO v_call FROM prism_agents.run_tool_calls c
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = p_call;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Step % has no call ''%''.', p_step, p_call USING ERRCODE = 'PA409';
    END IF;
    IF v_call.state IN ('completed', 'failed') THEN
        RETURN;
    END IF;
    IF v_state = 'committed' THEN
        RAISE EXCEPTION 'Step % of the run ''%'' is committed; it takes no further write.', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    PERFORM prism_agents.check_runnable(p_call, v_call.state, v_call.verdict, v_call.decision);
    UPDATE prism_agents.run_tool_calls c SET state = CASE WHEN p_succeeded THEN 'completed' ELSE 'failed' END, attempts = greatest(c.attempts, 1),
        result = p_result, result_sha256 = p_result_sha, result_file_id = p_result_file, truncated = p_truncated, error_code = p_error_code,
        started_at = coalesce(c.started_at, p_completed_at), completed_at = p_completed_at
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = p_call;
    PERFORM prism_agents.append_audit(p_tenant, a_id, a_at, a_at_ticks, a_actor_kind, a_actor_id, a_action, a_target_kind, a_target_id, a_outcome,
        a_run, a_trace, a_details);
END
$fn$;

-- T5: the step commit (STO-5), conditional on the run's next step being this one. A step behind the next step is 'already_committed' when the same
-- writer committed it and 'superseded' otherwise; neither writes anything.
CREATE FUNCTION prism_agents.commit_step(p_tenant text, p_run text, p_step integer, p_writer text, p_committed_at timestamptz, p_session_state bytea,
    p_active_agent text, p_input_tokens bigint, p_output_tokens bigint, p_cached_tokens bigint, p_cost numeric, p_currency text, p_active_ms bigint,
    p_end_status text, p_end_reason text, p_output bytea, p_output_sha bytea, p_error jsonb,
    m_run text[], m_step integer[], m_ordinal integer[], m_role text[], m_author text[], m_content bytea[], m_sha bytea[], m_tokens integer[],
    m_created timestamptz[])
RETURNS text
LANGUAGE plpgsql AS $fn$
DECLARE
    v_run record;
    v_session text;
    v_by text;
    v_open record;
    v_count integer := coalesce(cardinality(m_role), 0);
    v_first bigint;
BEGIN
    SELECT * INTO v_run FROM prism_agents.lock_run(p_tenant, p_run);
    IF p_step < v_run.next_step THEN
        SELECT s.committed_by INTO v_by FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;
        RETURN CASE WHEN v_by IS NOT DISTINCT FROM p_writer THEN 'already_committed' ELSE 'superseded' END;
    END IF;
    IF p_step > v_run.next_step THEN
        RAISE EXCEPTION 'The run ''%'' is at step %; a commit of step % is out of sequence.', p_run, v_run.next_step, p_step USING ERRCODE = 'PA409';
    END IF;
    IF v_run.status IN ('completed', 'failed', 'cancelled') THEN
        RAISE EXCEPTION 'The run ''%'' has ended; it takes no further step.', p_run USING ERRCODE = 'PA409';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step) THEN
        RAISE EXCEPTION 'Step % of the run ''%'' has no recorded response; a step is committed after its response (T1).', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    SELECT c.call_id, c.state INTO v_open FROM prism_agents.run_tool_calls c
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.state IN ('proposed', 'started')
    ORDER BY c.ordinal LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'The call ''%'' of step % has no outcome (%); a step is committed when every call has one.', v_open.call_id, p_step, v_open.state
            USING ERRCODE = 'PA409';
    END IF;

    UPDATE prism_agents.run_steps s SET state = 'committed', committed_at = p_committed_at, committed_by = p_writer
    WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;

    SELECT r.session_id INTO v_session FROM prism_agents.runs r WHERE r.tenant_id = p_tenant AND r.id = p_run;
    UPDATE prism_agents.sessions s SET next_seq = s.next_seq + v_count, state = coalesce(p_session_state, s.state),
        active_agent = coalesce(p_active_agent, s.active_agent),
        updated_at = greatest(s.updated_at, p_committed_at, (SELECT max(c) FROM unnest(m_created) AS c))
    WHERE s.tenant_id = p_tenant AND s.id = v_session
    RETURNING s.next_seq - v_count INTO v_first;
    IF v_count > 0 AND v_first IS NOT NULL THEN
        INSERT INTO prism_agents.session_messages (tenant_id, session_id, seq, run_id, step_index, ordinal, role, author_agent, content, content_sha256,
            tokens, created_at)
        SELECT p_tenant, v_session, v_first + m.o - 1, m.run_id, m.step_index, m.ordinal, m.role, m.author, m.content, m.sha, m.tokens, m.created
        FROM unnest(m_run, m_step, m_ordinal, m_role, m_author, m_content, m_sha, m_tokens, m_created) WITH ORDINALITY
            AS m (run_id, step_index, ordinal, role, author, content, sha, tokens, created, o);
    END IF;

    UPDATE prism_agents.runs r SET next_step = p_step + 1, step_count = r.step_count + 1,
        input_tokens = r.input_tokens + coalesce(p_input_tokens, 0), output_tokens = r.output_tokens + coalesce(p_output_tokens, 0),
        cached_tokens = r.cached_tokens + coalesce(p_cached_tokens, 0),
        cost = CASE WHEN p_cost IS NULL THEN r.cost ELSE coalesce(r.cost, 0) + p_cost END, currency = coalesce(p_currency, r.currency),
        active_ms = r.active_ms + p_active_ms, active_agent = coalesce(p_active_agent, r.active_agent),
        status = coalesce(p_end_status, r.status), status_at = CASE WHEN p_end_status IS NULL THEN r.status_at ELSE p_committed_at END,
        end_reason = CASE WHEN p_end_status IS NULL THEN r.end_reason ELSE p_end_reason END,
        output = CASE WHEN p_end_status IS NULL THEN r.output ELSE p_output END,
        output_sha256 = CASE WHEN p_end_status IS NULL THEN r.output_sha256 ELSE p_output_sha END,
        error = CASE WHEN p_end_status IS NULL THEN r.error ELSE p_error END,
        finished_at = CASE WHEN p_end_status IS NULL THEN r.finished_at ELSE p_committed_at END
    WHERE r.tenant_id = p_tenant AND r.id = p_run;
    RETURN 'committed';
END
$fn$;

-- A new version of a tenant's settings, conditionally on the version the writer read (TEN-5).
CREATE FUNCTION prism_agents.write_settings(p_tenant text, p_settings jsonb, p_expected integer, p_changed_by text, p_changed_at timestamptz)
RETURNS integer
LANGUAGE plpgsql AS $fn$
DECLARE
    v_version integer;
BEGIN
    UPDATE prism_agents.tenants t SET settings_version = t.settings_version + 1
    WHERE t.tenant_id = p_tenant AND t.settings_version = p_expected
    RETURNING t.settings_version INTO v_version;
    IF NOT FOUND THEN
        SELECT t.settings_version INTO v_version FROM prism_agents.tenants t WHERE t.tenant_id = p_tenant;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'The tenant ''%'' does not exist; create it before writing its settings.', p_tenant USING ERRCODE = 'PA404';
        END IF;
        RAISE EXCEPTION 'The settings of the tenant ''%'' are at version %, not %. Read them again, and write the change over the version read.',
            p_tenant, v_version, p_expected USING ERRCODE = 'PA412';
    END IF;
    INSERT INTO prism_agents.tenant_settings (tenant_id, version, settings, changed_by, changed_at)
    VALUES (p_tenant, v_version, p_settings, p_changed_by, p_changed_at);
    RETURN v_version;
END
$fn$;

DO $grants$
DECLARE
    f text;
BEGIN
    FOREACH f IN ARRAY ARRAY['append_audit', 'create_run', 'append_messages', 'lock_run', 'open_step', 'check_runnable', 'record_response',
        'record_decisions', 'mark_call_started', 'record_result', 'commit_step', 'write_settings', 'count_concurrent_runs',
        'reconcile_concurrent_runs'] LOOP
        EXECUTE format('REVOKE ALL ON FUNCTION prism_agents.%I FROM PUBLIC', f);
        EXECUTE format('GRANT EXECUTE ON FUNCTION prism_agents.%I TO prism_agents_app', f);
    END LOOP;
END
$grants$;
