-- 0016_grants (T4.3; L08, section 3; L02, section 3): grants of a role on one resource to a person or a directory group, and the directory groups
-- a workspace knows, whether or not they hold a role in it. granted_by and added_by are the granting principal's subject, as created_by is
-- elsewhere: single mode's implicit owner is no account.

CREATE TABLE prism_studio.resource_grants (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    resource_kind text NOT NULL CHECK (resource_kind IN ('solution', 'design', 'app', 'tool', 'mcp_server', 'skill', 'prompt', 'sandbox_profile', 'context_binding')),
    resource_id text NOT NULL CHECK (length(resource_id) BETWEEN 1 AND 200),
    principal_kind text NOT NULL CHECK (principal_kind IN ('user', 'group')),
    principal_id uuid NOT NULL,
    role text NOT NULL CHECK (role IN ('reader', 'editor', 'owner')),
    granted_by text NOT NULL,
    granted_at timestamptz NOT NULL,
    UNIQUE (workspace_id, resource_kind, resource_id, principal_kind, principal_id));
CREATE INDEX ix_resource_grants_principal ON prism_studio.resource_grants (workspace_id, principal_kind, principal_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.resource_grants');

-- A directory group the workspace shows on its settings page: one a provider sends, or Studio's own; its role, when it holds one, is in
-- group_workspace_roles.
CREATE TABLE prism_studio.workspace_groups (
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    group_id uuid NOT NULL REFERENCES prism_studio.groups(id) ON DELETE CASCADE,
    added_by text NOT NULL,
    added_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, group_id));
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_groups');

-- Every group that already holds a role is known to its workspace. The copy reads every workspace's rows, which forced row-level security
-- refuses to the owner too, so it runs in the system scope, for this transaction only.
SELECT set_config('prism.system_scope', 'on', true);
INSERT INTO prism_studio.workspace_groups (workspace_id, group_id, added_by, added_at)
    SELECT workspace_id, group_id, 'system:migration', granted_at FROM prism_studio.group_workspace_roles;
SELECT set_config('prism.system_scope', '', true);

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.resource_grants, prism_studio.workspace_groups TO prism_studio_app;
