-- Prism-Agents, schema prism_agents: a tenant's life (WP-3.10; design 02, sections 4.9 and 10; design 09, section 5). Applied by the migration
-- runner as the role prism_agents_owner, in one transaction. Immutable once released (ADR-008): a change is a new script. Expand only.

-- A tenant whose data is deleted keeps its record, marked deleted, as the mark that its deletion completed; its audit chain stays.
ALTER TABLE prism_agents.tenants DROP CONSTRAINT IF EXISTS tenants_status_check;
ALTER TABLE prism_agents.tenants ADD CONSTRAINT tenants_status_check CHECK (status IN ('active', 'suspended', 'deleting', 'deleted'));

-- An operation may be withdrawn (a deletion within its grace period), names what it acts on within the tenant, and carries when it may start and
-- when it must be complete.
ALTER TABLE prism_agents.operations DROP CONSTRAINT IF EXISTS operations_state_check;
ALTER TABLE prism_agents.operations ADD CONSTRAINT operations_state_check CHECK (state IN ('pending', 'running', 'completed', 'failed', 'withdrawn'));
ALTER TABLE prism_agents.operations ADD COLUMN target text;
ALTER TABLE prism_agents.operations ADD COLUMN not_before timestamptz;
ALTER TABLE prism_agents.operations ADD COLUMN deadline timestamptz;
CREATE INDEX operations_open ON prism_agents.operations (kind, requested_at) WHERE state IN ('pending', 'running', 'failed');

-- Retention finds finished root runs by the time they ended, and expired sessions and files by their expiry, each within a tenant.
CREATE INDEX runs_finished ON prism_agents.runs (tenant_id, finished_at) WHERE root_run_id = id AND status IN ('completed', 'failed', 'cancelled');
CREATE INDEX runs_user ON prism_agents.runs (tenant_id, user_id, created_at) WHERE user_id IS NOT NULL;
CREATE INDEX sessions_expires ON prism_agents.sessions (tenant_id, expires_at) WHERE expires_at IS NOT NULL;
CREATE INDEX files_expires ON prism_agents.files (tenant_id, expires_at) WHERE expires_at IS NOT NULL;
CREATE INDEX files_unfinished ON prism_agents.files (tenant_id, created_at) WHERE state = 'writing';

-- Deletes every row a tenant owns, in the caller's session of that tenant, but its record, its operations and its audit chain (design 02,
-- section 10): the tables of design 02, section 4 children first, then every other table of the schema that has a tenant_id, so that a table
-- added later is not forgotten. The record is marked deleted and keeps no name, settings or suspension. Runs with the caller's rights: the
-- policies of each table apply, so it deletes nothing of another tenant. Safe to run again. Returns the number of rows deleted.
CREATE FUNCTION prism_agents.erase_tenant(p_tenant text) RETURNS bigint
LANGUAGE plpgsql AS $fn$
DECLARE
    v_table text;
    v_count bigint;
    v_total bigint := 0;
BEGIN
    IF p_tenant IS NULL OR p_tenant = '' OR p_tenant IS DISTINCT FROM current_setting('prism.tenant_id', true) THEN
        RAISE EXCEPTION 'erase_tenant runs in the session of the tenant it erases.' USING ERRCODE = 'PA409';
    END IF;
    FOREACH v_table IN ARRAY ARRAY['file_chunks', 'files', 'run_context_items', 'run_tool_calls', 'run_steps', 'session_messages', 'runs', 'sessions',
        'quota_usage', 'tenant_quotas', 'tenant_settings']
    LOOP
        EXECUTE format('DELETE FROM prism_agents.%I WHERE tenant_id = $1', v_table) USING p_tenant;
        GET DIAGNOSTICS v_count = ROW_COUNT;
        v_total := v_total + v_count;
    END LOOP;
    FOR v_table IN
        SELECT c.relname FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
        WHERE n.nspname = 'prism_agents' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
          AND c.relname NOT IN ('tenants', 'operations', 'audit_records', 'audit_heads')
        ORDER BY c.relname
    LOOP
        EXECUTE format('DELETE FROM prism_agents.%I WHERE tenant_id = $1', v_table) USING p_tenant;
        GET DIAGNOSTICS v_count = ROW_COUNT;
        v_total := v_total + v_count;
    END LOOP;
    UPDATE prism_agents.tenants SET status = 'deleted', display_name = NULL, settings_version = 0, suspended_at = NULL
    WHERE tenant_id = p_tenant;
    RETURN v_total;
END
$fn$;
REVOKE ALL ON FUNCTION prism_agents.erase_tenant(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION prism_agents.erase_tenant(text) TO prism_agents_app;
