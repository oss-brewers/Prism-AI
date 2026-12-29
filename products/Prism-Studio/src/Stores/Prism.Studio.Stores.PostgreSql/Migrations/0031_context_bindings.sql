-- 0031_context_bindings (T10.1; L02, section 5; L06, sections 1 and 7): a workspace's connections to Prism-RAG, by slug. A binding is in process,
-- where the host has the role context, or over HTTP at an address of the operator's allow-list with a credential named by a secret of the
-- workspace, never its value. The check of a binding sets its state from Prism-RAG's health and API version. Its tenant in Prism-RAG, with its
-- limits, is the provisioning target context:<slug> of 0009, which the saga applies and erases.

CREATE TABLE prism_studio.context_bindings (
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    mode text NOT NULL CHECK (mode IN ('inprocess', 'http')),
    endpoint text CHECK (endpoint IS NULL OR length(endpoint) <= 2000),
    credential_secret text CHECK (credential_secret IS NULL OR credential_secret ~ '^[a-z][a-z0-9-]{0,62}$'),
    api_version text CHECK (api_version IS NULL OR length(api_version) <= 100),
    state text NOT NULL DEFAULT 'unchecked' CHECK (state IN ('unchecked', 'ready', 'unreachable', 'unsupported')),
    state_detail text CHECK (state_detail IS NULL OR length(state_detail) <= 1000),
    checked_at timestamptz,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, slug),
    CHECK ((mode = 'http') = (endpoint IS NOT NULL)),
    CHECK (mode = 'http' OR credential_secret IS NULL));
SELECT prism_studio.enable_tenant_isolation('prism_studio.context_bindings');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.context_bindings TO prism_studio_app;
