-- 0034_run_blobs (T7.5's open item; L05, section 4.2): the files of runs, kept durably. A value of a flow's state over 64 KiB
-- (runs/<run>/variables/<hash>.json) and a document a node generated (files/<run>/<node>/<step>/<call>/<name>) are rows here, by workspace, run
-- and key, with their bytes in the row as every blob of Studio's is (STU-PLT-2: PostgreSQL and nothing else). Written and read by the runtime
-- pack; deleted with the run's other records by retention and by a person's erasure, and with the workspace.

CREATE TABLE prism_studio.run_blobs (
    workspace_id text NOT NULL,
    run_id text NOT NULL CHECK (length(run_id) <= 200),
    key text NOT NULL CHECK (length(key) BETWEEN 1 AND 1000),
    media_type text NOT NULL CHECK (length(media_type) BETWEEN 1 AND 200),
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    content bytea NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, run_id, key));
CREATE INDEX ix_run_blobs_created ON prism_studio.run_blobs (workspace_id, created_at);
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_blobs');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.run_blobs TO prism_studio_app;
