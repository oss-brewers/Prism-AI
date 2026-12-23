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
