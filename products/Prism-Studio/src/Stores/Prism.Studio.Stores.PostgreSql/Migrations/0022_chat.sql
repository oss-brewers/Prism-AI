-- 0022_chat (T9.1; L02, sections 6 and 8; L07, sections 2 and 3): what the chat app's back end keeps beside the sessions and transcript of T3.1.
-- A session is pinned or not, and its title is its user's or made after the first turn; an answer carries the follow-up questions suggested
-- after it; a chat's attachments are uploaded as blobs, are their uploader's for one app, and belong to the session of the first turn that
-- names them; and a workspace keeps sessions for as long as its retention says, which the routes of T11.6 set.

ALTER TABLE prism_studio.sessions
    ADD COLUMN pinned boolean NOT NULL DEFAULT false,
    ADD COLUMN title_by_user boolean NOT NULL DEFAULT false;

ALTER TABLE prism_studio.messages ADD COLUMN suggestions jsonb;

-- Moved from the Conversations module apart from app_id: a file is its uploader's (a user or a visitor) for one app, unbound until a turn
-- names it, and then its session's alone. Its bytes are a content-addressed blob, counted by reference.
CREATE TABLE prism_studio.attachments (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    session_id uuid,
    user_id uuid,
    visitor_id text,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 255),
    media_type text NOT NULL,
    size_bytes bigint NOT NULL CHECK (size_bytes > 0),
    blob_hash text NOT NULL CHECK (length(blob_hash) = 64),
    created_at timestamptz NOT NULL,
    CHECK ((user_id IS NULL) <> (visitor_id IS NULL)));
CREATE INDEX ix_attachments_session ON prism_studio.attachments (workspace_id, session_id) WHERE session_id IS NOT NULL;
CREATE INDEX ix_attachments_unbound ON prism_studio.attachments (workspace_id, created_at) WHERE session_id IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.attachments');

-- How long a workspace keeps what its runs leave behind, in days; null keeps it until it is deleted (design 12, section 6.12). The retention
-- job of the apps role reads sessions_days.
CREATE TABLE prism_studio.workspace_retention (
    workspace_id text PRIMARY KEY REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    runs_days integer CHECK (runs_days IS NULL OR runs_days > 0),
    sessions_days integer CHECK (sessions_days IS NULL OR sessions_days > 0),
    transcripts_days integer CHECK (transcripts_days IS NULL OR transcripts_days > 0),
    updated_at timestamptz NOT NULL);
SELECT prism_studio.enable_tenant_isolation('prism_studio.workspace_retention');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.attachments, prism_studio.workspace_retention TO prism_studio_app;
