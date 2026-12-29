-- 0002_artefacts (T1.3; L02, section 4; L05, section 2): the hand-over between design time and run time, and content-addressed blobs.

-- A published plan: immutable, keyed by workspace, kind, name and version. The foreign key to design_versions is added with that table (T5.6).
CREATE TABLE prism_studio.published_artefacts (
    workspace_id text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('agent', 'workflow')),
    name text NOT NULL CHECK (length(name) <= 64 AND name ~ '^[a-z][a-z0-9-]*$'),
    version text NOT NULL CHECK (length(version) <= 96),
    schema text NOT NULL,
    content bytea NOT NULL,
    content_hash text NOT NULL CHECK (length(content_hash) = 64),
    design_version_id uuid,
    published_at timestamptz NOT NULL,
    test_expires_at timestamptz,
    PRIMARY KEY (workspace_id, kind, name, version));
CREATE INDEX ix_artefacts_expiry ON prism_studio.published_artefacts (test_expires_at) WHERE test_expires_at IS NOT NULL;
CREATE INDEX ix_artefacts_version ON prism_studio.published_artefacts (design_version_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.published_artefacts');

-- An artefact never changes: its version is its content's hash (an agent) or a number a publication held the lock for (a workflow). Only a
-- test artefact's expiry may be cleared, which happens when a test of an unchanged agent finds the published one.
CREATE FUNCTION prism_studio.refuse_artefact_change() RETURNS trigger
    LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.workspace_id IS DISTINCT FROM OLD.workspace_id OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.name IS DISTINCT FROM OLD.name
       OR NEW.version IS DISTINCT FROM OLD.version OR NEW.schema IS DISTINCT FROM OLD.schema OR NEW.content IS DISTINCT FROM OLD.content
       OR NEW.content_hash IS DISTINCT FROM OLD.content_hash OR NEW.published_at IS DISTINCT FROM OLD.published_at
       OR (NEW.design_version_id IS DISTINCT FROM OLD.design_version_id AND OLD.design_version_id IS NOT NULL)
       OR (NEW.test_expires_at IS NOT NULL AND NEW.test_expires_at IS DISTINCT FROM OLD.test_expires_at) THEN
        RAISE EXCEPTION 'A published artefact never changes (% % %).', OLD.kind, OLD.name, OLD.version USING ERRCODE = 'P0001';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER published_artefacts_immutable BEFORE UPDATE ON prism_studio.published_artefacts
    FOR EACH ROW EXECUTE FUNCTION prism_studio.refuse_artefact_change();

-- Content-addressed blobs (L02, section 5): skill files, attachments, samples. The bytes are kept in PostgreSQL, so that Studio needs
-- nothing else (STU-PLT-2).
CREATE TABLE prism_studio.blobs (
    workspace_id text NOT NULL,
    hash text NOT NULL CHECK (length(hash) = 64),
    size_bytes bigint NOT NULL,
    media_type text NOT NULL,
    content bytea NOT NULL,
    reference_count integer NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, hash));
SELECT prism_studio.enable_tenant_isolation('prism_studio.blobs');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.published_artefacts, prism_studio.blobs TO prism_studio_app;
