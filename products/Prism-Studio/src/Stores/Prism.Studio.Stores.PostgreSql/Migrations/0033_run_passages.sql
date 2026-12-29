-- 0033_run_passages (T10.5; L07, section 5): the passages a run's knowledge retrieved, by the number the run's answer cites each under, with the
-- context binding and Prism-RAG's signed handle of each; never a passage's text. The end of a turn reads them to have Prism-RAG attribute the
-- answer's statements. Written by the runtime pack; deleted with the run's other records by retention, and with the workspace.

CREATE TABLE prism_studio.run_passages (
    workspace_id text NOT NULL,
    run_id text NOT NULL CHECK (length(run_id) <= 200),
    number integer NOT NULL CHECK (number > 0),
    binding text NOT NULL CHECK (binding ~ '^[a-z][a-z0-9-]{0,62}$'),
    chunk text NOT NULL CHECK (length(chunk) <= 500),
    ref text CHECK (ref IS NULL OR length(ref) <= 4000),
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, run_id, number));
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_passages');

GRANT SELECT, INSERT, DELETE ON prism_studio.run_passages TO prism_studio_app;
