-- 0019_catalogue (T8.2; L02, section 5): a workspace's tools in full, and the table of its MCP servers (T8.3 fills it). A tool is a source's kind
-- and settings with the descriptor the model sees; its registration hash, over the canonical three, is what a publication pins. A built-in tool is
-- seeded for each workspace by Studio as a row that can be disabled and not edited. The tool credentials of 0004 gain their public fields.

CREATE TABLE prism_studio.tools (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text NOT NULL CHECK (length(description) <= 4000),
    source_kind text NOT NULL CHECK (length(source_kind) BETWEEN 1 AND 100),
    source_settings jsonb NOT NULL DEFAULT '{}',
    descriptor jsonb NOT NULL,
    registration_hash text NOT NULL,
    origin jsonb,
    credential_kind text CHECK (credential_kind IS NULL OR length(credential_kind) <= 100),
    default_credential text CHECK (default_credential IS NULL OR default_credential ~ '^[a-z][a-z0-9-]{0,62}$'),
    builtin boolean NOT NULL DEFAULT false,
    enabled boolean NOT NULL DEFAULT true,
    sharing_scope text NOT NULL DEFAULT 'workspace' CHECK (sharing_scope IN ('workspace', 'private')),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.tools');

CREATE TABLE prism_studio.mcp_servers (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    url text NOT NULL CHECK (length(url) <= 2000),
    headers jsonb NOT NULL DEFAULT '{}',
    default_risk text NOT NULL DEFAULT 'StateChanging' CHECK (default_risk IN ('ReadOnly', 'StateChanging', 'Destructive')),
    tool_risks jsonb NOT NULL DEFAULT '{}',
    allowed_tools text[],
    tools jsonb NOT NULL DEFAULT '[]',
    tools_hash text,
    accepted_tools_hash text,
    refreshed_at timestamptz,
    enabled boolean NOT NULL DEFAULT true,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.mcp_servers');

ALTER TABLE prism_studio.tool_credentials
    ADD COLUMN public_fields jsonb NOT NULL DEFAULT '{}',
    ADD COLUMN updated_at timestamptz;

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.tools, prism_studio.mcp_servers TO prism_studio_app;
