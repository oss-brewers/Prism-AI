-- 0001_infrastructure (T0.6; L02, sections 1, 2, 7 and 9): the schema, the application role, the two functions of tenancy, the helper that
-- gives a table its row-level security, and the infrastructure tables. Applied by the migrator's role, which owns every table.

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_studio_app') THEN
        CREATE ROLE prism_studio_app NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
    END IF;
END $$;

CREATE SCHEMA IF NOT EXISTS prism_studio;
GRANT USAGE ON SCHEMA prism_studio TO prism_studio_app;

-- The tenant of the transaction, and whether it is a system scope: set by the data source as the transaction's first statement.
CREATE FUNCTION prism_studio.current_workspace() RETURNS text
    LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('prism.tenant_id', true), '') $$;

CREATE FUNCTION prism_studio.is_system() RETURNS boolean
    LANGUAGE sql STABLE AS $$ SELECT coalesce(current_setting('prism.system_scope', true), '') = 'on' $$;

-- Gives a workspace-owned table its row-level security, forced, so that it applies to every role but a superuser. Called by the migrations
-- once for each such table; only the migrator's role may call it.
CREATE FUNCTION prism_studio.enable_tenant_isolation(target regclass) RETURNS void
    LANGUAGE plpgsql AS $$
BEGIN
    EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY', target);
    EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', target);
    EXECUTE format('CREATE POLICY tenant_isolation ON %s USING (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system()) WITH CHECK (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system())', target);
END $$;
REVOKE EXECUTE ON FUNCTION prism_studio.enable_tenant_isolation(regclass) FROM PUBLIC;

-- Integration events, written in the transaction of the change they announce and delivered after it commits (L11, section 3).
CREATE TABLE prism_studio.outbox_messages (
    id uuid PRIMARY KEY,
    workspace_id text,
    type text NOT NULL CHECK (length(type) <= 200),
    payload jsonb NOT NULL,
    occurred_at timestamptz NOT NULL,
    trace_parent text,
    attempts integer NOT NULL DEFAULT 0,
    available_at timestamptz NOT NULL,
    delivered_at timestamptz,
    last_error text);
CREATE INDEX ix_outbox_pending ON prism_studio.outbox_messages (available_at) WHERE delivered_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.outbox_messages');

-- What each consumer has processed, so that a delivery that comes twice has its effect once.
CREATE TABLE prism_studio.inbox_messages (
    consumer text NOT NULL,
    message_id uuid NOT NULL,
    workspace_id text,
    processed_at timestamptz NOT NULL,
    PRIMARY KEY (consumer, message_id));
SELECT prism_studio.enable_tenant_isolation('prism_studio.inbox_messages');

-- The stored answers of requests that carried an Idempotency-Key, for 24 hours (L09, section 1).
CREATE TABLE prism_studio.idempotency_records (
    workspace_id text NOT NULL,
    scope text NOT NULL,
    key text NOT NULL CHECK (length(key) <= 200),
    request_hash text NOT NULL,
    status integer,
    response jsonb,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, scope, key));
SELECT prism_studio.enable_tenant_isolation('prism_studio.idempotency_records');

-- The job queue (L02, section 7; L11, section 3). A job without a workspace is the system's, which only a system scope sees.
CREATE TABLE prism_studio.jobs (
    id uuid PRIMARY KEY,
    workspace_id text,
    queue text NOT NULL,
    kind text NOT NULL,
    payload jsonb NOT NULL,
    fair_key text,
    state text NOT NULL DEFAULT 'ready' CHECK (state IN ('ready', 'leased', 'done', 'dead')),
    attempts integer NOT NULL DEFAULT 0,
    available_at timestamptz NOT NULL,
    leased_by text,
    lease_until timestamptz,
    trace_parent text,
    created_at timestamptz NOT NULL);
CREATE INDEX ix_jobs_ready ON prism_studio.jobs (queue, available_at) WHERE state = 'ready';
CREATE INDEX ix_jobs_leased ON prism_studio.jobs (queue, lease_until) WHERE state = 'leased';
SELECT prism_studio.enable_tenant_isolation('prism_studio.jobs');

-- Singletons: a lease is held by one instance at a time (L11, section 3). Not a workspace's (L02, section 9).
CREATE TABLE prism_studio.leases (
    name text PRIMARY KEY,
    holder text NOT NULL,
    until timestamptz NOT NULL);

-- Deployment settings of Studio's own. Not a workspace's (L02, section 9).
CREATE TABLE prism_studio.settings (
    key text PRIMARY KEY,
    value jsonb NOT NULL,
    updated_at timestamptz NOT NULL);

-- The application role has data rights on every table, now and to come, and nothing else (L11, section 6).
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA prism_studio TO prism_studio_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA prism_studio TO prism_studio_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA prism_studio GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO prism_studio_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA prism_studio GRANT USAGE, SELECT ON SEQUENCES TO prism_studio_app;
