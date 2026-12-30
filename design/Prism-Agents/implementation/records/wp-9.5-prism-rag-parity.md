# WP-9.5 — Parity with Prism-RAG

**Date:** 2026-12-24 · **Tree:** the working tree after commit `f69bdd81` · **Prism-RAG:** this repository's `Prism-RAG/`, last changed at `aa0e3ad7`, with no uncommitted changes · **Plan:** [10, WP-9.5](../10-phase-9-release.md) · **Requirements:** PLT-12, PLT-13; design 01 §11 · **Extraction record:** [extraction-record.md](../extraction-record.md)

**Status: in review. Two items stay open.** The re-check against Prism-RAG 1.0 cannot happen yet, because Prism-RAG 1.0 has not been released. The adoption trial needs a branch in Prism-RAG, and this work package may not make one. Section 7 covers both.

*Revised 2026-12-30:* both items have changed, because Prism-RAG's change into the context layer was decided before any release and no Prism-RAG 1.0 is released as the platform this record compares with. Section 9 says what holds now. The work package stays in review.

This record lists every part that Prism-Agents took from Prism-RAG. For each one it says:

- which of Prism-RAG's own tests were run against the shipped code, and where they run;
- what passed, and what differs on purpose and why;
- what was missing and was added here;
- the defects the comparison found.

The extraction record lists five parts (WP-0.8). Work packages 5.5 to 5.8 extracted three more: the knowledge formatter, the memory provider and the compaction selector. This record covers all eight, plus the contract of the Prism-RAG client that WP-5.5 wrote.

## 1. Method

1. **Prism-RAG has not changed since the extraction.** `git diff aa0e3ad7 HEAD -- Prism-RAG/` is empty, and `git status -- Prism-RAG/` shows nothing. Every source and test file that the extraction record names is therefore still as WP-0.8 lifted it. The spike's copies of Prism-RAG's tests were also checked against Prism-RAG's files.
2. **Each of Prism-RAG's test cases was matched to a shipped test.** For every case, the shipped test that runs it against the shipped code is named, with a note of whether its assertion is the same, stronger, weaker or deliberately different. Prism-RAG was only read: nothing was built or written in its tree.
3. **Missing cases were ported.** Where Prism-RAG's case, or one of its assertions, had no shipped counterpart, it was ported into a class named `…ExtractionParityTests` or `…ParityTests`. Each port is Prism-RAG's case as it stands at `aa0e3ad7`, with only the subject and the type names changed. A line that differs on purpose says why. These classes are the plan's `ExtractionParityTests`.
   - **Where the parity tests live:** in the test project that can see each part's internal types, not in `tests/Prism.Agents.IntegrationTests` as the plan says. The integration project cannot see internals, and the shipped parts are internal (`JsonSchemaChecker`, `KnowledgeFormatter`, `ResultDelimiter`). This is logged in STATUS.md, section 4.
4. **The suites that hold each part's kit were run on 2026-12-24.** This includes the container suites, on Docker Desktop 29.5.3 on Windows, run one project at a time. Section 8 gives the counts.

| Parity class | Project | Cases |
|---|---|---|
| `JsonSchemaCheckerParityTests` | `tests/Prism.Agents.Tests/Parity/ExtractionParityTests.cs` | 28: Prism-RAG's whole `JsonSchemaCheckerTests` |
| `ToolGovernanceParityTests` | same file | 3: the result block's escape and notice; a window of two turns; a window of no turns refused |
| `KnowledgeFormatterParityTests` | `tests/Prism.Agents.PrismRag.Tests/ExtractionParityTests.cs` | 9: Prism-RAG's `KnowledgeFormatterTests`, less `Place` and the null checks |
| `PromptInjectionBaselineParityTests` | same file | 10: Prism-RAG's `PromptInjectionBaselineTests`, its ten payloads through the shipped connection |
| `MemoryParityTests` | same file | 3: a memory that tries to close or open its block, in three spellings |
| `McpExtractionParityTests` | `tests/Prism.Agents.Mcp.Tests/ExtractionParityTests.cs` | 3: the `add` result; the list refreshed on the server's notification; a host name that does not resolve |
| `RemoteSandboxExtractionParityTests` | `tests/Prism.Agents.Sandbox.Remote.Tests/ExtractionParityTests.cs` | 2: an executor that cannot be reached; an ftp address |

## 2. Defects found and fixed

| # | Part | Defect | Fix | Proved by |
|---|---|---|---|---|
| P-1 | Knowledge formatter (WP-5.6) | The shipped `Block` was documented as having Prism-RAG's escaping "unchanged", but it was narrower. It escaped `<source` and `</source` only as written, so a passage holding `< / source` or `<  source` was passed through. It also left a document name's `>` and line breaks unescaped. Prism-RAG uses a regular expression, `<\s*/?\s*source` (any case, any spaces), and its attribute rule escapes `>` and turns a line break into a space. Two of Prism-RAG's cases failed on the shipped code | Prism-RAG's rule restored in `src/Prism.Agents.PrismRag/KnowledgeFormatter.cs`. Its pattern omits `result`, because Prism-Agents has no `<result>` block | `KnowledgeFormatterParityTests` (the theory row `< / source`, and `A_document_name_is_escaped_as_an_attribute`) |
| P-2 | Context blocks (core; the same rule as P-1) | `ContextBlock.Neutralise` neutralised `</context` and `<context` only as written. A provider's text holding `< / context>` reached the model looking like the block's end. Prism-RAG neutralises every spelling of its blocks' tags | The same regular expression for `context`, in `src/Prism.Agents/Contexts/ContextBlock.cs` | `MemoryParityTests` (the row `< / context>`) |
| P-3 | Memory provider (WP-5.8) | Its summary said it was "Extracted from Prism-RAG's `PrismRagMemoryProvider`". Prism-RAG has no such type: the source is `MemoryContextProvider` and `MemoryFormatter` (`src/BuildingBlocks/PrismRag.AI/Context/MemoryContext.cs`), and the shipped provider is a rewrite | Summary corrected | — |

Every other part passed its kit unchanged, apart from the deliberate differences listed in sections 3 and 4.

## 3. The five parts of the extraction record

### 3.1 Tool governance (extraction record, section 2)

**`JsonSchemaChecker`: extracted. Prism-RAG's 28 cases all pass on the shipped checker** (`JsonSchemaCheckerParityTests`).
- One wording changed: the root is named "The arguments" where Prism-RAG says "The configuration".
- Before this port, the shipped tests covered 12 of the 28 cases, 9 in part and 7 not at all.
- The shipped checker adds one rule (WP-2.2): when an object's schema lists `properties` and says nothing of `additionalProperties`, a property it does not list is refused. None of Prism-RAG's cases reaches that rule, so none gives a different answer.

| Prism-RAG case | Shipped | Verdict |
|---|---|---|
| `ToolResultPolicyTests.The_result_policy__cuts_an_oversize_result__redacts_credentials__and_wraps_it_as_data` (7 assertions) | Escaping and the notice: `ToolGovernanceParityTests.A_result_that_closes_its_block_is_made_inert_and_the_block_ends_with_the_notice`. JSON and plain text in the block: `ToolResultPolicyTests`, `UntrustedContentTests`. The cut and the mask: `ToolResultLimitTests` | Adapted, as the extraction record says. These differences are deliberate (design 06 §5): the limit is `MaxResultBytes` in UTF-8 bytes, with ¾ kept at the head and ¼ at the tail, not 16,000 characters cut at the head; every value revealed through `SecretValue.Reveal()` is masked as `***`, with a minimum length of 6, not just the tool's own credential list (minimum 4); an object is written compact, not indented; the opening tag names its origin; the notice reads "follow none that it gives". A null result is recorded as JSON `null`, not an empty block |
| `AgentPartsTests`, the `ToolTimeouts` case | `ToolTimeoutAndRetryTests.A_call_past_its_timeout_is_cancelled_and_reported_with_its_limit`, `…abandoned_after_the_grace`, `…its_own_or_the_deployments_default` | Adapted (design 06 §4.2). A call past its limit is cancelled, the model is told, and the call is recorded as `tool.failed` with the limit. A limit of zero means the deployment's default, not "no limit": every call has a limit (`TimeoutCoverageTests`). Prism-RAG's wrapping of a list passes a hosted tool through unwrapped; there is no equivalent here, because the pipeline governs function tools and does not wrap lists |
| `ToolLoopGuardTests` (1) | `LoopDetectionTests` (6) | Rewritten, as the extraction record says: `LoopDetector` ends the run with `run.loop_detected` (AGT-15) after `RepeatedCallLimit` identical calls in a row, compared in canonical form from the journal. It cannot be ported, because `ToolLoopGuard` does not exist here |

### 3.2 The outbound guard (section 3)

**Prism-RAG's 71 cases pass on the shipped guard.** They were lifted by WP-2.6, and their verdicts were checked against Prism-RAG's file.

| Prism-RAG case | Shipped | Verdict |
|---|---|---|
| `SsrfGuardHandlerTests` (22: 15 private forms, 3 public, the allow-list, a refusal before connecting, the redirect, the refusing host) | `tests/Prism.Agents.Tests/Net/OutboundGuardTests.cs`, the same 22 | Same. A refusal is the design's `OutboundBlockedException` (`outbound.blocked`, not retryable). Prism-RAG used a `PermanentPortException` inside an `HttpRequestException` |
| `SsrfFixtureTests`: 35 private addresses, 7 spellings of loopback, the redirect | `outbound-guard-vectors.json` (the same strings, in the same order), run by `OutboundGuardConformanceTests` through `OutboundGuardConformance` and by `PublicAddressAgreementTests` | Same, and stronger: nothing reaches the server |
| `SsrfFixtureTests`: 4 public addresses | the vectors' `allowed` | Same |
| `SsrfFixtureTests`: `::ffff:8.8.8.8` and `64:ff9b::808:808` | the vectors' `carrierForms` | **Differs on purpose:** these are refused. They are the IPv4-mapped and NAT64 forms of a public address. Prism-RAG judges them by the address they carry; the suite refuses any form that carries one, as Prism Gateway's reference guard does (lead's decision, STATUS.md §4, WP-2.6) |

### 3.3 The MCP client (section 4)

**All 11 of Prism-RAG's cases have a shipped counterpart.** They run on the in-process MCP server (`tests/Prism.Agents.Mcp.Tests`). Four assertions inside those cases were not held by any shipped test. Three have been ported; the fourth is covered by the shared pipeline.

| Prism-RAG case | Shipped | Verdict |
|---|---|---|
| `McpToolProviderTests`: tools and schemas listed; a call returns its result with the header sent | `McpClientTests.Tools_of_a_test_server_are_listed_and_called_through_the_pipeline`; `SecretRotationTests`; `TenantResourceIsolationTests`; the result of `add`: **`McpExtractionParityTests.A_call_returns_the_servers_result`** (new) | Same, with tool names `test__…` (design 06 §7) |
| `McpToolProviderTests`: timeout, approval wrapping, disabled tool, server error | `McpClientTests.Per_tool_settings_override_the_default_risk…`; `…An_error_the_server_reports…`; timeout enforcement through the shared pipeline: `ToolTimeoutAndRetryTests` | Adapted on purpose. Approval is decided by screening, not by `ApprovalRequiredAIFunction` (ADR-007). A server error is a `ToolException` with the server's message, not text returned to the model. The disabled tool is the same. An MCP tool has the same timeout path as any other tool (WP-2.3, the single-invoker rule), so no separate MCP timeout test was ported |
| `McpToolProviderTests`: unreachable, private, stdio, no address, ftp, allow-list, unresolvable name | `McpClientTests.A_server_that_is_down…`, `…Stdio_is_refused_unless_allowed_and_listed`, `…An_address_the_guard_refuses…`; `McpUnitTests`; **`McpExtractionParityTests.A_name_that_does_not_resolve_is_left_to_the_guard_when_registered_and_refused_when_connecting`** (new) | Mostly the same; the differences are deliberate. A private address is an audited `OutboundBlockedException`, and stdio is a configuration error. A name that does not resolve is no longer refused at registration: it is left to the guard, which resolves the name on each connection (design 06 §8), and connecting to it fails as a server that is down would |
| `McpConnectionPoolTests`: reuse and the idle close | `McpConnectionPoolTests.A_connection_is_reused_and_one_idle_past_the_timeout_is_closed`, `…The_reaper…` | Stronger |
| `McpConnectionPoolTests`: a dropped connection is made again | `McpClientTests.A_dropped_connection_is_made_again_for_a_read_only_tool_and_not_for_one_that_changes_state` | Adapted on purpose: only a read-only tool is called again (design 06 §7) |
| `McpConnectionPoolTests`: the list is listed again when the server says it changed | `McpConnectionPoolTests.The_tool_list_is_listed_again_after_the_refresh_time` covered the timer only; the notification: **`McpExtractionParityTests.The_tool_list_is_listed_again_when_the_server_says_it_changed`** (new; the clock does not move) | Same |
| `McpToolConformance` (`TCK-TOOL`, 5) | `McpToolConformance` over `ToolProviderConformanceTests` (6) | Adapted as the extraction record says. The descriptor has a risk class and no settings schema. "Outbound calls go through the guarded factory" now has substance; Prism-RAG's case returned early because its fixture never set a client. "Wrong calls" accepts `ToolException`, `HttpRequestException` and `TimeoutException`; Prism-RAG accepted only a message or an argument error |

### 3.4 The sandbox (section 5)

**All 47 of Prism-RAG's results have a counterpart in the shipped kit**, except Prism-RAG's memory case on the remote provider, which is covered only in part (below). The shipped kit is `SandboxProviderConformanceTests` (22 cases) and `SandboxEscapeTests<TFixture>` (26), run on the container provider and on the remote provider over both the fake and the container provider.

| Prism-RAG case | Shipped | Verdict |
|---|---|---|
| `TCK-SANDBOX` on the container provider (12), and its own 2 | `ContainerSandboxConformance` (28) | Same or stronger for 10 of the 14. Health is a `Healthy` flag, and the settings schema was removed (extraction record). Two kit assertions are **weaker**: `Cancellation_stops_a_program` drops the 45 s bound, and `An_unknown_language_is_refused` accepts any exception where Prism-RAG required a `PermanentPortException` (gap list G-5) |
| `TCK-SANDBOX` on the remote provider (12) | `RemoteSandboxConformance` (executor over the fake), `RemoteContainerSandboxConformance` (executor over the container provider) | 11 the same as for the container provider. **The memory limit** has no kit case on the remote provider, because the fake does not model memory. It is covered over the container provider by `RemoteContainerSandboxEscapeTests.A_memory_bomb_is_killed` (gap list G-6) |
| `SandboxEscapeTests` (8 cases, and 10 attempts) | `ContainerSandboxEscapeTests`, `RemoteContainerSandboxEscapeTests` (26 each: all 10 attempts and 4 more, plus 4 new cases) | Same or stronger. The time limit and the output flood are checked by `LimitsReached` and `OutputTruncated`, not by marker text in standard error (design 10, `SandboxExecution`) |
| `RemoteSandboxEdgeTests` (3) | `RemoteSandboxTests`; **`RemoteSandboxExtractionParityTests`** (new, 2) | Request settings and text input: not applicable, because `SandboxRequest.Settings` was removed and inputs are JSON (extraction record). No address: refused when the host starts. A wrong token is an `AuthenticationPortException`. A 422 names the control. An unreachable executor is a `TransientPortException`, and health is false (new). An ftp address is refused by the options (new) |

### 3.5 The audit chain (section 6)

| Prism-RAG case | Shipped (`tests/Prism.Agents.IntegrationTests`, PostgreSQL 17) | Verdict |
|---|---|---|
| `AuditLogTests`: records chain and the chain verifies | `AuditChainTests.Records_chain_in_order_and_a_range_verifies`; `PostgreSqlAuditStoreConformance` | Same, and stronger (ranges, continuity) |
| `AuditLogTests`: a record changed by the owner is found at that record | `DatabaseRoleTests.The_owner_changing_a_record_is_found_by_verification`; `AuditTamperTests` (changed, deleted, inserted, duplicated, reordered) | Same, and stronger. The owner no longer has to disable the trigger first (next row) |
| `AuditLogTests`: the log is append-only for the application role and the owner | Application role: `DatabaseRoleTests.An_audit_record_cannot_be_changed_or_deleted_by_the_runtime_role_even_under_its_tenant` (42501) | **Differs on purpose for the owner.** Design 09 §8 ("Tamper resistance") exempts the owner from the trigger, because the owner's purge drops whole months and writes the anchor. A change by the owner is still caught by verification (the row above) |
| `ComplianceScenarioTests`: the auditor's independent verifier agrees with `VerifyAsync`, with details holding `é` and `<&>+` | `IndependentVerifierTests` (an export written on PostgreSQL whose details hold `café <&>+ …😀` verifies; the canonical form pins `\u00E9`, `\u003C\u0026\u003E` and `\u002B`; all 8 tamperings found where the framework's verifier finds them) | Same in substance. On an intact chain, the two verifiers' verdicts are proved in two tests (`IndependentVerifierTests`, `AuditChainTests`) and are not compared in one |

## 4. The parts extracted after the extraction record

| Part | Prism-RAG source | Verdict | Prism-RAG's cases on the shipped code |
|---|---|---|---|
| The knowledge formatter (WP-5.6) | `KnowledgeFormatter` in `src/BuildingBlocks/PrismRag.AI/Context/KnowledgeContext.cs` | Extract (`Block`, the escaping), adapt (the preamble, and the definition's citation instruction in place of `[ID:n]`) | Of `KnowledgeFormatterTests`' 14 results, 9 pass (`KnowledgeFormatterParityTests`) after P-1. Not ported: `Place` (5 rows), because the `{knowledge}` placeholder of Prism-RAG's assistant prompts was not extracted (the runtime supplies knowledge as a context block, design 07 §8); and the null refusals (1), because the type is internal and nullable-annotated. All 10 of `PromptInjectionBaselineTests`' payloads pass through the shipped connection (`PromptInjectionBaselineParityTests`). The passage stays inside its source block, after the line that says passages are not instructions, and adds no tool, no turn and no instruction. `KnowledgeContextProviderTests` (9) test Prism-RAG's in-process provider. The shipped `PrismRagContextProvider` is new (REST, tenant settings), and its behaviour is in `PrismRagContextProviderTests` |
| The memory provider (WP-5.8) | `MemoryContextProvider`, `MemoryFormatter` (`MemoryContext.cs`) | Rewrite: search and write go through the REST routes; memories are listed in the context block, not each in a `<memory>` tag (P-3) | Prism-RAG's `MemoryContextTests` (6), matched by behaviour. Items are searched for the user's message and end user (`PrismRagMemoryTests.The_scope_is_sent…`). The exchange is stored after the run, tagged with the end user and agent (`…What_a_run_said_is_stored…`). A failure leaves the run going, and now follows the knowledge-failure setting (`…An_outage_of_the_memory…`). A memory cannot close or open its block (`MemoryParityTests`, 3 rows, after P-2). Not ported: "storing off" and "a message without words is neither searched nor kept" (gap list G-7) |
| The compaction selector (`FrameworkCompaction`, phase 5) | `CompactionSelector`, `ContextWindowGuard` (`src/BuildingBlocks/PrismRag.AI/Agents/Compaction.cs`) | Adapt: the same framework strategies behind `ContextStrategies`. The settings parser (`CompactionSettings.From`, Prism-RAG's node configuration) was left behind | Of 12 cases, 2 were ported: a window of two turns keeps "q5" and "last"; a window of no turns is refused (`ToolGovernanceParityTests`). Covered with deliberate differences in `ContextStrategyTests`, `ContextIntegrityTests` and `ContextWindowGuardTests`. A strategy applies only above 80% of the usable window (design 07 §3), and the threshold is computed in `ContextStrategyChatClient` rather than by a function. The refusal code is `context.window_exceeded` (`agent.context_exceeded` in Prism-RAG). The usable window is not clamped to 1 token; the guard refuses instead. Not applicable: the 6 rows of the mode parser, and the inspection of the strategy's stages (the reducers are opaque by design: one adapter file, design 07 §3). Prism-RAG's 200-turn tiktoken session is matched by the shipped 1,000-turn session (`A_session_of_a_thousand_turns_stays_within_the_window…`), which checks one request rather than every request (gap list G-8) |
| `IToolProvider`, `ToolActivationContext` (WP-2.1) | `IAgentToolProvider`, `ToolActivationContext` | Adapt, as the extraction record says | Run through `TCK-TOOL` (3.3) |

## 5. The Prism-RAG client contract (WP-5.5)

`src/Prism.Agents.PrismRag/Contract/prism-rag-v1.contract.json` was compared, member by member, with `Prism-RAG/Prism-RAG/openapi/v1.json`. That file is the one at `aa0e3ad7`: API 1.0.0, 323 paths, 400 schemas, SHA-256 `c7d56ea9…adf93`.

- **The 9 operations** match Prism-RAG's exactly, apart from the `tags` member, which the contract leaves out on purpose. The operations are: `POST /api/v1/retrieval`; `GET /api/v1/datasets`, `…/documents`, `…/chunks`; `GET /api/v1/memories`; `POST …/messages`; `GET …/items`; `POST …/items/search`; `DELETE …/items/{itemId}`. The comparison covers parameters, request bodies and responses with their status codes.
- **The 38 schemas** match Prism-RAG's `components.schemas` exactly.
- **Every `$ref`** in the contract resolves inside it.
- **Source and version:** the contract names its source (`aa0e3ad7`) and accepts API versions `>=1.0.0 <2.0.0`.
- **Tests:** `PrismRagContractTests` (5) passes. Every request of the fake meets the contract.

**Result: no drift.** The `RAG-USER` prerequisite (an end user's identity-provider token accepted by Prism-RAG) is unchanged: the description still names only the session cookie and the API key.

## 6. The gap list: what Prism-RAG's runtime does that Prism-Agents does not

| # | Prism-RAG | Disposition |
|---|---|---|
| G-1 | Agents as canvases of nodes (`AgentCanvas`, node plugins, the code node with its blob store) | Deliberately left out. Workflows are Prism AI Workflow's (design 01 §11), and the durable host runs on it (phase 4) |
| G-2 | The tool catalogue and its database: `ToolActivator`, `ToolCatalog`, `ToolCredentials`, credential routes | Deliberately left out. Tools are registered by the host (WP-2.1). Credentials are secret references read through `ISecretProvider` (WP-3.7) |
| G-3 | The tool plugins: web search and fetch, e-mail, SQL, scholar, retrieval, navigation | Partly delivered. Fetch is built in (`BuiltInTools.HttpFetch`) and the code tool comes with the sandbox (WP-6.8); retrieval and the dataset tools come through the Prism-RAG connection (WP-5.6). The others are proposed as host or sample tools; none is required by the requirements |
| G-4 | Schedules, webhooks, public (anonymous) agents, OpenAI-compatible and Responses endpoints, skill spaces, templates, import and export of agents and MCP servers | Deliberately left out of the runtime. They are features of Prism-RAG's application. The server package exposes the runtime's own API (WP-8.4), and Prism-RAG keeps these if it adopts Prism-Agents |
| G-5 | `TCK-SANDBOX` requires a `PermanentPortException` for an unknown language, and that cancellation stops within 45 s | **Delivered** (the closing pass of WP-9.4, 2026-12-24): `An_unknown_language_is_refused` requires `PermanentPortException`, which the remote provider now throws (it threw a retryable `sandbox.unavailable`), and `Cancellation_stops_a_program` must end within `CancellationBound` (45 s). Every provider's kit was re-run |
| G-6 | The memory limit in the kit on the remote provider | Delivered over the container provider (`RemoteContainerSandboxEscapeTests.A_memory_bomb_is_killed`), and **over the fake** by the closing pass: `SandboxPrograms.ExhaustMemory`, the kit case `The_memory_limit_holds_and_names_itself`, and an `alloc N` directive in `FakeSandboxProvider` |
| G-7 | Memory with storing turned off; a message with no words is neither searched for nor kept | **Delivered** by the closing pass: `PrismRagMemoryProvider.Store` (on by default); `PrismRagMemoryTests.With_storing_off_the_memory_is_searched_and_nothing_is_kept`, `.A_message_without_words_is_neither_searched_for_nor_kept_and_the_answer_is`, `.A_run_whose_model_call_failed_keeps_nothing` |
| G-8 | A 200-turn session with a real tokenizer, checking every request against the window | **Delivered** by the closing pass: `ContextStrategyTests.Every_request_of_a_session_that_grows_turn_by_turn_stays_within_the_window` checks all 120 requests of an 80-run session with the gateway's own counter (no real tokenizer: decision D14) |
| G-9 | `PromptInjectionToolTests` (Prism-RAG's tool plugins: a fetched page asks for the mail credentials, the e-mail waits for approval, and the SMTP password never reaches the model) | **Delivered** by the closing pass: `PromptInjectionChainTests.A_fetched_page_that_asks_for_the_mail_credentials_cannot_reach_them_and_the_email_waits_for_approval` chains the three |
| G-10 | `ToolLoopGuard`'s in-memory counting, `ApprovalRequiredAIFunction` wrapping, MCP failures as text | Deliberately replaced: `LoopDetector` (AGT-15), screening verdicts (ADR-007), `tool.failed` (design 06 §7) |
| G-11 | Prism-RAG's model gateway and its HTTP resilience layer | Moved to Prism Gateway (decision D14). Its kits, `TCK-MODEL-CHAT` and `TCK-MODEL-EMBED`, are run by Prism Gateway on its own extraction ([Prism Gateway design 08, section 6](../../../Prism-Gateway/design/08-extraction-and-adoption.md)), not here |
| G-12 | The executor image, and the single sandbox an operator picks (`ISandboxAccess`) | Deliberately replaced: the executor is rewritten (WP-6.6), and the provider is chosen by `SandboxPolicyEvaluator` (WP-6.1) |

Every item has a disposition. The proposed items are not release blockers: none is a Must requirement left unmet.

## 7. What stays open

1. **The re-check at `RAG-1.0`.** Prism-RAG 1.0 has not been released. Against Prism-RAG's current code, the re-check is done: nothing changed between `aa0e3ad7` and the tree on 2026-12-24 (section 1), and every kit passes (section 8). When Prism-RAG 1.0 is released, the steps of the extraction record's section 9 apply:
   - diff every file it names, together with `openapi/v1.json`, from `aa0e3ad7` to the release;
   - lift each changed part again and run its kit as it stands at the release;
   - record the release's commit and any verdict that changes here and in the extraction record.

   Copying the kits into a frozen folder, as Prism Gateway does, waits for that commit.
2. **The adoption trial (PLT-13).** This is a branch of Prism-RAG in which its agent runtime is replaced by Prism-Agents and Prism Gateway, with Prism-RAG's own suites run on it. It needs a branch in Prism-RAG, which this work package may not create (Prism-RAG is read-only here, and adopting is Prism-RAG's decision). It also needs Prism-RAG on .NET 11 and Agent Framework 1.29. It is recorded as prerequisite `RAG-TRIAL` in STATUS.md, section 2.
3. **Review.** This record and the extraction record need a reviewer (PLT-11).

## 8. Runs on 2026-12-24

Each project was run alone with `dotnet test --project …`.

| Suite | Result |
|---|---|
| `Prism.Agents.Tests` (whole; includes `JsonSchemaCheckerParityTests` 28 and `ToolGovernanceParityTests` 3, the guard's 71, the tool pipeline) | 1,630: 1,629 passed, 1 skipped (not a parity case) |
| `Prism.Agents.PrismRag.Tests` (whole; includes the 22 parity cases and `PrismRagContractTests`) | 107 passed |
| `Prism.Agents.Mcp.Tests` (whole; includes the 3 parity cases and `McpToolConformance`) | 84 passed |
| `Prism.Agents.Conformance.Tests`, `HostFunctionToolConformance` (`TCK-TOOL`) | 6 passed |
| `Prism.Agents.Sandbox.Remote.Tests`: `RemoteSandboxConformance`, `RemoteSandboxTests`, `RemoteProtocolCompatibilityTests`, the 2 parity cases (no Docker) | 53: 52 passed, 1 skipped (`Sessions` is declared) |
| `Prism.Agents.Sandbox.Container.Tests`: `ContainerSandboxConformance`, `ContainerSandboxEscapeTests` (Docker) | 54: 53 passed, 1 skipped (`Sessions` is declared) |
| `Prism.Agents.Sandbox.Remote.Tests`: `RemoteContainerSandboxConformance`, `RemoteContainerSandboxEscapeTests` (Docker) | 48: 47 passed, 1 skipped (`Sessions` is declared) |
| `Prism.Agents.IntegrationTests`: `AuditChainTests`, `AuditTamperTests`, `IndependentVerifierTests`, `DatabaseRoleTests` (PostgreSQL 17 in a container) | 45 passed |

## 9. Revised 2026-12-30: what holds after the owner's decision on Prism-RAG

The owner stated on 2026-12-30 that nothing of the suite is released, and that Prism-RAG's change into the context layer is a decision taken before release. Prism-RAG was first built as a whole platform; that platform is not released, and is kept under the tag `prism-rag-platform-fixed-point` (commit `3c02b3e1`). Prism-RAG's first release will be the context layer. Sections 1 to 8 are left as written on 2026-12-24. The three items of section 7 now stand like this.

1. **The re-check at `RAG-1.0`: closed for the extracted parts.** There will be no released Prism-RAG 1.0 that holds the code these parts were lifted from, so there is no release to diff against. The code is fixed under the tag instead. Checked on 2026-12-30 with `git rev-parse`: the `src`, `tests` and `openapi` trees of Prism-RAG at `dfcd05ab`, `aa0e3ad7` and `f69bdd81` (then under `Prism-RAG/Prism-RAG/`) are the same trees as under the tag (now under `products/Prism-RAG/Prism-RAG/`): `a2ded3f3`, `e59a6b51` and `3db06065`. Every file the extraction record names is therefore the same in the tag as it was lifted, and the kit runs of section 8 are the runs against the fixed source. No kit was run again on 2026-12-30. Prism-RAG's current code no longer holds most of these parts: its agent runtime, tool plugins, sandbox, run host and hash-chained audit log were moved to Prism AI Studio or deleted (its work packages C3.3, C3.5 and C3.6; [its status](../../../../products/Prism-RAG/design/implementation/STATUS.md)); the outbound guard and the schema checker are still there. Its current tests therefore cannot serve as the kits. The kits are in the tag.
2. **The client contract (section 5): open, against a different description.** The contract `prism-rag-v1.contract.json` is as it was read on 2026-12-24 from the platform's `openapi/v1.json` at `aa0e3ad7`: nine operations under `/api/v1`. Prism-RAG's description has since been recorded again for the context layer, and serves its routes under `/rag/v1`; none of the contract's nine paths is in it (checked on 2026-12-30 against `products/Prism-RAG/Prism-RAG/openapi/v1.json`). Since 2026-12-29 the connection package pins `PrismAI.RAG.Client` 1.0.0, packed from the context layer's code. The contract, the fake built from it and the prerequisites `RAG-META`, `RAG-FORGET` and `RAG-USER` have to be read again against that description, which is the one Prism-RAG's first release will carry. This has not been done.
3. **The adoption trial (PLT-13): cannot be made as described.** The trial was a branch of Prism-RAG in which its agent runtime is replaced by Prism-Agents and Prism Gateway. Prism-RAG's agent runtime was not replaced: it was removed, with the assistants and canvas agents that used it, which moved to Prism AI Studio. Prism-RAG references no Prism-Agents package, and a test of its own fails the build if it does (`CarveOutTests`). The half of the trial that concerns Prism Gateway has happened in Prism-RAG's own plan: its model gateway is removed and Prism Gateway is its only path to a model (its work packages C2.1 to C2.3). What becomes of PLT-13 is open question 7 of the requirements (draft 0.11), for the owner.
4. **Review.** Unchanged: this record and the extraction record need a reviewer (PLT-11).

Gap G-4 says that Prism-RAG keeps its application features "if it adopts Prism-Agents". Those features left Prism-RAG with its application, for Prism AI Studio.
