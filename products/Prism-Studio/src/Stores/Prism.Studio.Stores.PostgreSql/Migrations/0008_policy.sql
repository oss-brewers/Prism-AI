-- 0008_policy (T4.4; L08, section 4; L02, section 3): a workspace's policy, one row with its version, and every version it has had. The
-- deployment's policy is configuration (Prism:Studio:Policy), not a row.

CREATE TABLE prism_studio.workspace_policies (
    workspace_id text PRIMARY KEY REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    version integer NOT NULL CHECK (version >= 1),
    policy jsonb NOT NULL,
    updated_by text NOT NULL,
    updated_at timestamptz NOT NULL);
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_policies');

CREATE TABLE prism_studio.workspace_policy_history (
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    version integer NOT NULL CHECK (version >= 1),
    policy jsonb NOT NULL,
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, version));
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_policy_history');
