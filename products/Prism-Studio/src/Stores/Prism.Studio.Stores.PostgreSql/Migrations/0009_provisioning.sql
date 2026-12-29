-- 0009_provisioning (T4.5; L06, sections 5 and 6; L02, section 3): one row of state for each target of a workspace in the components, driven by
-- the saga and, from T4.6, by the projection of settings; and the operations that create, delete, suspend and resume a workspace, which a
-- caller follows.

CREATE TABLE prism_studio.workspace_provisioning (
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    target text NOT NULL CHECK (target IN ('gateway', 'agents', 'agents-approvals', 'workflow') OR target ~ '^context:[a-z][a-z0-9-]{0,62}$'),
    state text NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'applied', 'failed')),
    wanted_version integer NOT NULL DEFAULT 1 CHECK (wanted_version >= 1),
    applied_version integer NOT NULL DEFAULT 0 CHECK (applied_version >= 0),
    component_version integer,
    attempts integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL,
    last_error text CHECK (last_error IS NULL OR length(last_error) <= 1000),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, target));
CREATE INDEX ix_provisioning_due ON prism_studio.workspace_provisioning (next_attempt_at) WHERE state <> 'applied';
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_provisioning');

-- An operation outlives the workspace it deleted: it is the receipt that the caller follows to the end, with what each component reported. It
-- has no foreign key to workspaces, and the deletion keeps it.
CREATE TABLE prism_studio.workspace_operations (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('create', 'delete', 'suspend', 'resume')),
    state text NOT NULL DEFAULT 'running' CHECK (state IN ('running', 'completed', 'failed')),
    steps jsonb NOT NULL DEFAULT '[]',
    requested_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    completed_at timestamptz);
CREATE INDEX ix_operations_workspace ON prism_studio.workspace_operations (workspace_id, created_at DESC);
CREATE UNIQUE INDEX ux_operations_running ON prism_studio.workspace_operations (workspace_id, kind) WHERE state = 'running';
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_operations');
