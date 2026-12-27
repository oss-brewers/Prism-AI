-- 0015_members (T4.2; L08, sections 2 and 3.2; L02, section 3): invitations to a workspace by email, the roles directory groups hold in a
-- workspace, and the two functions that read a person's memberships across workspaces. workspace_members keeps its user without a foreign key
-- to users: single mode's implicit owner is no account (L08, section 2).

CREATE TABLE prism_studio.invitations (
    id uuid PRIMARY KEY,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    email citext NOT NULL CHECK (length(email) BETWEEN 3 AND 254),
    role text NOT NULL CHECK (role IN ('viewer', 'builder', 'admin')),
    token_hash varchar(64) NOT NULL,
    invited_by uuid NOT NULL,
    invited_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    accepted_at timestamptz,
    accepted_by uuid,
    revoked_at timestamptz);
CREATE UNIQUE INDEX ux_invitations_token ON prism_studio.invitations (token_hash);
CREATE UNIQUE INDEX ux_invitations_pending ON prism_studio.invitations (workspace_id, email) WHERE accepted_at IS NULL AND revoked_at IS NULL;
SELECT prism_studio.enable_tenant_isolation('prism_studio.invitations');

-- A directory group's role in a workspace: its members hold it there, the strongest of their roles winning (L08, section 3.2).
CREATE TABLE prism_studio.group_workspace_roles (
    group_id uuid NOT NULL REFERENCES prism_studio.groups(id) ON DELETE CASCADE,
    workspace_id text NOT NULL REFERENCES prism_studio.workspaces(id) ON DELETE CASCADE,
    role text NOT NULL CHECK (role IN ('viewer', 'builder', 'admin')),
    granted_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (group_id, workspace_id));
CREATE INDEX ix_group_roles_workspace ON prism_studio.group_workspace_roles (workspace_id);
SELECT prism_studio.enable_tenant_isolation('prism_studio.group_workspace_roles');

GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.invitations, prism_studio.group_workspace_roles TO prism_studio_app;

-- The rank of a role, to choose the strongest.
CREATE FUNCTION prism_studio.role_rank(role text) RETURNS integer
    LANGUAGE sql IMMUTABLE AS $$ SELECT CASE role WHEN 'owner' THEN 4 WHEN 'admin' THEN 3 WHEN 'builder' THEN 2 WHEN 'viewer' THEN 1 ELSE 0 END $$;

-- A person's workspaces with their strongest role in each, directly or through a directory group, and the workspace's name and state. It reads
-- across workspaces for one person, which forced row-level security refuses even to the owner, so it opens the system scope for its own query
-- and restores the transaction's setting after it; it answers only that person's rows.
CREATE FUNCTION prism_studio.memberships_of(person uuid)
    RETURNS TABLE (workspace_id text, name text, state text, role text)
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        RETURN QUERY
        SELECT w.id, w.name, w.state, r.role
          FROM (SELECT DISTINCT ON (roles.workspace_id) roles.workspace_id, roles.role
                  FROM (SELECT m.workspace_id, m.role FROM workspace_members m WHERE m.user_id = person
                        UNION ALL
                        SELECT g.workspace_id, g.role FROM group_workspace_roles g JOIN group_members gm ON gm.group_id = g.group_id
                         WHERE gm.user_id = person) roles
                 ORDER BY roles.workspace_id, role_rank(roles.role) DESC) r
          JOIN workspaces w ON w.id = r.workspace_id;
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;

-- A person's strongest role in one workspace, or null when they are not a member.
CREATE FUNCTION prism_studio.role_of(person uuid, workspace text) RETURNS text
    LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
    SELECT m.role FROM memberships_of(person) m WHERE m.workspace_id = workspace
$$;

-- The pending invitation a token names, across workspaces, for the person registering or accepting it.
CREATE FUNCTION prism_studio.invitation_by_token(hash text)
    RETURNS TABLE (id uuid, workspace_id text, email citext, role text, expires_at timestamptz)
    LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = prism_studio, pg_temp AS $$
DECLARE
    previous text := coalesce(current_setting('prism.system_scope', true), '');
BEGIN
    PERFORM set_config('prism.system_scope', 'on', true);
    BEGIN
        RETURN QUERY
        SELECT i.id, i.workspace_id, i.email, i.role, i.expires_at FROM invitations i
         WHERE i.token_hash = hash AND i.accepted_at IS NULL AND i.revoked_at IS NULL;
    EXCEPTION WHEN OTHERS THEN
        PERFORM set_config('prism.system_scope', previous, true);
        RAISE;
    END;
    PERFORM set_config('prism.system_scope', previous, true);
END $$;

REVOKE EXECUTE ON FUNCTION prism_studio.memberships_of(uuid), prism_studio.role_of(uuid, text), prism_studio.invitation_by_token(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_studio.memberships_of(uuid), prism_studio.role_of(uuid, text), prism_studio.invitation_by_token(text) TO prism_studio_app;
