-- Prism-Agents, schema prism_agents: reads across tenants need a role of their own (WP-9.4, finding R-25, the owner's decision of 2026-12-24;
-- design 02, section 7; design 09, sections 4 and 12, T1). Applied by the migration runner as the role prism_agents_owner, in one transaction.
-- Immutable once released (ADR-008): a change is a new script. The role prism_agents_management is created by the migration runner, as the
-- other two are, before the first script runs.

-- Until this script the select policy of every tenant-owned table admitted the scope `management` or `system` to whichever role set
-- `prism.scope`: the runtime role, or SQL injected into one of its statements, could read every tenant's rows by setting it. The scope is now
-- honoured only for a login of prism_agents_management, with which the management reader and the background services that find their work
-- across tenants connect, and for the owner, whose purge and reports read across tenants. The runtime role may still set the setting; it is
-- ignored for it, and its statements see only the rows of the tenant they name.

-- What the management reads need, and nothing else: to enter a session, and to read the runs, the tenants and the quota counters (the start-up
-- sweep, retention, the deletion of tenants, the reconciliation of quotas, and the operator's reads across tenants), and the schema's version,
-- which the start-up check reads. No insert, update or delete: a scope across tenants reads and never writes.
GRANT USAGE ON SCHEMA prism_agents TO prism_agents_management;
GRANT EXECUTE ON PROCEDURE prism_agents.enter_session(text, text) TO prism_agents_management;
GRANT SELECT ON prism_agents.runs, prism_agents.tenants, prism_agents.quota_usage, prism_agents.schema_info TO prism_agents_management;

-- The four policies of a table added from now on (design 02, section 7), with the select policy as below.
CREATE OR REPLACE FUNCTION prism_agents.enable_tenant_policies(table_name text) RETURNS void
LANGUAGE plpgsql AS $fn$
BEGIN
    EXECUTE format('ALTER TABLE prism_agents.%I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE prism_agents.%I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('CREATE POLICY tenant_select ON prism_agents.%I FOR SELECT USING (tenant_id = current_setting(''prism.tenant_id'', true) OR (current_setting(''prism.scope'', true) IN (''management'', ''system'') AND (pg_has_role(current_user, ''prism_agents_management'', ''USAGE'') OR pg_has_role(current_user, ''prism_agents_owner'', ''USAGE''))))', table_name);
    EXECUTE format('CREATE POLICY tenant_insert ON prism_agents.%I FOR INSERT WITH CHECK (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
    EXECUTE format('CREATE POLICY tenant_update ON prism_agents.%I FOR UPDATE USING (tenant_id = current_setting(''prism.tenant_id'', true)) WITH CHECK (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
    EXECUTE format('CREATE POLICY tenant_delete ON prism_agents.%I FOR DELETE USING (tenant_id = current_setting(''prism.tenant_id'', true))', table_name);
END
$fn$;

-- The select policy of every table that has one: the same rule.
DO $policies$
DECLARE
    t text;
BEGIN
    FOR t IN SELECT tablename FROM pg_policies WHERE schemaname = 'prism_agents' AND policyname = 'tenant_select' ORDER BY tablename LOOP
        EXECUTE format('ALTER POLICY tenant_select ON prism_agents.%I USING (tenant_id = current_setting(''prism.tenant_id'', true) OR (current_setting(''prism.scope'', true) IN (''management'', ''system'') AND (pg_has_role(current_user, ''prism_agents_management'', ''USAGE'') OR pg_has_role(current_user, ''prism_agents_owner'', ''USAGE''))))', t);
    END LOOP;
END
$policies$;
