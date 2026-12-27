-- 0020_skills (T8.4; L02, section 5): a workspace's skills, each a versioned folder. A version is the SHA-256 of its list of files (path and blob
-- hash, sorted by path), so that importing the same folder twice gives one version; it also has a number for people, in the order versions
-- were first imported. The files' bytes and the list itself are content-addressed blobs (0002), counted by reference_count: a version takes
-- one reference to each distinct blob it holds, and gives it back when it is deleted, which deletes a blob nothing else refers to.

CREATE TABLE prism_studio.skills (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    slug text NOT NULL CHECK (length(slug) <= 64 AND slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),
    description text NOT NULL CHECK (length(description) BETWEEN 1 AND 1024),
    latest_version text CHECK (length(latest_version) = 64),
    latest_number integer NOT NULL DEFAULT 0 CHECK (latest_number >= 0),
    owner_user_id text NOT NULL,
    sharing_scope text NOT NULL DEFAULT 'workspace' CHECK (sharing_scope IN ('workspace')),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, slug));
SELECT prism_studio.enable_tenant_isolation('prism_studio.skills');

CREATE TABLE prism_studio.skill_versions (
    skill_id uuid NOT NULL REFERENCES prism_studio.skills(id) ON DELETE CASCADE,
    version text NOT NULL CHECK (length(version) = 64),
    workspace_id text NOT NULL,
    number integer NOT NULL CHECK (number >= 1),
    label text CHECK (length(label) <= 100),
    front_matter jsonb NOT NULL,
    has_scripts boolean NOT NULL,
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (skill_id, version),
    UNIQUE (skill_id, number));
SELECT prism_studio.enable_tenant_isolation('prism_studio.skill_versions');

CREATE TABLE prism_studio.skill_files (
    skill_id uuid NOT NULL,
    version text NOT NULL,
    path text NOT NULL CHECK (length(path) BETWEEN 1 AND 400 AND path !~ '(^|/)\.\.?(/|$)' AND path !~ '^/' AND path !~ '\\'),
    workspace_id text NOT NULL,
    role text NOT NULL CHECK (role IN ('skill', 'resource', 'script')),
    blob_hash text NOT NULL CHECK (length(blob_hash) = 64),
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    media_type text NOT NULL,
    PRIMARY KEY (skill_id, version, path),
    FOREIGN KEY (skill_id, version) REFERENCES prism_studio.skill_versions(skill_id, version) ON DELETE CASCADE);
SELECT prism_studio.enable_tenant_isolation('prism_studio.skill_files');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.skills, prism_studio.skill_versions, prism_studio.skill_files TO prism_studio_app;
