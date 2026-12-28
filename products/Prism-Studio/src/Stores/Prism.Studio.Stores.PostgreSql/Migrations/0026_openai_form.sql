-- 0026_openai_form (T9.5; L07, section 9; L08, section 1.2): the OpenAI form at /openai/v1, which a program written for OpenAI's interface calls
-- with a key and no workspace in its address. A key's lookup prefix is unique across workspaces, so the workspace is the one whose key has that
-- prefix; the key itself is then checked in that workspace as on every other route. The kinds a2a and agui are reserved for the Agent-to-Agent
-- and AG-UI protocols, which version 1.0 does not build: the schema takes them and the API refuses them.

ALTER TABLE prism_studio.apps DROP CONSTRAINT apps_kind_check;
ALTER TABLE prism_studio.apps ADD CONSTRAINT apps_kind_check
    CHECK (kind IN ('chat', 'api', 'schedule', 'webhook', 'channel', 'search', 'a2a', 'agui'));

-- The workspace of an API key's lookup prefix, across workspaces; null when no key that is neither revoked nor expired has it. It answers the
-- workspace alone: the key's hash is compared in that workspace, under its row-level security.
CREATE FUNCTION prism_studio.api_key_workspace(key_prefix text) RETURNS text
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
    found text;
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        SELECT k.workspace_id INTO found FROM api_keys k
         WHERE k.prefix = key_prefix AND k.revoked_at IS NULL AND (k.expires_at IS NULL OR k.expires_at > now());
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
    RETURN found;
END $$;

REVOKE EXECUTE ON FUNCTION prism_studio.api_key_workspace(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_studio.api_key_workspace(text) TO prism_studio_app;
