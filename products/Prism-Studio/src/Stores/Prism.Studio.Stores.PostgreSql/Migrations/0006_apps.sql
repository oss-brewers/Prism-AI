-- 0006_apps (T3.1; L02, section 6): apps, the history of their live version, sessions, the transcript and the links of runs. The foreign keys to
-- solutions and designs (T5.6) and to users (T4.1) are added with those tables. messages and run_links are partitioned by month; each partition
-- has the parent's forced row-level security, since a partition is a table of its own that default privileges would otherwise expose.

CREATE FUNCTION prism_studio.create_month_partitions(parent text, first_month date, months integer) RETURNS integer
    LANGUAGE plpgsql AS $$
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
REVOKE EXECUTE ON FUNCTION prism_studio.create_month_partitions(text, date, integer) FROM PUBLIC;

CREATE TABLE prism_studio.apps (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL,
    design_id uuid NOT NULL,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 40),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    kind text NOT NULL CHECK (kind IN ('chat', 'api', 'schedule', 'webhook', 'channel', 'search')),
    live_version integer CHECK (live_version IS NULL OR live_version > 0),
    access text NOT NULL DEFAULT 'members' CHECK (access IN ('members', 'named', 'link', 'key')),
    settings jsonb NOT NULL DEFAULT '{}',
    evaluation_gates uuid[] NOT NULL DEFAULT '{}',
    app_principal_scope jsonb NOT NULL DEFAULT '{}',
    state text NOT NULL DEFAULT 'enabled' CHECK (state IN ('enabled', 'disabled')),
    owner_user_id uuid NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.apps');

CREATE TABLE prism_studio.app_live_history (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    from_version integer,
    to_version integer NOT NULL,
    state text NOT NULL CHECK (state IN ('applied', 'pending', 'refused', 'withdrawn')),
    requested_by uuid NOT NULL,
    requested_at timestamptz NOT NULL,
    decided_by uuid,
    decided_at timestamptz,
    reason text);
CREATE INDEX ix_live_pending ON prism_studio.app_live_history (workspace_id) WHERE state = 'pending';
SELECT prism_studio.enable_tenant_isolation('prism_studio.app_live_history');

CREATE TABLE prism_studio.sessions (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    user_id uuid,
    visitor_id text,
    title text,
    component_session text,
    variables jsonb NOT NULL DEFAULT '{}',
    busy_run text,
    message_count integer NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL,
    last_activity_at timestamptz NOT NULL,
    CHECK ((user_id IS NULL) <> (visitor_id IS NULL)));
CREATE INDEX ix_sessions_user ON prism_studio.sessions (workspace_id, app_id, user_id, last_activity_at DESC);
CREATE INDEX ix_sessions_retention ON prism_studio.sessions (workspace_id, last_activity_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.sessions');

CREATE TABLE prism_studio.messages (
    id uuid NOT NULL,
    workspace_id text NOT NULL,
    session_id uuid NOT NULL,
    ordinal integer NOT NULL,
    role text NOT NULL CHECK (role IN ('user', 'assistant', 'system', 'notice')),
    text text NOT NULL,
    citations jsonb,
    attachments jsonb,
    run_id text,
    usage jsonb,
    feedback smallint CHECK (feedback IN (-1, 1)),
    feedback_comment text,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (id, created_at)) PARTITION BY RANGE (created_at);
CREATE INDEX ix_messages_session ON prism_studio.messages (session_id, ordinal);
SELECT prism_studio.enable_tenant_isolation('prism_studio.messages');

CREATE TABLE prism_studio.run_links (
    run_id text NOT NULL,
    workspace_id text NOT NULL,
    component text NOT NULL CHECK (component IN ('agents', 'workflow')),
    component_ref text NOT NULL,
    app_id uuid,
    design_id uuid NOT NULL,
    design_version_id uuid,
    artefact_kind text NOT NULL,
    artefact_name text NOT NULL,
    artefact_version text NOT NULL,
    session_id uuid,
    mode text NOT NULL CHECK (mode IN ('live', 'test', 'evaluation')),
    trigger text NOT NULL CHECK (trigger IN ('chat', 'api', 'schedule', 'webhook', 'channel', 'editor', 'evaluation')),
    started_by_kind text NOT NULL,
    started_by text NOT NULL,
    started_at timestamptz NOT NULL,
    final_status text,
    finished_at timestamptz,
    cost numeric(18, 6),
    PRIMARY KEY (run_id, started_at)) PARTITION BY RANGE (started_at);
CREATE INDEX ix_runs_app ON prism_studio.run_links (workspace_id, app_id, started_at DESC);
CREATE INDEX ix_runs_design ON prism_studio.run_links (workspace_id, design_id, started_at DESC);
CREATE INDEX ix_runs_starter ON prism_studio.run_links (workspace_id, started_by, started_at DESC);
CREATE INDEX ix_runs_open ON prism_studio.run_links (workspace_id, started_at) WHERE final_status IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_links');

-- The current month and the next two; a leased job keeps two months ahead (T11). A row beyond them is refused rather than lost in a default
-- partition, so that the job's absence is seen.
SELECT prism_studio.create_month_partitions('messages', current_date, 3);
SELECT prism_studio.create_month_partitions('run_links', current_date, 3);

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.apps, prism_studio.app_live_history, prism_studio.sessions, prism_studio.messages,
    prism_studio.run_links TO prism_studio_app;
