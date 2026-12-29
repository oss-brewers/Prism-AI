-- 0003_workspaces (T1.4; L02, section 3): workspaces, keyed by their slug, which is the suite's tenant, and their members. The foreign keys to
-- users are added with that table, which arrives with the Identity module (T4.1).

CREATE TABLE prism_studio.workspaces (
    id text PRIMARY KEY CHECK (id ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(id) BETWEEN 3 AND 40
                               AND id NOT IN ('default', '0', 'system', 'admin', 'api', 'public')),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    state text NOT NULL DEFAULT 'provisioning' CHECK (state IN ('provisioning', 'active', 'suspended', 'deleting')),
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL,
    state_changed_at timestamptz NOT NULL);

-- The workspace's own row is its tenant's: the policy runs on its key, which is the slug.
ALTER TABLE prism_studio.workspaces ENABLE ROW LEVEL SECURITY;
ALTER TABLE prism_studio.workspaces FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON prism_studio.workspaces
    USING (id = prism_studio.current_workspace() OR prism_studio.is_system())
    WITH CHECK (id = prism_studio.current_workspace() OR prism_studio.is_system());

CREATE TABLE prism_studio.workspace_members (
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    user_id uuid NOT NULL,
    role text NOT NULL CHECK (role IN ('viewer', 'builder', 'admin', 'owner')),
    joined_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, user_id));
CREATE INDEX ix_members_user ON prism_studio.workspace_members (user_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_members');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.workspaces, prism_studio.workspace_members TO prism_studio_app;
