-- Prism-Agents, schema prism_agents: the version of a tree of runs, which guards a child's reservation from the tree's budget (WP-7.1; design 04,
-- sections 6 and 10.1; ORC-4). Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once released
-- (ADR-008): a change is a new script. Expand only: a column with a default, and a function the runtime calls before it creates a child run.

-- On a root run: moves on by one with each child run created in its tree. 0 for a root that has started no child, and for a child run.
ALTER TABLE prism_agents.runs ADD COLUMN tree_version bigint NOT NULL DEFAULT 0 CHECK (tree_version >= 0);

-- The conditional write on the root that a child's creation makes (a procedure, so that the batch that creates the child reads no result of it), in the transaction that creates it: the root's tree must be at the version
-- that the child's reservation was computed at. Raises PA413 when it has moved on, or when the tenant has no such root, and nothing is created.
-- A child that exists already passes, so that create_run returns it, whatever the version: a replayed parent finds the child it started.
CREATE PROCEDURE prism_agents.advance_tree(p_tenant text, p_root text, p_expected bigint, p_child text)
LANGUAGE plpgsql AS $fn$
BEGIN
    IF EXISTS (SELECT 1 FROM prism_agents.runs WHERE tenant_id = p_tenant AND id = p_child) THEN
        RETURN;
    END IF;
    UPDATE prism_agents.runs SET tree_version = tree_version + 1 WHERE tenant_id = p_tenant AND id = p_root AND tree_version = p_expected;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'The tree of the run ''%'' is no longer at version %.', p_root, p_expected USING ERRCODE = 'PA413';
    END IF;
END
$fn$;

DO $grants$
BEGIN
    REVOKE ALL ON PROCEDURE prism_agents.advance_tree(text, text, bigint, text) FROM PUBLIC;
    GRANT EXECUTE ON PROCEDURE prism_agents.advance_tree(text, text, bigint, text) TO prism_agents_app;
END
$grants$;
