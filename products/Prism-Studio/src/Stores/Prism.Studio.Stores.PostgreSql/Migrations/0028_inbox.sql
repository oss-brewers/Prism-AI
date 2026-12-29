-- 0028_inbox (T11.2; design 09, section 2.2; L09, sections 3.4 and 5): the inbox's notifications and each person's choice of email for them.
-- The inbox copies no item: a notification names an item by its inbox identifier and holds a title without the request's content. A row is
-- written once for an item and a person; done_at is set when the item no longer waits, read_at when the person has seen it.

CREATE TABLE prism_studio.notifications (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    user_id uuid NOT NULL,
    item_id text NOT NULL CHECK (length(item_id) BETWEEN 1 AND 1024),
    run_id text NOT NULL CHECK (length(run_id) BETWEEN 1 AND 128),
    kind text NOT NULL CHECK (kind IN ('toolApproval', 'stepApproval', 'question')),
    title text NOT NULL CHECK (length(title) <= 200),
    created_at timestamptz NOT NULL,
    read_at timestamptz,
    done_at timestamptz,
    UNIQUE (workspace_id, user_id, item_id));
CREATE INDEX ix_notifications_person ON prism_studio.notifications (workspace_id, user_id, created_at DESC);
CREATE INDEX ix_notifications_run ON prism_studio.notifications (workspace_id, run_id) WHERE done_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.notifications');

CREATE TABLE prism_studio.notification_settings (
    workspace_id text NOT NULL,
    user_id uuid NOT NULL,
    email boolean NOT NULL DEFAULT true,
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, user_id));
SELECT prism_studio.enable_tenant_isolation('prism_studio.notification_settings');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.notifications, prism_studio.notification_settings TO prism_studio_app;
