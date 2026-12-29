-- 0032_run_children (T11.3 follow-up; design 09, section 2.3): the runs a run started, as its follower sees them in agent.delegated, so that what a
-- team's member or a flow's agent node spent is counted under the app, the design and the version of the run that started it. A child run has no
-- link of its own; this table names its parent, and the parent's link, or its parent's, holds the facts.

CREATE TABLE prism_studio.run_children (
    workspace_id text NOT NULL,
    child_run_id text NOT NULL CHECK (length(child_run_id) BETWEEN 1 AND 200),
    run_id text NOT NULL CHECK (length(run_id) BETWEEN 1 AND 200),
    created_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, child_run_id));
CREATE INDEX ix_run_children_run ON prism_studio.run_children (workspace_id, run_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.run_children');
