-- 0010_keys_secrets (T4.7; L08, sections 1.2 and 5; L06, section 2.2; L02, sections 5 and 9): API keys and embed tokens, each a prefix and the
-- hash of the whole; the secrets' kinds and the values the Data Protection provider writes; the host's Data Protection key ring, its signing
-- keys, and the data keys that encrypt Prism-Agents' content at rest.

CREATE TABLE prism_studio.api_keys (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    prefix text NOT NULL UNIQUE CHECK (prefix ~ '^[a-z0-9]{12}$'),
    hash bytea NOT NULL CHECK (length(hash) = 32),
    permissions text[] NOT NULL DEFAULT '{}',
    apps uuid[] NOT NULL DEFAULT '{}',
    user_id uuid,
    expires_at timestamptz,
    last_used_at timestamptz,
    revoked_at timestamptz,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL);
SELECT prism_studio.enable_tenant_isolation('prism_studio.api_keys');

CREATE TABLE prism_studio.embed_tokens (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    prefix text NOT NULL UNIQUE CHECK (prefix ~ '^[a-z0-9]{12}$'),
    hash bytea NOT NULL CHECK (length(hash) = 32),
    origins text[] NOT NULL CHECK (cardinality(origins) BETWEEN 1 AND 20),
    expires_at timestamptz,
    last_used_at timestamptz,
    revoked_at timestamptz,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL);
SELECT prism_studio.enable_tenant_isolation('prism_studio.embed_tokens');

ALTER TABLE prism_studio.secrets
    ADD COLUMN kind text NOT NULL DEFAULT 'opaque' CHECK (kind IN ('opaque', 'api-key', 'password', 'token', 'certificate', 'connection-string')),
    ADD COLUMN version integer NOT NULL DEFAULT 1,
    ADD COLUMN updated_at timestamptz;

-- The values of the Data Protection provider: protected with a purpose of the workspace, never in clear and never read back by an API.
CREATE TABLE prism_studio.secret_values (
    workspace_id text NOT NULL,
    name text NOT NULL,
    protected text NOT NULL,
    version integer NOT NULL,
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, name),
    FOREIGN KEY (workspace_id, name) REFERENCES prism_studio.secrets (workspace_id, name) ON DELETE CASCADE);
SELECT prism_studio.enable_tenant_isolation('prism_studio.secret_values');

-- The data keys of Prism-Agents' content at rest, one current for each workspace and purpose, wrapped by Data Protection.
CREATE TABLE prism_studio.content_keys (
    workspace_id text NOT NULL,
    purpose text NOT NULL CHECK (length(purpose) <= 100),
    key_id text NOT NULL CHECK (length(key_id) <= 100),
    protected_key text NOT NULL,
    created_at timestamptz NOT NULL,
    retired_at timestamptz,
    PRIMARY KEY (workspace_id, purpose, key_id));
CREATE UNIQUE INDEX ux_content_keys_current ON prism_studio.content_keys (workspace_id, purpose) WHERE retired_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.content_keys');

-- The host's own (L02, section 9): the Data Protection key ring, shared by every instance, and the keys that sign service tokens.
CREATE TABLE prism_studio.host_data_protection_keys (
    id serial PRIMARY KEY,
    friendly_name text,
    xml text NOT NULL);

CREATE TABLE prism_studio.signing_keys (
    kid text PRIMARY KEY,
    algorithm text NOT NULL DEFAULT 'ES256' CHECK (algorithm = 'ES256'),
    private_key text NOT NULL,
    public_jwk jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    retires_at timestamptz NOT NULL);

-- The order in which a workspace's operations were made, which their times cannot give when two fall in one instant (a fix of T4.5).
ALTER TABLE prism_studio.workspace_operations ADD COLUMN seq bigint GENERATED ALWAYS AS IDENTITY;

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.api_keys, prism_studio.embed_tokens, prism_studio.secret_values, prism_studio.content_keys,
    prism_studio.host_data_protection_keys, prism_studio.signing_keys TO prism_studio_app;
GRANT USAGE, SELECT ON SEQUENCE prism_studio.host_data_protection_keys_id_seq, prism_studio.workspace_operations_seq_seq TO prism_studio_app;
