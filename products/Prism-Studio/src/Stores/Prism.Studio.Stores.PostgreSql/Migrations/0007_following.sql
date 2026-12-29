-- 0007_following (T3.4; L02, section 8; L07, section 6): the apps role keeps the monthly partitions of messages and run_links two months ahead,
-- and counts the streams of a chat run that is cancelled when its user leaves.

-- The partition function runs as the schema's owner, so that the application role, which cannot create tables, can call it and nothing else of
-- the kind.
ALTER FUNCTION prism_studio.create_month_partitions(text, date, integer) SECURITY DEFINER SET search_path = pg_catalog, prism_studio;
GRANT EXECUTE ON FUNCTION prism_studio.create_month_partitions(text, date, integer) TO prism_studio_app;

-- The open streams of a run whose app cancels on leave, on any instance: left_at is set when the last one closes and cleared when one opens.
CREATE TABLE prism_studio.run_watch (
    workspace_id text NOT NULL,
    run_id text NOT NULL,
    app_id uuid NOT NULL,
    streams integer NOT NULL DEFAULT 0 CHECK (streams >= 0),
    left_at timestamptz,
    PRIMARY KEY (workspace_id, run_id));
CREATE INDEX ix_run_watch_left ON prism_studio.run_watch (left_at) WHERE left_at IS NOT NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_watch');
