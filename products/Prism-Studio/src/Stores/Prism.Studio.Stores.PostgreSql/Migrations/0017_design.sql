-- 0017_design (T5.6; L02, section 4): solutions, their designs, each design's draft and its history, releases and the versions publication writes
-- (T6.5), and the gallery's templates. A draft's document is stored as sent; its hash is the server's, of the canonical form (L03, section 1).
-- A row of design_versions is never updated: the database refuses, as it does for published_artefacts. The foreign keys of apps and
-- published_artefacts to these tables come with the packages that link them to real designs (T9.1, T6.5).

CREATE TABLE prism_studio.solutions (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 24),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text CHECK (length(description) <= 2000),
    owner_user_id uuid NOT NULL,
    sharing_scope text NOT NULL DEFAULT 'private' CHECK (sharing_scope IN ('private', 'workspace')),
    tags text[] NOT NULL DEFAULT '{}',
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    updated_by uuid NOT NULL,
    deleted_at timestamptz);
CREATE UNIQUE INDEX ux_solutions_slug ON prism_studio.solutions (workspace_id, slug) WHERE deleted_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.solutions');

CREATE TABLE prism_studio.designs (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    solution_id uuid NOT NULL REFERENCES prism_studio.solutions(id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('agent', 'team', 'flow', 'context')),
    slug text NOT NULL CHECK (slug ~ '^[a-z][a-z0-9]*(-[a-z0-9]+)*$' AND length(slug) <= 36),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    description text CHECK (length(description) <= 2000),
    latest_version integer,
    live_version integer,
    owner_user_id uuid NOT NULL,
    sharing_scope text NOT NULL DEFAULT 'private' CHECK (sharing_scope IN ('private', 'workspace')),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    updated_by uuid NOT NULL,
    deleted_at timestamptz);
CREATE UNIQUE INDEX ux_designs_slug ON prism_studio.designs (solution_id, slug) WHERE deleted_at IS NULL;
CREATE INDEX ix_designs_solution ON prism_studio.designs (workspace_id, solution_id) WHERE deleted_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.designs');

CREATE TABLE prism_studio.drafts (
    design_id uuid PRIMARY KEY REFERENCES prism_studio.designs(id) ON DELETE CASCADE,
    workspace_id text NOT NULL,
    document jsonb NOT NULL,
    document_hash text NOT NULL CHECK (length(document_hash) = 64),
    revision bigint NOT NULL DEFAULT 1,
    updated_by uuid NOT NULL,
    updated_at timestamptz NOT NULL,
    lock_holder uuid,
    lock_until timestamptz,
    findings jsonb,
    findings_hash text);
SELECT prism_studio.enable_tenant_isolation('prism_studio.drafts');

-- At most one row a minute for each design (the save that crosses the minute), kept for 30 days.
CREATE TABLE prism_studio.draft_history (
    design_id uuid NOT NULL REFERENCES prism_studio.designs(id) ON DELETE CASCADE,
    revision bigint NOT NULL,
    workspace_id text NOT NULL,
    document jsonb NOT NULL,
    document_hash text NOT NULL,
    saved_by uuid NOT NULL,
    saved_at timestamptz NOT NULL,
    PRIMARY KEY (design_id, revision));
CREATE INDEX ix_draft_history_age ON prism_studio.draft_history (saved_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.draft_history');

CREATE TABLE prism_studio.releases (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    solution_id uuid NOT NULL REFERENCES prism_studio.solutions(id),
    number integer NOT NULL,
    notes text CHECK (length(notes) <= 4000),
    published_by uuid NOT NULL,
    published_at timestamptz NOT NULL,
    UNIQUE (solution_id, number));
SELECT prism_studio.enable_tenant_isolation('prism_studio.releases');

CREATE TABLE prism_studio.design_versions (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    design_id uuid NOT NULL REFERENCES prism_studio.designs(id),
    number integer NOT NULL CHECK (number > 0),
    document jsonb NOT NULL,
    document_hash text NOT NULL,
    notes text CHECK (length(notes) <= 4000),
    pins jsonb NOT NULL,
    artefacts jsonb NOT NULL,
    policy_version integer NOT NULL,
    studio_version text NOT NULL,
    release_id uuid REFERENCES prism_studio.releases(id),
    published_by uuid NOT NULL,
    published_at timestamptz NOT NULL,
    UNIQUE (design_id, number));
CREATE INDEX ix_versions_hash ON prism_studio.design_versions (design_id, document_hash);
SELECT prism_studio.enable_tenant_isolation('prism_studio.design_versions');

CREATE FUNCTION prism_studio.refuse_update() RETURNS trigger LANGUAGE plpgsql AS
$$ BEGIN RAISE EXCEPTION 'rows of % are immutable', TG_TABLE_NAME USING ERRCODE = 'restrict_violation'; END $$;
CREATE TRIGGER immutable BEFORE UPDATE ON prism_studio.design_versions FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_update();

-- Built-in templates have no workspace and are visible to all; a workspace's own carry its id.
CREATE TABLE prism_studio.solution_templates (
    id uuid PRIMARY KEY,
    workspace_id text,
    slug text NOT NULL,
    name text NOT NULL,
    category text NOT NULL,
    description text,
    requires text[] NOT NULL DEFAULT '{}',
    package jsonb NOT NULL,
    created_at timestamptz NOT NULL);
CREATE UNIQUE INDEX ux_solution_templates_slug ON prism_studio.solution_templates (coalesce(workspace_id, ''), slug);
ALTER TABLE prism_studio.solution_templates ENABLE ROW LEVEL SECURITY;
ALTER TABLE prism_studio.solution_templates FORCE ROW LEVEL SECURITY;
CREATE POLICY templates_visible ON prism_studio.solution_templates
    USING (workspace_id IS NULL OR workspace_id = prism_studio.current_workspace() OR prism_studio.is_system())
    WITH CHECK (workspace_id = prism_studio.current_workspace() OR prism_studio.is_system());

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.solutions, prism_studio.designs, prism_studio.drafts, prism_studio.draft_history,
    prism_studio.releases, prism_studio.solution_templates TO prism_studio_app;
GRANT SELECT, INSERT ON prism_studio.design_versions TO prism_studio_app;
