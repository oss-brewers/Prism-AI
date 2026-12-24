-- Prism-Agents, schema prism_agents: whether an approver's decision changed a call's arguments (design 08, section 4.2; design 02, section 4.5).
-- Applied by the migration runner as the role prism_agents_owner, in one transaction. Immutable once released (ADR-008): a change is a new script.
-- Expand only: one column with a default, written by the runtime role in the transaction of T2.

-- An approval that carried an approver's edit: the call runs with the edit (effective_arguments), and the result the model reads says that an
-- approver changed the arguments. effective_arguments alone cannot tell it, since screening writes it too (V0002). Written beside the decision it
-- belongs to, so a call that kept an earlier decision keeps that decision's mark.
ALTER TABLE prism_agents.run_tool_calls ADD COLUMN arguments_edited_by_approver boolean NOT NULL DEFAULT false;
