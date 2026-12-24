# The fail-closed inventory

**Work package:** WP-9.4 · **Design:** [09, section 10](../../../../design/Prism-Agents/design/09-tenancy-security-and-audit.md) · **Requirement:** SEC-9

Every check of the runtime that decides whether something is allowed denies when it cannot be evaluated, because of an error or a time-out. This table lists each check with the two tests that prove it: the check throws, and the check does not answer in time. `FailClosedInventoryTests` (in `tests/Prism.Agents.Tests/Security`) reads this file. It fails the build when:

- a row of design 09, section 10 has no row here, matched by the *Design row* column;
- a test that a row names is not a test method of `Prism.Agents.Tests`.

A row's *It times out* cell may say `n/a:` and why, where the check cannot be given a time limit. Each such cell is listed in [STATUS.md](../../../../design/Prism-Agents/implementation/STATUS.md) section 4 for review.

Tests are named `Class.Method`. A class split over several files is one class.

An optional component is the opposite case: a telemetry exporter, a usage sink or a lifecycle handler that fails does not fail a run (NFR-REL-2). None of them decides whether something is allowed, so none has a row here.

| # | Check | Design row | Where | It throws | It times out |
|---|---|---|---|---|---|
| 1 | The tenant resolver | The tenant resolver | `AgentRunner` admission, `CallerAccess` | `FailClosedReviewTests.A_tenant_resolver_that_throws_refuses_the_start_and_creates_nothing` | `FailClosedReviewTests.A_tenant_resolver_that_never_answers_starts_nothing_and_the_caller_is_released_by_its_own_time_limit` |
| 2 | The tenant's settings and status | Tenant settings or status cannot be read | `TenantSettingsProvider` | `FailClosedReviewTests.A_tenant_store_that_throws_refuses_the_run_and_says_a_retry_can_succeed` | `TenantSettingsReloadTests.A_store_that_cannot_be_read_refuses_the_run_and_says_a_retry_can_succeed` |
| 3 | The permission authorizer | The permission authorizer | `AuthorizationGate` (time limit 10 s) | `FailClosedTests.An_authorizer_that_throws_refuses` | `FailClosedTests.An_authorizer_that_does_not_decide_in_time_refuses` |
| 4 | A hook | A hook, the tool policy, a guardrail | `HookPipeline` (a time limit per hook) | `FailClosedTests.A_hook_that_throws_stops_the_operation` | `FailClosedTests.A_hook_that_does_not_answer_in_time_stops_the_operation` |
| 5 | The tool policy and the other screening stages | A hook, the tool policy, a guardrail | `ToolCallScreener` | `FailClosedTests.A_stage_that_throws_denies_the_call` | `FailClosedTests.A_stage_that_does_not_answer_in_time_denies_the_call` |
| 6 | The tenant's tool policy, as read | A hook, the tool policy, a guardrail | `ToolPolicyStage` | `FailClosedTests.The_tool_policy_that_cannot_be_read_denies_the_call` | `FailClosedTests.A_stage_that_does_not_answer_in_time_denies_the_call` |
| 7 | A guardrail | A hook, the tool policy, a guardrail | `GuardrailRunner` (a time limit per guardrail) | `FailClosedTests.A_guardrail_that_throws_or_does_not_answer_in_time_blocks` | `GuardrailRunnerTests.A_guardrail_that_does_not_answer_in_time_blocks_and_is_told_to_stop` |
| 8 | The approval rules | The approval rules, or a tenant's overrides of them | `ApprovalPolicyEvaluator` | `ApprovalPolicyTests.A_predicate_that_throws_asks_for_approval` | n/a: a rule's predicate is a synchronous function of the call; until it returns, the call is not screened, and nothing runs |
| 9 | A tenant's overrides of the approval rules | The approval rules, or a tenant's overrides of them | `ApprovalPolicyEvaluator`, through the tenant's settings | `TenantApprovalPolicyTests.An_unreadable_policy_makes_a_covered_call_wait_refuses_any_other_and_is_audited` | `TenantSettingsReloadTests.A_store_that_cannot_be_read_refuses_the_run_and_says_a_retry_can_succeed` |
| 10 | An approval that expires | An approval that expires | `InProcessApprovals`, Prism AI Workflow's request | n/a: an expiry is the host's clock reaching a time; nothing is evaluated that can throw | `ApproverReviewTests.A_decision_after_the_expiry_is_refused_before_the_timer_has_acted` |
| 11 | The sandbox's isolation level | The sandbox's isolation level cannot be established | `SandboxPolicyEvaluator` | `IsolationLevelProbeTests.A_probe_that_fails_runs_no_code_and_is_tried_again` | `FailClosedReviewTests.An_isolation_probe_that_never_answers_runs_no_code` |
| 12 | The outbound guard's resolution of a name | The outbound guard cannot resolve a name | `OutboundGuard.ConnectAsync` | `FailClosedReviewTests.An_outbound_name_that_cannot_be_resolved_is_refused_and_nothing_is_sent` | `FailClosedReviewTests.An_outbound_resolution_that_does_not_answer_is_cut_by_the_connection_time_limit` |
| 13 | The quota counter of concurrent runs | The quota counters cannot be read | The run store's admission (one write with the counter) | `FailClosedReviewTests.A_concurrent_run_counter_that_cannot_be_written_refuses_the_run` | `FailClosedReviewTests.A_concurrent_run_counter_that_cannot_be_written_refuses_the_run` |
| 14 | The redactor | — | `ContentProtector`, `RedactionPoints` | `RedactionTests.A_redactor_that_throws_refuses_the_write_and_stores_nothing` | n/a: `IRedactor.Redact` is synchronous; until it returns, nothing is written |
| 15 | The audit record an action requires | — | `IAuditWriter` | `ToolCallOriginTests.A_direct_call_whose_record_cannot_be_written_fails_with_store_unavailable` | n/a: a store's time-out reaches the writer as a failed write, which the action fails on as on any other (`AuditReaderTests.An_export_whose_record_cannot_be_written_fails`) |

Row 13 covers the quota the run store counts. A Prism Gateway quota store that cannot be read leaves the decision to the gateway, which checks it again at the first model call (`QuotaAdmissionTests.A_gateway_quota_store_that_cannot_be_read_leaves_the_decision_to_the_gateway`; the revision of WP-3.4 in STATUS.md, section 4). The security review lists that as a residual risk.

Rows 14 and 15 are the plan's additions (WP-9.4: "redactor, audit where required"). They have no row in design 09, section 10, so their *Design row* is `—`.
