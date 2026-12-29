-- 0005_runtime (T2.7; L02, section 7): the runtime pack's effect ledger, and the timers of the delay node until Prism AI Workflow ships a timer
-- service (STU-DEP-1).

CREATE TABLE prism_studio.run_effects (
    workspace_id text NOT NULL,
    run_id text NOT NULL,
    key text NOT NULL CHECK (length(key) BETWEEN 1 AND 400),
    state text NOT NULL CHECK (state IN ('begun', 'completed')),
    begun_at timestamptz NOT NULL,
    completed_at timestamptz,
    PRIMARY KEY (workspace_id, run_id, key));
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_effects');

CREATE TABLE prism_studio.runtime_timers (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    instance_id text NOT NULL,
    node_id text NOT NULL,
    step integer NOT NULL,
    due_at timestamptz NOT NULL,
    fired_at timestamptz,
    UNIQUE (workspace_id, instance_id, node_id, step));
CREATE INDEX ix_timers_due ON prism_studio.runtime_timers (due_at) WHERE fired_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.runtime_timers');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.run_effects, prism_studio.runtime_timers TO prism_studio_app;
