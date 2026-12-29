-- 0027_channels (T9.6; L02, section 6; L07, section 10): the channels of apps on chat platforms and the platforms' conversations, moved from
-- Prism-RAG's Channels module apart from what answers: a channel serves one app of kind 'channel', whose runs answer it. A channel's secret
-- settings are a secret of the workspace (secret_name), written through the secret writer and never kept here. Where its connection stands
-- is kept with it, for a platform whose connection the role 'channels' holds. A conversation of a platform is one session of the app.

CREATE TABLE prism_studio.channels (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    app_id uuid NOT NULL REFERENCES prism_studio.apps(id) ON DELETE CASCADE,
    platform text NOT NULL CHECK (length(platform) BETWEEN 1 AND 64),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 128),
    settings jsonb NOT NULL DEFAULT '{}',
    secret_name text,
    secret_settings text[] NOT NULL DEFAULT '{}',
    enabled boolean NOT NULL DEFAULT false,
    group_mode text NOT NULL DEFAULT 'mention' CHECK (group_mode IN ('mention', 'all')),
    identity text NOT NULL DEFAULT 'visitor' CHECK (identity IN ('visitor', 'directory')),
    runtime_state text NOT NULL DEFAULT 'idle' CHECK (runtime_state IN ('idle', 'connected', 'reconnecting', 'failed')),
    runtime_error text,
    runtime_connected_at timestamptz,
    runtime_next_attempt_at timestamptz,
    runtime_updated_at timestamptz NOT NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (workspace_id, name));
CREATE INDEX ix_channels_app ON prism_studio.channels (workspace_id, app_id);
CREATE INDEX ix_channels_enabled ON prism_studio.channels (platform) WHERE enabled;
SELECT prism_studio.enable_tenant_isolation('prism_studio.channels');

-- A conversation of a platform (a chat, a group, a thread) and the session of the app that answers it.
CREATE TABLE prism_studio.channel_conversations (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL,
    channel_id uuid NOT NULL REFERENCES prism_studio.channels(id) ON DELETE CASCADE,
    conversation_key text NOT NULL CHECK (length(conversation_key) BETWEEN 1 AND 512),
    session_id uuid REFERENCES prism_studio.sessions(id) ON DELETE SET NULL,
    created_at timestamptz NOT NULL,
    last_message_at timestamptz NOT NULL,
    UNIQUE (channel_id, conversation_key));
SELECT prism_studio.enable_tenant_isolation('prism_studio.channel_conversations');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.channels, prism_studio.channel_conversations TO prism_studio_app;

-- A platform's webhook names its channel by its identifier only: the channel's workspace, across workspaces, without opening a system scope
-- for every call a platform makes.
CREATE FUNCTION prism_studio.channel_workspace(channel uuid) RETURNS text
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
    found text;
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    SELECT c.workspace_id INTO found FROM channels c WHERE c.id = channel AND c.enabled;
    PERFORM set_config('prism.system_scope', previous, true);
    RETURN found;
END $$;
REVOKE EXECUTE ON FUNCTION prism_studio.channel_workspace(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_studio.channel_workspace(uuid) TO prism_studio_app;

-- The enabled channels of every workspace, for the role 'channels', which holds the connections of the platforms that need one.
CREATE FUNCTION prism_studio.enabled_channels() RETURNS TABLE (id uuid, workspace_id text, platform text)
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    RETURN QUERY SELECT c.id, c.workspace_id, c.platform FROM channels c WHERE c.enabled ORDER BY c.id;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;
REVOKE EXECUTE ON FUNCTION prism_studio.enabled_channels() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_studio.enabled_channels() TO prism_studio_app;
