-- 0004_catalogue_secrets (T2.3; L02, section 5): the names of a workspace's secrets and of its tool credentials. The values are never here: they
-- are in the host's secret provider, under studio/<workspace>/<name>, and read at the moment of use. The rest of the catalogue arrives with T8.

CREATE TABLE prism_studio.secrets (
    workspace_id text NOT NULL,
    name text NOT NULL CHECK (name ~ '^[a-z][a-z0-9-]{0,62}$'),
    description text CHECK (description IS NULL OR length(description) <= 500),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, name));
SELECT prism_studio.enable_tenant_isolation('prism_studio.secrets');

CREATE TABLE prism_studio.tool_credentials (
    workspace_id text NOT NULL,
    name text NOT NULL CHECK (name ~ '^[a-z][a-z0-9-]{0,62}$'),
    kind text NOT NULL CHECK (kind IN ('bearer', 'header', 'query', 'basic', 'oauth2')),
    secret_name text NOT NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, name),
    FOREIGN KEY (workspace_id, secret_name) REFERENCES prism_studio.secrets (workspace_id, name));
SELECT prism_studio.enable_tenant_isolation('prism_studio.tool_credentials');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.secrets, prism_studio.tool_credentials TO prism_studio_app;
