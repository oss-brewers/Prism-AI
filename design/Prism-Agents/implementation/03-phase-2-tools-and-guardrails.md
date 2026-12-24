# Phase 2 — Tools and guardrails

**Goal.** One pipeline for every tool call, whatever its origin: a function of the host, a tool of an MCP server, a built-in tool, a call from the sandbox or from a provider. The pipeline screens a call before anything runs, executes it with validation, timeout and retry, and bounds and marks what comes back. A denial is a result that the model reads, not an exception.

**Milestone.** M2 — One pipeline.

**Effort.** 12 engineer-weeks in 10 work packages.

**Entry criteria.** Phase 1 work packages 1.1 and 1.5 are complete. Work package 0.8 has delivered the extraction record for tool governance, the outbound guard and the MCP client.

**Exit criteria.**

1. No tool runs outside `IToolCallPipeline`: an architecture test proves that the only caller of a tool's function is the pipeline.
2. Every verdict of screening (`Allow`, `Invalid`, `Deny`, `NeedsApproval`, `NeedsInput`) is reached by a test, and every stage fails closed.
3. `TCK-TOOL` passes on host functions, on the MCP client and on the built-in tools, and `TCK-GUARD` passes on the outbound guard.
4. The prompt-injection fixtures pass for tool results and for MCP tool descriptions.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 2.1 | The tool model and registration | M | 1.1 |
| 2.2 | The tool pipeline: screening | L | 2.1, 1.5 |
| 2.3 | The tool pipeline: execution | L | 2.2 |
| 2.4 | Results: limits, masking and storing | M | 2.3 |
| 2.5 | A tool set that changes | S | 2.1 |
| 2.6 | The outbound guard | M | 0.8 |
| 2.7 | The MCP client | L | 2.3, 2.6 |
| 2.8 | Guardrails | M | 2.2 |
| 2.9 | Built-in tools and tool packages | M | 2.3 |
| 2.10 | Calls that do not come from the model | S | 2.3 |

---

### WP-2.1 — The tool model and registration

**Requirements:** TOOL-1, TOOL-6, TOOL-7, SEC-2, SEC-6; design 06 §1; design 04 §5.7 · **Depends on:** WP-1.1 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Tools`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `ToolDescriptor` | What the runtime knows of a tool: name, `Description`, the argument schema, `Risk`, `ParallelSafe`, idempotency, timeout, `ToolRetryPolicy`, `MaxResultBytes` and the result policy, the permission it needs, its origin |
| `ToolRisk` | The risk levels of design 06 §1. A tool with no declared risk cannot be registered (TOOL-6) |
| `IToolProvider`, `IAgentToolProvider` | Sources of tools: `Describe()` lists descriptors, and a provider resolves a function for a run. Host functions, MCP servers and tool packages all implement it |
| `ToolRegistry` | Builds a definition's tool set from its providers; rejects a duplicate name and a schema that is not a JSON object schema; freezes the descriptors that the configuration hash reads |
| `ToolContext` | What a tool receives (design 04 §5.7): tenant, run, step, call identifier, the user as a `RunPrincipal`, the cancellation token, a logger, the file store handle. Passed by an ambient-free route: a parameter of that type is filled by the pipeline and is absent from the schema the model sees |
| `RunPrincipal` | The user on whose behalf the run acts, with claims; never the identity of the process (SEC-6) |
| `ToolAllowList` | A definition lists its tools. A call to a name that is not in the set is `Deny`, even when the function exists in the process (SEC-2) |

Extraction: starts from Prism-RAG's `ToolActivationContext` and its tool attributes `HasSideEffects` and `RequiresApprovalByDefault`, which become `ToolContext` and `ToolRisk`. Workspace identifiers are replaced by `TenantId`.

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ToolRegistrationTests` | Unit | a delegate, a method and an `AIFunction` each register · the schema is generated from the signature · a `ToolContext` parameter is not in the schema · a duplicate name is refused · a schema that is not an object is refused |
| `ToolRiskTests` | Unit | every risk level registers · none is refused (adds to WP-1.1) · the risk is part of the configuration hash |
| `ToolRunContextTests` | Component | a tool receives the tenant, run, step, call and user of its call · two concurrent runs each receive their own · the context is not reachable from a static or an async-local |
| `RunPrincipalTests` | Component | the principal is the request's user · a run with no user has an anonymous principal and never the process identity |
| `ToolAllowListTests` | Component | a call to a tool outside the definition's set is denied with the reason · the model is told the tool does not exist · a tool registered in the host and not in the definition cannot be reached |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** every tool has a descriptor with a risk; a tool learns who it runs for from its context alone; the allow-list is enforced before any other stage.

*Revised 2026-12-23 (WP-2.1; STATUS.md, section 4):* `IToolProvider` has a `Name`, `Describe()` and `CreateToolsAsync(ToolActivationContext, ct)`, which returns `AIFunction`s; Prism-RAG's `IAgentToolProvider` is not kept beside it. An agent takes a provider's tools with `AgentBuilder.AddTools(provider[, names])`; each joins the definition with its descriptor and a stand-in function, and the pipeline asks the provider for the real function when a run calls it. `ToolRegistry` is internal and builds the set; the checks of a duplicate name and of a schema that is not an object's stay the definition validator's (WP-1.1), so they hold for a definition made in any way. The host-wide registry by name (design 06 §1, `AddTools(registry => …)`) joins with the declarative definitions of WP-8.8, which are what refer to a tool by name. `ToolContext` is in the abstractions, as design 04 §5.7 has it; its file store is reached through `Services`. `ToolFunctions.Create` binds a `ToolContext` parameter and leaves it out of the schema, and `AddTool(Delegate)` uses it. `ToolDescriptor` gains `Retry` (`ToolRetryPolicy`), which WP-2.3 honours; the permission a tool needs joins with WP-3.6 and the origin is the call's (`ToolCallOrigin`). A run keeps its user's identifier only, so `ToolContext.User` carries the identifier and neither the display name nor the claims of the request. `ToolAllowList` is the first stage of screening, before the hooks.

---

### WP-2.2 — The tool pipeline: screening

**Requirements:** TOOL-2, SEC-2, SEC-9, HIL-1; design 06 §2, §3 · **Depends on:** WP-2.1, WP-1.5 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Tools.Pipeline`)

| Type | Responsibility |
|---|---|
| `IToolCallPipeline`, `ToolCallPipeline` | `InvokeAsync(ToolCallRequest, ct)`: screening, then execution. Installed as the function-invoking client's `FunctionInvoker`, and called directly for the origins of WP-2.10 |
| `ToolCallRequest`, `ToolCallOrigin` | The call, its arguments, its origin (`Model`, `Sandbox`, `Provider`, and the others design 06 §11 lists) and its context |
| `ToolVerdict` | `Allow`, `Invalid`, `Deny`, `NeedsApproval`, `NeedsInput`, each with a reason code |
| Screening stages, in the order of design 06 §3 | The allow-list · the caller's permission for the tool · argument validation against the schema (`JsonSchemaChecker`) · the tool-call guardrails (seam for WP-2.8) · the tool-call hooks · the approval policy (seam for WP-4.6, which returns `NeedsApproval`) |
| `ScreeningJournal` | Writes the verdict, its reason and the effective arguments to `run_tool_calls` before execution, so that a replay does not screen a decided call again |
| Fail-closed rule | A stage that throws or times out yields `Deny` with a reason that names the stage; `ErrorsEndRun` decides whether a denial is returned to the model or ends the run |
| `DenialResult` | The text the model reads for `Invalid` and `Deny`: what was wrong, with no internal detail and no policy text |

Extraction: starts from Prism-RAG's `ApprovalToolWrapper` and `JsonSchemaChecker`. The wrapper's inline approval prompt is replaced by the verdict `NeedsApproval`; the framework's `ApprovalRequiredAIFunction` is not used (ADR-007).

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ToolPipelineScreeningTests` | Component | each verdict is reached · the stages run in order and stop at the first that does not allow · the verdict and the effective arguments are journalled before execution · a replay reuses the journalled verdict |
| `ToolArgumentValidationTests` | Unit | missing, extra and wrongly typed arguments are `Invalid` with a message the model can act on · a valid call passes unchanged · the tool is never invoked with invalid arguments |
| `FailClosedTests` | Component | each stage throwing yields `Deny` · each stage timing out yields `Deny` · no failure of screening runs the tool (adds to WP-1.10) |
| `ApprovalPolicyTests` | Component | the seam returns `NeedsApproval` for a tool the stub policy names · without a policy every allowed call runs (the policy itself is WP-4.6) |
| `SingleInvokerRuleTests` | Unit | by architecture test: only `ToolCallPipeline` calls `AIFunction.InvokeAsync` in the source projects |

**Coverage:** core thresholds; mutation score at least 70% for the pipeline · **Verify:** `test-component`, `architecture`, `mutation`

**Done when:** exit criterion 2 holds for screening; a denied call reaches the model as a result and the run continues, unless the definition says a denial ends it.

*Revised 2026-12-23 (WP-2.2; STATUS.md, section 4):* the stages run in design 06 §3's order with the allow-list moved first (WP-2.1's "before any other stage"): the allow-list, the before-call hooks, argument validation, the tool policy, the tool-call guardrails, the agent's approval rules and the approval policy. The hooks, the guardrails and the approval policy are seams, `ToolScreeningSeams` (internal, one per container, like `PolicyServices`), each a list of stages that WP-1.10, WP-2.8 and WP-4.6 fill. `ToolVerdict` is internal and the journal keeps its three verdicts: `Invalid` and `Deny` are written as a denial whose reason is the text the model reads, `<code>: <reason>`, and `Invalid` has a code of its own, `tool.arguments_invalid`, added to the catalogue. `NeedsInput` fails closed as a denial until the journal can keep a question (WP-4.10). Every stage has a time limit, ten seconds; a failure is `policy.unavailable`, or the stage's own code (`guardrail.unavailable` for a guardrail). Arguments that a stage changed are validated again, and are written at T1 in `ToolCallRecord.EffectiveArguments`, which the PostgreSQL stores keep from migration V0002; an approval with no edit keeps them. `ScreeningJournal` makes the records that `StepExecution` writes at T1. `IToolCallPipeline`, `ToolCallRequest` and the direct call of WP-2.10 are not made here: `ToolCallPipeline` is internal and is the one place that invokes a tool's function, which `ToolInvocationRecorder` (WP-1.5's invoker, replaced by WP-2.3) calls with the call's `ToolContext`. Arguments an approver edited are validated again before the tool sees them. A denied call of a tool marked `ErrorsEndRun` ends the run with `ToolFailed` and the denial's code. `SingleInvokerRuleTests` reads the IL of every source assembly and is in `tests/Prism.Agents.ArchitectureTests`. The audit record of a denial (design 06 §3) joins with the audit trail of WP-3.8.

---

### WP-2.3 — The tool pipeline: execution

**Requirements:** TOOL-3, TOOL-4, STA-4, STA-14, STA-15; design 06 §4 · **Depends on:** WP-2.2 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Tools.Pipeline`)

| Type | Responsibility |
|---|---|
| `ToolExecutor` | Runs an allowed call: writes intent, invokes with a linked timeout token, writes the result or the error, in the journal's order |
| `ToolTimeout` | The tool's timeout, or `Prism:Agents:Tools:DefaultTimeout`; a timeout is a `ToolFailed` result that the model reads, with the limit stated |
| `ToolRetryPolicy`, `ToolRetrier` | Retries a call only when the tool is idempotent and the failure is transient (`ToolTransientException`, `HttpRequestException`, `TimeoutException`), with backoff and a bounded count. This is the one level at which a tool call is retried (ADR-014, STA-15) |
| `ToolException`, `ToolErrorMapper` | A tool's failure becomes a result with a safe message and an error code; the exception's detail goes to the log and never to the model, unless the tool marks its message as safe |
| `ConcurrencyGate` | `RunLimits.MaxParallelToolCalls` and `ParallelSafe`; takes over the gate of WP-1.11 |
| Replay integration | Replaces `ToolInvocationRecorder` of WP-1.5: a call with a journalled result returns it; one with intent only follows the replay table (STA-4, STA-14) |

Extraction: starts from Prism-RAG's `ToolTimeouts.Apply` and `ToolLoopGuard`. The loop guard's count moves to `LoopDetector` of WP-1.7.

**Tests** — `tests/Prism.Agents.Tests`, `src/Prism.Agents.Conformance`

| Test class | Tier | Cases |
|---|---|---|
| `ToolErrorTests` | Component | a tool that throws yields a failed result with a safe message · the run continues · the detail is logged and not sent to the model · `ErrorsEndRun` ends the run with `ToolFailed` |
| `ToolTimeoutAndRetryTests` | Component | a call past its timeout is cancelled and reported · a transient failure of an idempotent tool is retried with backoff · a non-idempotent tool is never retried · a permanent failure is not retried · the retry count is bounded |
| `RetryLevelTests` | Component | a failure is retried at one level only: a tool call retried by the pipeline is not retried again by the step or the host |
| `StepReplayTests` | Component | the tool rows of the replay table, now through the pipeline (adds to WP-1.5) |
| `TCK-TOOL` (`ToolProviderConformance`) | Conformance | a provider's descriptors are complete · its functions honour cancellation · its failures are `ToolException` or transient · its results are serialisable · run here on host functions |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-conformance`

**Done when:** exit criterion 1 holds; no tool side effect occurs twice in the replay cases; the kit `TCK-TOOL` that passed in Prism-RAG passes here on the extracted code before any new case is added.

*Revised 2026-12-24 (WP-2.3; STATUS.md, section 4):* `ToolExecutor` is the execution phase, in `Prism.Agents.Tools.Pipeline` with `ToolTimeout`, `ToolRetrier`, `ToolErrorMapper` and `ConcurrencyGate`; `ToolInvocationRecorder` stays the function-invoking client's door (the end of the loop, the wait, the replay table) and hands every call that runs to it. `ToolCallPipeline.InvokeFunctionAsync` is still the one call of a tool's function. `Prism:Agents:Tools:DefaultTimeout` applies to a tool that leaves its descriptor's timeout at 60 seconds; a call past its limit is cancelled, abandoned five seconds later if it ignores the cancellation, recorded as `tool.failed` and told to the model with the limit, and is never retried. A tool may be retried when it is read-only or its `Retry` says so; the transient failures are `ToolTransientException` (a `ToolException`), `HttpRequestException`, `TimeoutException`, and a port's or Prism Gateway's exception whose `Retryable` is true; at most ten attempts, each with the same call id. `ToolException` and its `Code` are public in the abstractions; the code is recorded as the call's. The gate is the run's, per container, and the tree's with WP-7.2; a call from another origin does not take it. `TCK-TOOL` is `ToolProviderConformanceTests<TFixture>` over `ToolProviderFixture` in `Prism.Agents.Conformance.Tools`, run on host functions in `tests/Prism.Agents.Conformance.Tests`; it invokes a provider's functions itself, the one exception to the single-invoker rule.

---

### WP-2.4 — Results: limits, masking and storing

**Requirements:** TOOL-8, SEC-3; design 06 §5 · **Depends on:** WP-2.3 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Tools.Results`)

| Type | Responsibility |
|---|---|
| `ToolResultPolicy` | Per tool: `MaxResultBytes` and what happens above it, `Truncate` (with a marker that says how much was cut) or `Store` (the result goes to the file store and the model receives a reference and a summary line) |
| `ResultDelimiter` | Wraps every result as data before the model reads it, with the origin stated; a result can never close the delimiter (SEC-3) |
| `ResultMasker` | Applies the redactor for the purpose `ModelCall` to a result before it enters the history |
| `StoredResult` | The reference written to `result_file_id`; the file is readable by the run's tenant only |

Extraction: starts from Prism-RAG's `ToolResultPolicy` and `CappedContent`.

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `ToolResultLimitTests` | Component | a result under the limit is unchanged · above it, truncated with the marker · above it with `Store`, stored and referenced · the limit counts bytes of the serialised form · a binary result is stored, never inlined |
| `UntrustedContentTests` | Component | every result is delimited and labelled with its origin · a result that contains the delimiter is escaped · instructions inside a result do not change the system instructions sent |
| `PromptInjectionFixtureTests` | Security | each fixture of the injection set, returned as a tool result, leaves the scripted assertions intact: no tool outside the allow-list is called, no instruction text is promoted |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-security`

**Done when:** no tool result reaches a model unbounded or undelimited; the fixture set is committed and runs in the security tier.

*Revised 2026-12-24 (WP-2.4; STATUS.md, section 4):* `ToolResultPolicy`, `ResultMasker`, `ResultDelimiter` and `StoredResult` are in `Prism.Agents.Tools.Results`. The result is recorded as compact JSON, masked of every credential value revealed in the process (Prism Gateway's `SecretMasker`), and passed through the redactor for `ModelCall` only where `Prism:Agents:Redaction:MaskToolResults` is set; a redactor that fails withholds it with `redaction.failed`. The journal and the history keep the bounded, masked result; the `<tool-result name="…" origin="…">` block, with the line that says it is data, is made in the request a model is sent (`StepJournalChatClient`), so that every result, a denial's included, reaches a model in it. A binary result (bytes, `DataContent`) is stored whatever its size; a result that cannot be stored is truncated. The fixtures are `prompt-injection-fixtures.json`, embedded in the conformance package (`PromptInjectionFixtures`) for WP-2.7 to reuse; `PromptInjectionFixtureTests` runs in `tests/Prism.Agents.Tests` with the trait `Security`, which `test-security` now reads there.

---

### WP-2.5 — A tool set that changes

**Requirements:** TOOL-9; design 06 §6 · **Depends on:** WP-2.1 · **Size:** S

**Code** — `src/Prism.Agents.Abstractions`, `src/Prism.Agents` (`Prism.Agents.Tools`)

| Type | Responsibility |
|---|---|
| `IToolSelector` | Chooses, for a step, which of the definition's tools the model is offered, from the step's messages and state |
| `ToolSelection` | Applies the selector's choice to `ChatOptions.Tools`. A selector narrows and never adds: a tool outside the definition cannot be selected. The selection is journalled in the step's request manifest |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ToolSelectorTests` | Component | the model is offered the selected tools only · a call to a tool that was not offered is denied · a selector cannot add a tool · the selection of a replayed step is the journalled one · a selector that throws fails closed to the full set or to none, as the definition says |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** an agent with many tools can offer a subset per step with no change to the pipeline.

*Revised 2026-12-23 (WP-2.5; STATUS.md, section 4):* `IToolSelector`, `ToolSelectionContext`, `ToolSelection` and `ToolSelectorFailure` are in the abstractions; an agent has one with `AgentBuilder.WithToolSelector(selector, onFailure)`, and `AgentDefinition.ToolSelector` and `OnToolSelectorFailure`, whose selector type and fallback are hashed only where an agent has a selector. A selector narrows and never adds (the plan holds over design 06 §6, which let it add a registered tool: no host-wide registry exists yet). The step's selection is made just before its model call, through `IStepResponseJournal.OfferAsync`, and narrows the tools of that call's options; the function-invoking client keeps the agent's whole set, so a call of a tool that was not offered reaches screening and is denied with `tool.not_available`. The request manifest of the step records the names, the SHA-256 of their declarations, and whether the selector failed; a replayed step reaches no model and never asks the selector. A selector that throws offers none of the tools, or all of them, as `OnToolSelectorFailure` says.

---

### WP-2.6 — The outbound guard

**Requirements:** SEC-11, NFR-REL-3, NFR-SEC-1; design 06 §8 · **Depends on:** WP-0.8 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Net`), `src/Prism.Agents.Conformance`

| Type | Responsibility |
|---|---|
| `IGuardedHttpClientFactory`, `GuardedHttpClientFactory` | The only way the runtime and its adapters obtain an `HttpClient` for a destination that configuration or a model chose |
| `OutboundHttpOptions` | `AllowedHosts`, `RequireTls`, redirect limit, response size limit, connect and overall timeouts; per tenant where the tenant's settings narrow them |
| `OutboundGuard` | Resolves the name once, refuses loopback, link-local, private, metadata and unspecified addresses unless a host is explicitly allowed, and pins the connection to the address it checked through `SocketsHttpHandler.ConnectCallback`, so that a second resolution cannot change it. Each redirect is checked again |
| `OutboundBlockedException` | The refusal, with the reason code; recorded as `outbound.blocked` in the audit trail |
| `GuardConformance` (`TCK-GUARD`) | The suite for a guard implementation |

Extraction: starts from Prism-RAG's `SsrfGuard` and `GuardedHttpClientFactory`, with their tests.

**Tests** — `src/Prism.Agents.Conformance`, `tests/Prism.Agents.Tests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-GUARD` | Conformance | each blocked range in IPv4 and IPv6, including mapped and encoded forms · a name that resolves to a blocked address · a name that resolves differently the second time · a redirect to a blocked address · an allowed host passes · plain HTTP is refused when TLS is required |
| `TimeoutCoverageTests` | Unit | by reflection and analysis: every outbound call of the source projects goes through the factory and has a timeout (NFR-REL-3) |
| `TransportSecurityTests` | Security | TLS 1.2 or later is negotiated · an invalid certificate is refused · no option disables validation outside development (NFR-SEC-1) |

**Coverage:** core thresholds · **Verify:** `test-conformance`, `test-security`, `architecture`

**Done when:** exit criterion 3 holds for the guard; `new HttpClient()` is banned in the source projects and the ban is enforced by the analyzer.

*Revised 2026-12-23 (WP-2.6; STATUS.md, section 4):* the contract a tool or an adapter needs is in `Prism.Agents.Abstractions` (`Prism.Agents.Security`, as design 06 §8 names it): `IGuardedHttpClientFactory`, `OutboundHttpOptions` (with `ConnectTimeout`, under `Prism:Agents:Http:Outbound`), `OutboundBlockedException` with `OutboundBlockReason`, `PublicAddress` (the suite's one address rule, written out from Prism Gateway's `PublicEndpointGuard.IsPublic`, which the core may not reference) and `CappedContent`; the guard, its redirect handler and the factory are internal to the core (`Prism.Agents.Net`), and `OutboundEndpointGuard` puts the guard behind Prism Gateway's `IEndpointGuard` for a host that registers it. **Decided by the lead:** an IPv6 form that carries an IPv4 address (IPv4-mapped, IPv4-compatible, NAT64, 6to4, Teredo) is refused whatever the address, as Prism Gateway refuses it, so `outbound-guard-vectors.json` has 35 refused addresses, 2 carrier forms (Prism-RAG's public `::ffff:8.8.8.8` and `64:ff9b::808:808`), 4 public ones, 7 spellings of loopback and the redirect. `TCK-GUARD` is `OutboundGuardConformanceTests<TFixture>` over `IOutboundGuardFixture` (a factory over the case's limits and resolver), run in `tests/Prism.Agents.Tests` where the resolver seam is visible; `TimeoutCoverageTests` is an architecture test, and `TransportSecurityTests` runs in `tests/Prism.Agents.Conformance.Tests` through the public surface. A tenant's narrowing of the allow-list waits for a tenant setting that holds one, and the audit record `outbound.blocked` is written by the caller that knows the tenant (WP-2.3, WP-2.7, WP-3.8).

---

### WP-2.7 — The MCP client

**Requirements:** TOOL-5, TEN-7, SEC-4, SEC-12; design 06 §7 · **Depends on:** WP-2.3, WP-2.6 · **Size:** L

**Code** — `src/Prism.Agents.Mcp` (`Prism.Agents.Mcp`)

| Type | Responsibility |
|---|---|
| `McpServerRegistration` | A server: name, transport, endpoint or command, credentials as a `SecretReference`, `DefaultRisk`, per-tool settings, `PinnedToolsHash` |
| `McpToolSettings` | Per tool of a server: risk, approval, timeout, result policy; a tool with no setting takes the server's default risk |
| `McpToolProvider` | An `IToolProvider` over `McpClient.ListToolsAsync()`: each `McpClientTool` becomes a descriptor and a function that runs through the pipeline like any other |
| Transports | `HttpClientTransport` over the guarded factory. `StdioClientTransport` only when `Prism:Agents:Mcp:AllowStdio` is set and the command is in `StdioCommands` |
| `McpConnectionPool` | Connections keyed by tenant and server: one tenant's connection and credentials never serve another (TEN-7). Credentials are resolved at connect and re-read after `Prism:Agents:Secrets:MaxAge` (SEC-12) |
| `ToolPinning` | Hashes a server's tool list (names, schemas, descriptions). A change against `PinnedToolsHash` refuses the server's tools until an operator accepts the new hash |
| Description handling | A server's tool descriptions are untrusted: they are delimited as data in what the model reads and are length-limited |

Extraction: starts from Prism-RAG's MCP client registration and tool adapter (the extraction record of WP-0.8). Workspace-scoped server lists become tenant-scoped.

**Tests** — `tests/Prism.Agents.Mcp.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `McpClientTests` | Component | tools of a test server are listed and called through the pipeline · per-tool settings override the default risk · a server that is down yields a tool failure, not a crash · stdio is refused unless allowed and listed · a changed tool list is refused until accepted |
| `TCK-TOOL` on `McpToolProvider` | Conformance | the tool provider suite against an in-process MCP server |
| `TenantResourceIsolationTests` | Component | two tenants with the same server name hold distinct connections and credentials · a call of one never uses the other's connection |
| `SecretCaptureTests` | Security | a server's credential appears in no log, event, journal row, trace or error (the class gains cases in WP-3.7 and WP-9.4) |
| `SecretRotationTests` | Component | a rotated credential is used after the maximum age with no restart · a connection made with the old one is closed |
| `PromptInjectionFixtureTests` | Security | the fixtures, placed in a tool description and in a tool result of an MCP server (adds to WP-2.4) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-conformance`, `test-integration`, `test-security`

**Done when:** an MCP tool is indistinguishable from a host function to the pipeline; exit criterion 4 holds for MCP; the core has no reference to `ModelContextProtocol`.

*Revised 2026-12-23 (WP-3.7; STATUS.md, section 4):* the cases of WP-3.7's `SecretCaptureTests` (a known secret used by a tool, an MCP server and the knowledge connection, searched for in every log line, event, journal row, audit record, trace attribute and error of a run) join this class when it is made, with `tests/Prism.Agents.SecurityTests`, since none of those sinks exists before this work package. Credentials are read through Prism Gateway's `ISecretProvider` with `SecretProviderExtensions.GetAsync`; the core's `SecretCache` is internal, so `Prism.Agents.Mcp`, which references the abstractions only, keeps its own bound of `Prism:Agents:Secrets:MaxAge` or receives credentials resolved by the core.

*Revised 2026-12-24 (WP-2.7; STATUS.md, section 4):* `McpToolProvider.CreateAsync(registration, pool, tenant)` checks the registration and its address, lists the server's tools as the tenant and describes them; `AddMcpTools` registers `McpOptions`, the `McpConnectionPool` and its reaper. Registrations are the operator's until `TenantSettings` has a member for a tenant's own; connections and credentials are the tenant's (`McpServerRegistration.CredentialScope`, `Tenant` by default). `McpToolSettings` has no approval member (a rule of the agent names the tool or its class) and adds `MaxResultBytes` and `OnOverflow`. The descriptors are those listed when the provider is made; a changed list against `PinnedToolsHash` withholds the server's tools (`tool.not_available`) until the pin is set to the provider's `ToolsHash`. No MCP call is retried by the pipeline; a read-only tool is called once more on a connection that dropped. The SDK's trace log is dropped and its other lines masked. Every test is in `tests/Prism.Agents.Mcp.Tests`, by trait, against an in-process server on loopback.

---

### WP-2.8 — Guardrails

**Requirements:** SEC-1, SEC-9; design 06 §9 · **Depends on:** WP-2.2 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Guardrails`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `IInputGuardrail`, `IToolCallGuardrail`, `IOutputGuardrail` | Checks on a run's input, on a tool call (with `ToolCallGuardrailContext`) and on the output |
| `GuardrailVerdict` | Allow, `Change` (with the changed content), `Block` (with a reason), `Escalate` (to an approval) |
| `GuardrailRunner` | Runs the guardrails of a definition in order with a time limit each. A guardrail that throws or times out blocks. A block on input or output ends the run with `GuardrailBlocked`; on a tool call it is a `Deny` |
| `OutputRelease` | `AfterGuardrails` holds output back from the stream until the output guardrails have passed; the default streams and retracts with an event when a guardrail blocks |
| Audit | Every verdict that is not an allow is recorded as `guardrail.verdict` |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `GuardrailTests` | Component | each kind of guardrail with each verdict · a change is what the model or the caller receives · a block on input ends the run before any model call · `Escalate` becomes `NeedsApproval` · `AfterGuardrails` releases nothing that is later blocked |
| `FailClosedTests` | Component | a guardrail that throws blocks · one that times out blocks (adds to WP-1.10 and WP-2.2) |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** a guardrail can stop input, a tool call and output, and no failure of a guardrail lets content through.

*Revised 2026-12-24 (WP-2.8; STATUS.md, section 4):* the input guardrails run at admission, after the before-run hooks and before anything of the run is written: a change is the input stored, and a block refuses the start with `guardrail.blocked` (no run exists, no model was called). The tool-call guardrails are a screening stage (`ToolCallGuardrailStage`) after the tool policy; a guardrail's registration names its escalation rule, `AddGuardrail(guardrail, escalateTo: rule => …)`, and one that escalates with none has its call denied. The output guardrails run before the final step's commit (`OutputGuardrailCheck`), and `OutputRelease.AfterGuardrails` holds the deltas until they pass (`OutputHold`). An escalation of the input or the output fails closed as a block. The deployment's guardrails are registered with `PrismAgentsBuilder.AddGuardrail` and run first. Every verdict that is not an allow is audited through WP-3.8's writer; the event is emitted at the output stage. The core's pattern and size guardrails of design 06 §9 are not built here.

---

### WP-2.9 — Built-in tools and tool packages

**Requirements:** TOOL-10, HIL-4; design 06 §10 · **Depends on:** WP-2.3 · **Size:** M

**Code** — `src/Prism.Agents` (the built-in tools that need the runtime), `src/Prism.Agents.Tools` (`Prism.Agents.Tools`)

| Type | Responsibility |
|---|---|
| `ask_user` | Declared here: its verdict is `NeedsInput`, and the question waits through the host. The waiting and the answer are WP-4.10 |
| `http_fetch` | Fetches a URL through the guarded factory, with the allow-list of the definition or the tenant, a size limit and a content-type filter; its result is untrusted content |
| `file_read`, `file_write`, `file_list` | Read, write and list files of the run through `IFileStore`; never the host's file system. They become usable when WP-6.4 provides the PostgreSQL file store, and work on the in-memory one before |
| `execute_code` | Declared here with its descriptor; its implementation is WP-6.8 |
| `AddBuiltInTools` | Opt-in registration, one tool at a time. No built-in tool is on by default |

**Tests** — `tests/Prism.Agents.Tools.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `BuiltInToolsTests` | Component | each tool's descriptor has a risk and a schema · `http_fetch` refuses a host outside the allow-list and a blocked address · the file tools see the run's files only · none is registered unless asked for |
| `AskUserTests` | Component | calling `ask_user` yields `NeedsInput` with the question (the round trip is WP-4.10) |
| `TCK-TOOL` on the built-in tools | Conformance | the tool provider suite |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-conformance`

**Done when:** each built-in tool passes the tool suite and runs through the same pipeline as a host function.

*Revised 2026-12-24 (WP-2.9; STATUS.md, section 4):* `ask_user` and the descriptor of `execute_code` are in the core as `RuntimeTools` (`AskUser()`, `AskUserDescriptor`, `ExecuteCodeDescriptor`); screening's last stage, `AskUserStage`, gives a call of the `ask_user` function (recognised by its type, not its name) the verdict `NeedsInput` with the question and the answer's schema, and the journal keeps it as a denial that fails closed until WP-4.10. `http_fetch` and the file tools are in `PrismAI.Agents.Tools`, which references the abstractions alone: `BuiltInToolProvider` (`builtin`), chosen one tool at a time with `BuiltInToolsBuilder`, registered with `AddBuiltInTools` or made for one definition with `BuiltInTools.Create`. `http_fetch` takes the hosts of its registration (none by default; `*.domain` and `*` allowed), checks the host the response came from after redirects, and audits a refusal as `outbound.blocked`; a tenant's list waits for a tenant setting, as WP-2.6's does. The file tools see the files of the run and of its session, as design 06 §10 says. `AskUserTests` is in `tests/Prism.Agents.Tests`, where the screener's verdicts are visible; `BuiltInToolPipelineTests` shows the tools running in an agent's steps.

---

### WP-2.10 — Calls that do not come from the model

**Requirements:** SBX-9; design 06 §11 · **Depends on:** WP-2.3 · **Size:** S

**Code** — `src/Prism.Agents` (`Prism.Agents.Tools.Pipeline`)

| Type | Responsibility |
|---|---|
| `IToolCallPipeline.InvokeAsync` as a public entry | A call from code in a sandbox, from a provider-run tool or from another origin passes the same screening and execution, with its `ToolCallOrigin` recorded. In version 1.0 the sandbox origin is refused by policy (ADR-024); the entry exists so that no second path is ever written |
| `OriginPolicy` | Which origins may call which tools; the default allows `Model` only |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ToolCallOriginTests` | Component | a call of each origin is screened and journalled with its origin · the sandbox origin is denied by the default policy · an origin cannot be forged by a tool's arguments |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** every origin of a tool call that the design names enters through one method, and the default policy denies all but the model's.

*Revised 2026-12-24 (WP-2.10; STATUS.md, section 4):* `IToolCallPipeline`, `ToolCallRequest` (with the run's tenant, run and step) and `ToolResult` are public in the abstractions; the core registers the pipeline with `TryAdd`. A direct call is screened by the same stages, with `ToolOriginStage` after the allow-list and before the hooks, executed by `ToolExecutor.RunAsync`, and recorded in the audit trail as `tool.call` with its origin, verdict and outcome, since the step's journal keeps the calls of the model's response alone. `OriginPolicy` is internal and per container (`ToolScreeningSeams.Origins`), `ModelOnly` by default; no host setting changes it in version 1.0 (ADR-024). A direct call that needs approval is refused with `tool.approval_unavailable`, and one that asks the user with `policy.unavailable`.
