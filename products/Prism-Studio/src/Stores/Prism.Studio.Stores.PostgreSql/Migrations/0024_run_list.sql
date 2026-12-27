-- 0024_run_list (T11.1; L02, section 10; L09, section 3.3): the run list's other filters on their own indexes. The workspace's newest runs
-- (the list without a filter, and a page after a cursor), those that ended with a status, those of one version of a design, and those within a
-- range of cost; by app, design and starter the indexes of 0006 serve. Each is created on every partition of run_links, now and to come.

CREATE INDEX ix_runs_recent ON prism_studio.run_links (workspace_id, started_at DESC, run_id DESC);
CREATE INDEX ix_runs_status ON prism_studio.run_links (workspace_id, final_status, started_at DESC);
CREATE INDEX ix_runs_version ON prism_studio.run_links (workspace_id, design_version_id, started_at DESC) WHERE design_version_id IS NOT NULL;
CREATE INDEX ix_runs_cost ON prism_studio.run_links (workspace_id, cost) WHERE cost IS NOT NULL;
