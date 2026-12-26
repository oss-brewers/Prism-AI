-- 0013_audit_exports (T11.4; design 09, section 2.4): an export of a workspace's audit records, started from Studio and run by the audit store,
-- followed as an operation and fetched once it has succeeded. The file is the audit store's own export, one record a line, kept for a day.

CREATE TABLE prism_studio.audit_exports (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    state text NOT NULL DEFAULT 'queued' CHECK (state IN ('queued', 'running', 'succeeded', 'failed')),
    from_sequence bigint NOT NULL DEFAULT 1 CHECK (from_sequence >= 1),
    to_sequence bigint CHECK (to_sequence IS NULL OR to_sequence >= from_sequence),
    from_at timestamptz,
    to_at timestamptz CHECK (to_at IS NULL OR from_at IS NULL OR to_at > from_at),
    requested_by text NOT NULL,
    requested_by_kind text NOT NULL,
    requested_role text,
    content bytea,
    size_bytes bigint CHECK (size_bytes IS NULL OR size_bytes >= 0),
    error text CHECK (error IS NULL OR length(error) <= 1000),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    completed_at timestamptz,
    expires_at timestamptz NOT NULL);
CREATE INDEX ix_audit_exports_workspace ON prism_studio.audit_exports (workspace_id, created_at DESC);
CREATE INDEX ix_audit_exports_expiry ON prism_studio.audit_exports (expires_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.audit_exports');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.audit_exports TO prism_studio_app;
