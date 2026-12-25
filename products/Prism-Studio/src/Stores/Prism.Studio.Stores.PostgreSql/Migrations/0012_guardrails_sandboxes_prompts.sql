-- 0012_guardrails_sandboxes_prompts (T8.5; L02, section 5): a workspace's guardrail choices, sandbox profiles and prompts, each a named item that a
-- design refers to and a publication pins by its registration hash or version.

CREATE TABLE prism_studio.guardrail_choices (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    guardrail text NOT NULL CHECK (length(guardrail) BETWEEN 1 AND 100),
    stage text NOT NULL CHECK (stage IN ('input', 'toolCall', 'output')),
    settings jsonb NOT NULL DEFAULT '{}',
    on_finding text NOT NULL DEFAULT 'block' CHECK (on_finding IN ('block', 'change', 'escalate')),
    escalate_to text[] NOT NULL DEFAULT '{}',
    required boolean NOT NULL DEFAULT false,
    registration_hash text NOT NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.guardrail_choices');

CREATE TABLE prism_studio.sandbox_profiles (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    isolation text NOT NULL CHECK (isolation IN ('SharedKernel', 'UserSpaceKernel', 'VirtualMachine')),
    limits jsonb NOT NULL DEFAULT '{}',
    allowed_destinations text[] NOT NULL DEFAULT '{}',
    idle_limit_seconds integer NOT NULL DEFAULT 300 CHECK (idle_limit_seconds BETWEEN 1 AND 86400),
    registration_hash text NOT NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.sandbox_profiles');

CREATE TABLE prism_studio.prompts (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9-]{0,62}$'),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text CHECK (description IS NULL OR length(description) <= 500),
    latest_version integer NOT NULL DEFAULT 0,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.prompts');

CREATE TABLE prism_studio.prompt_versions (
    workspace_id text NOT NULL,
    prompt_id uuid NOT NULL REFERENCES prism_studio.prompts(id) ON DELETE CASCADE,
    number integer NOT NULL CHECK (number >= 1),
    text text NOT NULL CHECK (length(text) BETWEEN 1 AND 100000),
    variables text[] NOT NULL DEFAULT '{}',
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (prompt_id, number));
SELECT prism_studio.enable_tenant_isolation('prism_studio.prompt_versions');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.guardrail_choices, prism_studio.sandbox_profiles, prism_studio.prompts, prism_studio.prompt_versions
    TO prism_studio_app;
