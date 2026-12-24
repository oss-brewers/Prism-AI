-- Prism-Agents, schema prism_agents: the purge of audit records past their retention, which leaves each tenant's anchor (WP-3.8; design 09,
-- section 8.2; design 02, section 10). Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once
-- released (ADR-008): a change is a new script. Expand only: two functions, which only the owner role may run.

-- Removes a tenant's audit records written before a time, and writes the tenant's anchor in audit_heads: the sequence and the hash of the last
-- record removed, from which verification starts. Every record up to that sequence goes, whatever its own time, so that what is left is a whole
-- chain that links to the anchor. The tenant's head is locked first, as an append locks it. Only the owner role may run it: the trigger of
-- audit_records refuses a delete to every other role, and the runtime role is not granted the function. Returns the anchor and the number of
-- records removed, or no row when no record is older than the time.
CREATE FUNCTION prism_agents.purge_audit(p_tenant text, p_before timestamptz)
RETURNS TABLE (anchor_sequence bigint, anchor_hash bytea, removed bigint)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_sequence bigint;
    v_hash bytea;
    v_removed bigint;
BEGIN
    PERFORM set_config('prism.tenant_id', p_tenant, true);
    PERFORM set_config('prism.scope', 'tenant', true);
    PERFORM 1 FROM prism_agents.audit_heads h WHERE h.tenant_id = p_tenant FOR UPDATE;
    SELECT max(r.sequence) INTO v_sequence FROM prism_agents.audit_records r WHERE r.tenant_id = p_tenant AND r.at < p_before;
    IF v_sequence IS NULL THEN
        RETURN;
    END IF;
    SELECT r.hash INTO v_hash FROM prism_agents.audit_records r WHERE r.tenant_id = p_tenant AND r.sequence = v_sequence;
    DELETE FROM prism_agents.audit_records r WHERE r.tenant_id = p_tenant AND r.sequence <= v_sequence;
    GET DIAGNOSTICS v_removed = ROW_COUNT;
    UPDATE prism_agents.audit_heads h SET anchor_sequence = v_sequence, anchor_hash = v_hash, anchor_at = clock_timestamp()
    WHERE h.tenant_id = p_tenant;
    RETURN QUERY SELECT v_sequence, v_hash, v_removed;
END
$fn$;
REVOKE ALL ON FUNCTION prism_agents.purge_audit(text, timestamptz) FROM PUBLIC;

-- The tenants that have an audit chain, the reserved tenant $system among them, for a purge of every tenant. Owner only.
CREATE FUNCTION prism_agents.audit_tenants()
RETURNS SETOF text
LANGUAGE plpgsql AS $fn$
BEGIN
    PERFORM set_config('prism.scope', 'system', true);
    RETURN QUERY SELECT h.tenant_id FROM prism_agents.audit_heads h ORDER BY h.tenant_id;
END
$fn$;
REVOKE ALL ON FUNCTION prism_agents.audit_tenants() FROM PUBLIC;
