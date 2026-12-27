-- 0018_pending_changes (T6.6; L09, section 3.4): Studio's own pending changes. Where the workspace's publishing rules ask for a second person, a
-- publication is stored here, listed in the inbox under st:, and applied by the decision of an approver who is not the publisher.

CREATE TABLE prism_studio.pending_changes (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('publication')),
    solution text NOT NULL,
    design text NOT NULL,
    request jsonb NOT NULL,
    requested_by text NOT NULL,
    requested_at timestamptz NOT NULL,
    decision text CHECK (decision IN ('approved', 'rejected')),
    decided_by text,
    decided_at timestamptz,
    comment text CHECK (comment IS NULL OR length(comment) <= 2000),
    outcome jsonb);
CREATE INDEX ix_pending_open ON prism_studio.pending_changes (workspace_id, requested_at) WHERE decision IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.pending_changes');

GRANT SELECT, INSERT, UPDATE ON prism_studio.pending_changes TO prism_studio_app;
