-- 0011_limits_audit (T4.8; L08, sections 6 and 7; L06, section 9; L02, section 9): fixed windows of requests, so that a limit holds across
-- instances; and the audit records of a design part that runs apart from the runtime, delivered in order for each workspace.

-- A limit's counters are the deployment's, not a workspace's: a key names what it counts (app:<id>, key:<prefix>, …).
CREATE TABLE prism_studio.rate_counters (
    key text NOT NULL CHECK (length(key) <= 200),
    window_start timestamptz NOT NULL,
    count integer NOT NULL,
    PRIMARY KEY (key, window_start));
CREATE INDEX ix_rate_counters_window ON prism_studio.rate_counters (window_start);

-- A record without a workspace is the system chain's, which only a system scope writes and delivers.
CREATE TABLE prism_studio.audit_outbox (
    id bigserial PRIMARY KEY,
    workspace_id text,
    entry jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    attempts integer NOT NULL DEFAULT 0,
    delivered_at timestamptz,
    last_error text CHECK (last_error IS NULL OR length(last_error) <= 1000));
CREATE INDEX ix_audit_outbox_pending ON prism_studio.audit_outbox (id) WHERE delivered_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.audit_outbox');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.rate_counters, prism_studio.audit_outbox TO prism_studio_app;
GRANT USAGE, SELECT ON SEQUENCE prism_studio.audit_outbox_id_seq TO prism_studio_app;
