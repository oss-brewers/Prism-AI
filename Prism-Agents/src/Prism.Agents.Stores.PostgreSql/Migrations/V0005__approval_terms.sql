-- Prism-Agents, schema prism_agents: the terms of an approval and the comment of a decision, kept with the call (WP-4.6, WP-4.11; design 08,
-- section 4.1; design 02, section 4.5). Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once
-- released (ADR-008): a change is a new script. Expand only: two nullable columns, written by the runtime role in the transaction of T1 and of T2.

-- The terms screening wrote for a call that waits for approval: the subject, the rule that asked, the approver rules, the moment the request
-- expires and why. No argument and no other content: what an approver is shown is built from them and the call's arguments when it is asked
-- for, so that a request is the same after a restart and a change of policy does not alter one that is pending.
ALTER TABLE prism_agents.run_tool_calls ADD COLUMN approval_terms jsonb;

-- The comment of the person who decided, which the model reads with a rejection (HIL-2).
ALTER TABLE prism_agents.run_tool_calls ADD COLUMN decision_reason text;
