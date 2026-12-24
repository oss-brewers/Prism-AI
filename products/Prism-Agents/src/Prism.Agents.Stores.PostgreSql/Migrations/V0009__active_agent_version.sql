-- Prism-Agents, schema prism_agents: the version of the agent that holds a run's conversation after a handoff is pinned on the run (WP-7.3;
-- design 04, sections 2.2 and 10.3; STA-16). Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once
-- released (ADR-008): a change is a new script. Expand only: a nullable column, and T5 gains an overload that writes it.

-- The version of runs.active_agent that the run is pinned to: written by the commit of the step whose handoff gave that agent the conversation.
-- Null for a run no handoff moved, and for one committed by a release that does not pass it; such a run's active agent runs at its current version.
ALTER TABLE prism_agents.runs ADD COLUMN active_agent_version text;

-- T5, since WP-7.3's pinning: as V0001's commit_step, and the version of the active agent, written with the agent and kept when the step names
-- none. The overload of V0001 stays for a release that does not pass the version.
CREATE FUNCTION prism_agents.commit_step(p_tenant text, p_run text, p_step integer, p_writer text, p_committed_at timestamptz, p_session_state bytea,
    p_active_agent text, p_active_agent_version text, p_input_tokens bigint, p_output_tokens bigint, p_cached_tokens bigint, p_cost numeric,
    p_currency text, p_active_ms bigint,
    p_end_status text, p_end_reason text, p_output bytea, p_output_sha bytea, p_error jsonb,
    m_run text[], m_step integer[], m_ordinal integer[], m_role text[], m_author text[], m_content bytea[], m_sha bytea[], m_tokens integer[],
    m_created timestamptz[])
RETURNS text
LANGUAGE plpgsql AS $fn$
DECLARE
    v_run record;
    v_session text;
    v_by text;
    v_open record;
    v_count integer := coalesce(cardinality(m_role), 0);
    v_first bigint;
BEGIN
    SELECT * INTO v_run FROM prism_agents.lock_run(p_tenant, p_run);
    IF p_step < v_run.next_step THEN
        SELECT s.committed_by INTO v_by FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;
        RETURN CASE WHEN v_by IS NOT DISTINCT FROM p_writer THEN 'already_committed' ELSE 'superseded' END;
    END IF;
    IF p_step > v_run.next_step THEN
        RAISE EXCEPTION 'The run ''%'' is at step %; a commit of step % is out of sequence.', p_run, v_run.next_step, p_step USING ERRCODE = 'PA409';
    END IF;
    IF v_run.status IN ('completed', 'failed', 'cancelled') THEN
        RAISE EXCEPTION 'The run ''%'' has ended; it takes no further step.', p_run USING ERRCODE = 'PA409';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step) THEN
        RAISE EXCEPTION 'Step % of the run ''%'' has no recorded response; a step is committed after its response (T1).', p_step, p_run USING ERRCODE = 'PA409';
    END IF;
    SELECT c.call_id, c.state INTO v_open FROM prism_agents.run_tool_calls c
    WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.state IN ('proposed', 'started')
    ORDER BY c.ordinal LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'The call ''%'' of step % has no outcome (%); a step is committed when every call has one.', v_open.call_id, p_step, v_open.state
            USING ERRCODE = 'PA409';
    END IF;

    UPDATE prism_agents.run_steps s SET state = 'committed', committed_at = p_committed_at, committed_by = p_writer
    WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step;

    SELECT r.session_id INTO v_session FROM prism_agents.runs r WHERE r.tenant_id = p_tenant AND r.id = p_run;
    UPDATE prism_agents.sessions s SET next_seq = s.next_seq + v_count, state = coalesce(p_session_state, s.state),
        active_agent = coalesce(p_active_agent, s.active_agent),
        updated_at = greatest(s.updated_at, p_committed_at, (SELECT max(c) FROM unnest(m_created) AS c))
    WHERE s.tenant_id = p_tenant AND s.id = v_session
    RETURNING s.next_seq - v_count INTO v_first;
    IF v_count > 0 AND v_first IS NOT NULL THEN
        INSERT INTO prism_agents.session_messages (tenant_id, session_id, seq, run_id, step_index, ordinal, role, author_agent, content, content_sha256,
            tokens, created_at)
        SELECT p_tenant, v_session, v_first + m.o - 1, m.run_id, m.step_index, m.ordinal, m.role, m.author, m.content, m.sha, m.tokens, m.created
        FROM unnest(m_run, m_step, m_ordinal, m_role, m_author, m_content, m_sha, m_tokens, m_created) WITH ORDINALITY
            AS m (run_id, step_index, ordinal, role, author, content, sha, tokens, created, o);
    END IF;

    UPDATE prism_agents.runs r SET next_step = p_step + 1, step_count = r.step_count + 1,
        input_tokens = r.input_tokens + coalesce(p_input_tokens, 0), output_tokens = r.output_tokens + coalesce(p_output_tokens, 0),
        cached_tokens = r.cached_tokens + coalesce(p_cached_tokens, 0),
        cost = CASE WHEN p_cost IS NULL THEN r.cost ELSE coalesce(r.cost, 0) + p_cost END, currency = coalesce(p_currency, r.currency),
        active_ms = r.active_ms + p_active_ms, active_agent = coalesce(p_active_agent, r.active_agent),
        active_agent_version = CASE WHEN p_active_agent IS NULL THEN r.active_agent_version ELSE p_active_agent_version END,
        status = coalesce(p_end_status, r.status), status_at = CASE WHEN p_end_status IS NULL THEN r.status_at ELSE p_committed_at END,
        end_reason = CASE WHEN p_end_status IS NULL THEN r.end_reason ELSE p_end_reason END,
        output = CASE WHEN p_end_status IS NULL THEN r.output ELSE p_output END,
        output_sha256 = CASE WHEN p_end_status IS NULL THEN r.output_sha256 ELSE p_output_sha END,
        error = CASE WHEN p_end_status IS NULL THEN r.error ELSE p_error END,
        finished_at = CASE WHEN p_end_status IS NULL THEN r.finished_at ELSE p_committed_at END
    WHERE r.tenant_id = p_tenant AND r.id = p_run;
    RETURN 'committed';
END
$fn$;

DO $grants$
BEGIN
    REVOKE ALL ON FUNCTION prism_agents.commit_step(text, text, integer, text, timestamptz, bytea, text, text, bigint, bigint, bigint, numeric, text, bigint,
        text, text, bytea, bytea, jsonb, text[], integer[], integer[], text[], text[], bytea[], bytea[], integer[], timestamptz[]) FROM PUBLIC;
    GRANT EXECUTE ON FUNCTION prism_agents.commit_step(text, text, integer, text, timestamptz, bytea, text, text, bigint, bigint, bigint, numeric, text, bigint,
        text, text, bytea, bytea, jsonb, text[], integer[], integer[], text[], text[], bytea[], bytea[], integer[], timestamptz[]) TO prism_agents_app;
END
$grants$;
