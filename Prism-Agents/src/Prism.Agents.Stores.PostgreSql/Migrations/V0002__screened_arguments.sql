-- Prism-Agents, schema prism_agents: the arguments that screening changed are written at T1 (WP-2.2; design 02, section 4.5; design 06, section 3).
-- Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once released (ADR-008): a change is a new script.
-- Expand only: T1 gains an overload with the changed arguments, and T2 keeps them when an approval carries no edit.

-- T1, since WP-2.2: the model's response and its calls with their verdicts and the arguments screening changed (design 06, section 3). A step that
-- has a response keeps the first. The overload of V0001 stays for a release that does not pass the changed arguments.
CREATE FUNCTION prism_agents.record_response(p_tenant text, p_run text, p_step integer, p_agent_name text, p_model text, p_response bytea,
    p_response_sha bytea, p_finish_reason text, p_input_tokens bigint, p_output_tokens bigint, p_cached_tokens bigint, p_cache_write_tokens bigint,
    p_reasoning_tokens bigint, p_cost numeric, p_currency text, p_price_version text, p_attempts integer, p_failed_over boolean, p_manifest jsonb,
    p_started_at timestamptz, p_responded_at timestamptz,
    c_id text[], c_ordinal integer[], c_tool text[], c_risk text[], c_origin text[], c_arguments bytea[], c_arguments_sha bytea[], c_verdict text[],
    c_reason text[], c_approval text[], c_effective bytea[])
RETURNS void
LANGUAGE plpgsql AS $fn$
DECLARE
    v_run record;
    v_duplicate text;
BEGIN
    SELECT * INTO v_run FROM prism_agents.lock_run(p_tenant, p_run);
    IF EXISTS (SELECT 1 FROM prism_agents.run_steps s WHERE s.tenant_id = p_tenant AND s.run_id = p_run AND s.step_index = p_step) THEN
        RETURN;
    END IF;
    IF p_step <> v_run.next_step THEN
        RAISE EXCEPTION 'The run ''%'' is at step %; a response for step % is out of sequence.', p_run, v_run.next_step, p_step USING ERRCODE = 'PA409';
    END IF;
    IF v_run.status IN ('completed', 'failed', 'cancelled') THEN
        RAISE EXCEPTION 'The run ''%'' has ended; it takes no further step.', p_run USING ERRCODE = 'PA409';
    END IF;
    SELECT d INTO v_duplicate FROM unnest(c_id) AS d GROUP BY d HAVING count(*) > 1 LIMIT 1;
    IF v_duplicate IS NOT NULL THEN
        RAISE EXCEPTION 'The response of step % names the call ''%'' twice.', p_step, v_duplicate USING ERRCODE = 'PA409';
    END IF;

    INSERT INTO prism_agents.run_steps (tenant_id, run_id, step_index, agent_name, state, model, request_manifest, response, response_sha256,
        finish_reason, input_tokens, output_tokens, cached_tokens, cache_write_tokens, reasoning_tokens, cost, currency, price_version, model_attempts,
        failed_over, started_at, responded_at)
    VALUES (p_tenant, p_run, p_step, p_agent_name, 'responded', p_model, p_manifest, p_response, p_response_sha, p_finish_reason, p_input_tokens,
        p_output_tokens, p_cached_tokens, p_cache_write_tokens, p_reasoning_tokens, p_cost, p_currency, p_price_version, p_attempts, p_failed_over,
        p_started_at, p_responded_at);
    INSERT INTO prism_agents.run_tool_calls (tenant_id, run_id, step_index, call_id, ordinal, tool, risk, origin, arguments, arguments_sha256, verdict,
        verdict_reason, approval_ref, effective_arguments, state)
    SELECT p_tenant, p_run, p_step, c.id, c.ordinal, c.tool, c.risk, c.origin, c.arguments, c.sha, c.verdict, c.reason, c.approval, c.effective,
        CASE WHEN c.verdict = 'deny' THEN 'denied' ELSE 'proposed' END
    FROM unnest(c_id, c_ordinal, c_tool, c_risk, c_origin, c_arguments, c_arguments_sha, c_verdict, c_reason, c_approval, c_effective)
        AS c (id, ordinal, tool, risk, origin, arguments, sha, verdict, reason, approval, effective);
END
$fn$;

-- T2, since WP-2.2: the decisions on calls that waited (HIL-2). A call that has a decision keeps the first. An approver's edit replaces the arguments
-- screening wrote; an approval without one keeps them.
CREATE OR REPLACE FUNCTION prism_agents.record_decisions(p_tenant text, p_run text, p_step integer, d_call text[], d_decision text[], d_by text[],
    d_effective bytea[], d_at timestamptz[])
RETURNS void
LANGUAGE plpgsql AS $fn$
DECLARE
    v_decision record;
    v_call record;
BEGIN
    PERFORM prism_agents.lock_run(p_tenant, p_run);
    PERFORM prism_agents.open_step(p_tenant, p_run, p_step);
    FOR v_decision IN SELECT * FROM unnest(d_call, d_decision, d_by, d_effective, d_at) AS d (call_id, decision, decided_by, effective, decided_at) LOOP
        SELECT c.verdict, c.decision, c.state INTO v_call FROM prism_agents.run_tool_calls c
        WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = v_decision.call_id;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'Step % has no call ''%''.', p_step, v_decision.call_id USING ERRCODE = 'PA409';
        END IF;
        IF v_call.verdict <> 'approval' THEN
            RAISE EXCEPTION 'The call ''%'' does not wait for a decision; its verdict is %.', v_decision.call_id, v_call.verdict USING ERRCODE = 'PA409';
        END IF;
        CONTINUE WHEN v_call.decision IS NOT NULL;
        UPDATE prism_agents.run_tool_calls c SET decision = v_decision.decision, decided_by = v_decision.decided_by, decided_at = v_decision.decided_at,
            effective_arguments = COALESCE(v_decision.effective, c.effective_arguments), state = CASE WHEN v_decision.decision = 'approved' THEN c.state ELSE 'rejected' END
        WHERE c.tenant_id = p_tenant AND c.run_id = p_run AND c.step_index = p_step AND c.call_id = v_decision.call_id;
    END LOOP;
END
$fn$;

DO $grants$
BEGIN
    REVOKE ALL ON FUNCTION prism_agents.record_response(text, text, integer, text, text, bytea, bytea, text, bigint, bigint, bigint, bigint, bigint, numeric,
        text, text, integer, boolean, jsonb, timestamptz, timestamptz, text[], integer[], text[], text[], text[], bytea[], bytea[], text[], text[], text[], bytea[]) FROM PUBLIC;
    GRANT EXECUTE ON FUNCTION prism_agents.record_response(text, text, integer, text, text, bytea, bytea, text, bigint, bigint, bigint, bigint, bigint, numeric,
        text, text, integer, boolean, jsonb, timestamptz, timestamptz, text[], integer[], text[], text[], text[], bytea[], bytea[], text[], text[], text[], bytea[]) TO prism_agents_app;
END
$grants$;
