-- Prism-Agents, schema prism_agents: one run at a time advances a session (design 07, section 2; MEM-1), checked in the transaction that creates
-- the run (the integration pass of 2026-12-24; STATUS.md, section 4). Applied by the migration runner as the role prism_agents_owner, in one
-- transaction. Immutable once released (ADR-008): a change is a new script. Expand only: a procedure the runtime calls before create_run.

-- The claim of a session that a start makes, in the batch and transaction that creates its run, before create_run: it takes a transaction
-- advisory lock of the tenant's session, so that two starts on one session are serialised, a session that does not exist yet included, and
-- raises PA423 when a run of the session other than this one has not ended; nothing is then created. A run that exists already, by its
-- identifier or its idempotency key, passes, so that create_run returns it: a retried start finds the run it created.
-- The lock's two keys are a space of their own, apart from the migration runner's one key.
CREATE PROCEDURE prism_agents.claim_session(p_tenant text, p_session text, p_run text, p_idempotency_key text)
LANGUAGE plpgsql AS $fn$
DECLARE
    v_holder text;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtext('prism_agents.session'), hashtext(p_tenant || chr(31) || p_session));
    IF EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = p_tenant
        AND (r.id = p_run OR (p_idempotency_key IS NOT NULL AND r.idempotency_key = p_idempotency_key))) THEN
        RETURN;
    END IF;
    SELECT r.id INTO v_holder FROM prism_agents.runs r
    WHERE r.tenant_id = p_tenant AND r.session_id = p_session AND r.id <> p_run AND r.status NOT IN ('completed', 'failed', 'cancelled')
    ORDER BY r.created_at, r.id LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'The run ''%'' is advancing the session ''%''.', v_holder, p_session USING ERRCODE = 'PA423';
    END IF;
END
$fn$;

DO $grants$
BEGIN
    REVOKE ALL ON PROCEDURE prism_agents.claim_session(text, text, text, text) FROM PUBLIC;
    GRANT EXECUTE ON PROCEDURE prism_agents.claim_session(text, text, text, text) TO prism_agents_app;
END
$grants$;
