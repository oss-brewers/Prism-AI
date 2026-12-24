-- Prism-Agents, schema prism_agents: a question to the user kept as a call that waits (WP-4.10; design 08, section 4.6; design 02, section 4.5).
-- Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once released (ADR-008): a change is a new script.
-- Expand only: one more value of a call's verdict.

-- A call of ask_user waits for the user's answer, which becomes its result through T4 (record_result), as a call that needs approval waits for
-- its decision. Nothing of the question is copied beside the call: it is the call's arguments.
ALTER TABLE prism_agents.run_tool_calls DROP CONSTRAINT IF EXISTS run_tool_calls_verdict_check;
ALTER TABLE prism_agents.run_tool_calls ADD CONSTRAINT run_tool_calls_verdict_check CHECK (verdict IN ('allow', 'deny', 'approval', 'input'));

-- The arguments an approver proposes are kept in proposed_arguments and proposed_arguments_sha256, columns of the baseline (WP-4.7): written by
-- the runtime role while the call waits, and cleared with the call's decision at T2.
