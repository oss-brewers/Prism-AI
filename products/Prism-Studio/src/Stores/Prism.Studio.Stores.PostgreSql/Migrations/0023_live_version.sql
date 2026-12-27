-- 0023_live_version (T9.3; L09, section 3.5; L07, section 1; L02, section 6): the live version a run started on. The runner reads an app's live
-- version once, when a run starts, and its link records the number, so that a run in progress is reported on the version it started with after
-- the app's live version has changed, also after a restart. Older links have no number and are reported on the app's live version.
-- The pending changes of a live version are rows of app_live_history in the state 'pending' (0006), listed in the inbox under st:.

ALTER TABLE prism_studio.run_links ADD COLUMN version integer CHECK (version IS NULL OR version > 0);

CREATE INDEX ix_live_history_app ON prism_studio.app_live_history (workspace_id, app_id, requested_at DESC);
