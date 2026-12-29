-- 0029_retention_privacy (T11.6; L11, section 3; L02, section 8; L06, sections 6 and 7.1): how long a workspace keeps its uploads, its draft
-- history, its webhook calls and its published versions that nothing refers to, beside its runs, sessions and transcripts; the monthly
-- partitions dropped once every row in them is older than the longest retention the deployment allows; and a person's requests to export or
-- delete their data, each an operation that resumes, with what each part removed or exported.

ALTER TABLE prism_studio.workspace_retention
    ADD COLUMN uploads_days integer CHECK (uploads_days IS NULL OR uploads_days > 0),
    ADD COLUMN draft_history_days integer CHECK (draft_history_days IS NULL OR draft_history_days > 0),
    ADD COLUMN webhook_calls_days integer CHECK (webhook_calls_days IS NULL OR webhook_calls_days > 0),
    ADD COLUMN versions_days integer CHECK (versions_days IS NULL OR versions_days > 0);

-- Drops the monthly partitions of a table whose whole month ends on or before a date; the number dropped. It runs as the schema's owner, as
-- create_month_partitions does, because only a table's owner may drop it and the application role owns none.
CREATE FUNCTION prism_studio.drop_month_partitions(parent text, before date) RETURNS integer
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog, prism_studio AS $$
DECLARE
    child record;
    month date;
    dropped integer := 0;
BEGIN
    FOR child IN
        SELECT c.relname FROM pg_inherits i
        JOIN pg_class c ON c.oid = i.inhrelid
        JOIN pg_class p ON p.oid = i.inhparent
        JOIN pg_namespace n ON n.oid = p.relnamespace
        WHERE n.nspname = 'prism_studio' AND p.relname = parent AND c.relname ~ ('^' || parent || '_[0-9]{6}$')
    LOOP
        month := to_date(right(child.relname, 6), 'YYYYMM');
        IF (month + interval '1 month')::date <= before THEN
            EXECUTE format('DROP TABLE prism_studio.%I', child.relname);
            dropped := dropped + 1;
        END IF;
    END LOOP;
    RETURN dropped;
END $$;
REVOKE EXECUTE ON FUNCTION prism_studio.drop_month_partitions(text, date) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_studio.drop_month_partitions(text, date) TO prism_studio_app;

CREATE TABLE prism_studio.privacy_requests (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    subject text NOT NULL CHECK (length(subject) BETWEEN 1 AND 200),
    kind text NOT NULL CHECK (kind IN ('export', 'delete')),
    state text NOT NULL CHECK (state IN ('queued', 'running', 'succeeded', 'failed')),
    report jsonb NOT NULL DEFAULT '[]',
    export jsonb,
    error text CHECK (error IS NULL OR length(error) <= 1000),
    requested_by text NOT NULL,
    created_at timestamptz NOT NULL,
    completed_at timestamptz);
CREATE INDEX ix_privacy_requests_workspace ON prism_studio.privacy_requests (workspace_id, created_at DESC);
SELECT prism_studio.enable_tenant_isolation('prism_studio.privacy_requests');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.privacy_requests TO prism_studio_app;
