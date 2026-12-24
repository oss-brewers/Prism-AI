-- Prism-Agents, schema prism_agents: the runtime role moves the head of a tenant's audit chain and never its anchor (WP-9.4, finding R-2;
-- design 09, sections 8.2 and 12, T10). Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once
-- released (ADR-008): a change is a new script.

-- V0001 granted the runtime role INSERT and UPDATE on every column of audit_heads, so it could set anchor_sequence and anchor_hash, from
-- which verification starts, and hide every record before them. append_audit, which runs with the caller's rights, inserts a head with its
-- tenant alone and updates the last sequence and hash; the anchor is written by purge_audit, which only the owner may call. The row lock of
-- append_audit (SELECT ... FOR UPDATE) needs UPDATE on one column, which the grant below keeps.
REVOKE INSERT, UPDATE ON prism_agents.audit_heads FROM prism_agents_app;
GRANT INSERT (tenant_id) ON prism_agents.audit_heads TO prism_agents_app;
GRANT UPDATE (last_sequence, last_hash) ON prism_agents.audit_heads TO prism_agents_app;
