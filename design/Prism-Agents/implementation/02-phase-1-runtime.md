# Phase 1 — The runtime, in process

**Goal.** The agent runtime, complete in one process: an agent is defined and versioned, a run advances one journalled step at a time above a chat client from Prism Gateway, it streams events, honours its limits, can be cancelled, and reports why it ended. Storage is in memory and the host is the in-process host.

**Milestone.** M1 — An agent runs.

**Effort.** 18 engineer-weeks in 13 work packages.

**Entry criteria.** Phase 0 is complete. `GW-1.0` has arrived, or a build of Prism Gateway is on the local feed with its testing package.

**Exit criteria.**

1. The quick-start program of [design 01](../design/01-solution-structure-and-conventions.md), section 6, runs an agent with one tool against the scripted model and against a real model, with no other service.
2. `TCK-STORE` passes on the in-memory stores, and `TCK-RUNHOST` passes on the in-process host with the capabilities it declares.
3. Every row of the replay table of [design 04](../design/04-agent-runtime.md), section 5.4, is a passing test.
4. Every value of `RunEndReason` that phase 1 can produce is reached by a test.
5. The streaming path delivers the first token within the budget of NFR-PERF-2 in the component tier.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 1.1 | Agent definition, builder and build-time checks | M | 0.3 |
| 1.2 | The catalogue, versions and the configuration hash | M | 1.1 |
| 1.3 | Store interfaces and the in-memory stores | L | 0.3 |
| 1.4 | Model access: the chain above Prism Gateway | L | 1.3, GW-1.0 |
| 1.5 | The stepper and the step journal | XL | 1.3, 1.4, 0.5 |
| 1.6 | Starting a run: the request, admission and idempotent start | M | 1.2, 1.3 |
| 1.7 | Limits, budgets and the reasons a run ends | M | 1.5 |
| 1.8 | The run-host port and the in-process host | L | 1.5 |
| 1.9 | Events, the streaming path and the result | M | 1.8 |
| 1.10 | Hooks | M | 1.5 |
| 1.11 | Structured output, inputs, parallel calls, cancellation and dry run | M | 1.5 |
| 1.12 | An agent as a framework agent, and governing one that exists | M | 1.8 |
| 1.13 | Reading and controlling runs | M | 1.8 |

---

### WP-1.1 — Agent definition, builder and build-time checks

**Requirements:** AGT-1, AGT-4, EXT-3, MDL-4, TOOL-6; design 04 §2, §2.4 · **Depends on:** WP-0.3 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents`), `src/Prism.Agents` (`Prism.Agents.Definition`)

| Type | Responsibility |
|---|---|
| `AgentDefinition` | The immutable description of an agent: `Name`, `Version`, `Instructions`, `Model` (a `ModelTarget` of Prism Gateway), `FallbackModels`, `Parameters`, tools, context providers, guardrails, hooks, `Limits`, `Approvals`, `Output`, `Sandbox`, `Knowledge` |
| `AgentBuilder` | The fluent builder: `WithInstructions`, `UseModel`, `WithFallback`, `AddTool`, `AddContextProvider`, `WithLimits`, `WithOutput<T>()`, `RequireApproval`, `Build()` |
| `ModelParameters` | Temperature, top-p, maximum output tokens, reasoning effort, `Additional`; mapped to `ChatOptions` in WP-1.4 |
| `RunLimits` | `MaxSteps`, `MaxTokens`, `MaxCost`, `MaxActiveTime`, `MaxParallelToolCalls`, `MaxDepth`, `MaxAgents`, `RepeatedCallLimit`, `MaxOutputRepairs`; defaults and the deployment ceiling `Prism:Agents:Limits:Ceiling` |
| `AgentDefinitionValidator` | Every check of design 04 §2.4, returning every `ConfigurationError` at once: a name that is not a valid identifier, a limit above the ceiling, a tool with no declared risk, two tools with one name, an output type with no schema, a capability the model lacks (checked against the catalogue when one is reachable), code execution with no sandbox policy |
| `AddAgent` | Registers a definition, or a factory of one, with the composition builder |

*Revised 2026-12-23 (STATUS.md, section 4):* `AgentDefinition.Model` is a `ModelTarget` (design 05 §3), and the definition's guardrails, hooks, sandbox and knowledge join with WP-2.8, WP-1.10, WP-6.x and WP-5.x. `AgentBuilder` is in the core, beside the validator; its `Build()` makes the checks that need nothing of the host, and the ceiling and the catalogue are checked when the host starts. `AddAgent` starts the builder from the deployment's default limits.

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentDefinitionTests` | Unit | the builder yields the definition given · a definition is immutable and equal by value · every option has the default of design 04 §2 · `Build()` without a model fails |
| `AgentBuildValidationTests` | Unit | one case for each check of §2.4 · every error is reported at once · each error names the member and the fix · a limit above the ceiling is refused, one equal to it accepted · a tool that needs a capability the model lacks is refused when the catalogue is known and deferred when it is not |
| `RunLimitsTests` | Unit | defaults · the ceiling narrows a definition's limits and never widens them · a negative or zero limit is invalid |
| `ToolRiskTests` | Unit | a tool registered with no risk is refused at build · the risk travels with the definition (the pipeline's use of it is WP-2.1) |

**Coverage:** core thresholds · **Verify:** `test-unit`, `api-baseline`

**Done when:** an invalid definition cannot be built, and the exception lists every problem; the public shape of `AgentDefinition` is in the API baseline.

---

### WP-1.2 — The catalogue, versions and the configuration hash

**Requirements:** AGT-16, STA-16; design 04 §2.1, §2.2 · **Depends on:** WP-1.1 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Definition`)

| Type | Responsibility |
|---|---|
| `AgentConfigurationHasher` | The canonical serialisation of a definition and its SHA-256: instructions, model target, parameters, the descriptors of tools (name, schema, risk), limits, approval rules, output schema. Delegates and instances contribute their declared identity, not their code |
| `IAgentCatalog`, `AgentCatalog` | Resolves a definition by name, and by name and version; lists what is registered. Holds several versions of one name |
| `IAgentDefinitionSource` | The extension point from which the catalogue loads definitions; the default reads the registrations of `AddAgent` |
| `AgentVersionRegistrar` | On first use of a version, records `agent_name`, `version`, `config_hash`, `first_seen_at` and updates `last_seen_at` through the store interface of WP-1.3 |
| `AgentVersionUnavailable` handling | A run whose version the catalogue no longer holds ends with `RunEndReason.AgentVersionUnavailable`, and is not migrated to another version |

*Revised 2026-12-23 (STATUS.md, section 4):* the versions are recorded through `IAgentVersionStore`, in the namespace `Prism.Agents`: `agent_versions` is not tenant-owned, so it is not among the tenant-scoped interfaces of WP-1.3. The handling of an unavailable version is `RunAgentResolver`, which says that the run must end; the stepper of WP-1.5 ends it when it enters the run.

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentVersionHashTests` | Unit | the hash is stable across processes and platforms (snapshot) · each hashed member changes the hash · a member that is not hashed does not · the order of tools does not matter · the version defaults to the hash when none is given · an explicit version with a changed hash is reported as a conflict |
| `AgentVersionGoneTests` | Component | a run that resumes when its version is gone ends with `AgentVersionUnavailable` · a run in flight keeps its version when a new one is registered · a new run takes the newest version |
| `AgentCatalogTests` | Unit | lookup by name and by version · an unknown name is `NotFound` · two sources that define one name and version with different hashes fail start-up |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** the hash snapshot is committed; changing an agent's instructions yields a new version with no code change; the catalogue is the only way the runtime reaches a definition.

---

### WP-1.3 — Store interfaces and the in-memory stores

**Requirements:** STO-1, STO-2, STO-5, TEN-1, TEN-3, DX-1, EXT-7; design 02 §3, §11; design 03 §6 · **Depends on:** WP-0.3 · **Size:** L

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Stores`), `src/Prism.Agents` (`Prism.Agents.Stores.InMemory`), `src/Prism.Agents.Conformance`

| Type | Responsibility |
|---|---|
| `IRunStore` | Creates a run, reads it, updates the projection (status, counters, end reason), finds by idempotency key, lists a session's runs |
| `IStepJournal`, `StepCommitResult` | The writes T0 to T5 of design 02 §6: opens a step, records the model response, records each tool call's intent and result, commits the step. `CommitAsync` is conditional on `next_step` and returns `Committed`, `AlreadyCommitted` or `Superseded` |
| `ISessionStore` | Sessions and their ordered messages; append is conditional on `next_seq` |
| `ITenantStore` | Tenants, settings, the quota for concurrent runs and its usage |
| `IAuditStore`, `IFileStore`, `IManagementReader` | Declared here with their members; the audit and file implementations arrive in WP-3.8 and WP-6.4, with in-memory versions here |
| `InMemoryRunStore`, `InMemoryStepJournal`, `InMemorySessionStore`, `InMemoryTenantStore`, `InMemoryAuditStore`, `InMemoryFileStore` | Thread-safe implementations, keyed by tenant first. Enabled by default, and refused in production unless `Prism:Agents:Stores:InMemory` allows them |
| `StoreConformance` (`TCK-STORE`) | Abstract test classes in the conformance package, one for each interface, with a factory method that a store implements |

*Revised 2026-12-23 (STATUS.md, section 4):* the namespaces are `Prism.Agents.Storage` and `Prism.Agents.Storage.InMemory`, as design 02 §3 and the architecture rules have them. The journal's members are design 02 §3's (`RecordResponseAsync`, `RecordDecisionsAsync`, `MarkCallStartedAsync`, `RecordResultAsync`, `CommitStepAsync`). The suites are `RunStoreConformanceTests<TFixture>` and its siblings (design 03 §6), over one fixture, `IStoreFixture`, whose one factory method returns the adapter's six stores. `StepCommitTests`, `SchemaTenantColumnTests` and `EmbeddedRuntimeTests` are in `tests/Prism.Agents.Conformance.Tests`; the tests of the in-memory stores that need access past the interfaces (a tampered audit chain, a corrupted file, the capacity) are `InMemoryStoreTests` in `tests/Prism.Agents.Tests`.

The usage ledger is not here: it is Prism Gateway's. A step keeps the usage of its own model call in the journal.

**Tests** — `src/Prism.Agents.Conformance`, `tests/Prism.Agents.Conformance.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-STORE` (`RunStoreConformance`, `StepJournalConformance`, `SessionStoreConformance`, `TenantStoreConformance`, `AuditStoreConformance`, `FileStoreConformance`) | Conformance | create and read · a read with another tenant's identifier finds nothing · the idempotency key is unique per tenant · the step commit is conditional and each of its three results is reached · two writers on one step: one commits, one is `Superseded` · session append keeps order under contention · listing is paged and stable |
| `StepCommitTests` | Unit | every sequence of the writes T0 to T5 that the journal accepts, and each it refuses · a commit after a commit is `AlreadyCommitted` and changes nothing |
| `SchemaTenantColumnTests` | Unit | every record type of a store interface carries a `TenantId` (the SQL half of TEN-1 is WP-3.1) |
| `ConformanceKitSelfTests` | Conformance | each suite fails against a deliberately broken store: one that ignores the tenant, one that commits unconditionally, one that loses order |
| `EmbeddedRuntimeTests` | Component | the runtime starts with no database and no external service (DX-1) · in-memory stores are refused when the environment is production and the option is not set |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-conformance`

**Done when:** `TCK-STORE` passes in memory; the kit's self-tests prove that it catches the three broken stores; an adapter author can run the kit with one factory method, as the worked example of design 03 §8 shows.

---

### WP-1.4 — Model access: the chain above Prism Gateway

**Requirements:** MDL-1, MDL-2, MDL-3, MDL-5, MDL-6, MDL-7, MDL-8, MDL-9, GWY-1 to GWY-4, GWY-7; design 05 · **Depends on:** WP-1.3, GW-1.0 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Models`)

| Type | Responsibility |
|---|---|
| `StepModelClientFactory` | Obtains the chat client for one step from `IModelGateway.GetChatClientAsync` with a `ModelRequest`: `Tenant`, `Target` from `AgentDefinition.Model`, `Fallbacks` from `FallbackModels`, `Requires` from what the step needs (tools, structured output, images), `Deadline` from the run's remaining active time, and `Use.Tags` for the run, the session, the agent and the step (GWY-7) |
| `BudgetChatClient` | Refuses a call that would exceed the run's remaining tokens or cost, using the catalogue's estimate before the call and `ModelCallUsage` after it |
| `ContextStrategyChatClient` | The seam for WP-5.2. In this phase it passes messages through and enforces the context-window guard only |
| `StepJournalChatClient` | The seam for WP-1.5: journals the response before anything acts on it |
| `ModelParameterMapper` | `ModelParameters` to `ChatOptions`, with `Additional` passed in `AdditionalProperties`; a parameter the model's descriptor does not support is dropped with a warning or refused, as design 05 §4 says |
| `ModelErrorMapper` | Each `ModelException` of Prism Gateway to an `AgentError` and an end reason: `ModelFailed`, `QuotaExhausted`, or a refusal at admission. No retry here: retry and fallback are the gateway's, and a step is retried at one level only (ADR-014) |
| `StepUsage` | Reads `response.GetGatewayUsage()` into the step record: model, attempts, tokens by kind, cost, currency, price version, duration, `FailedOver` |
| `AddPrismAgents` wiring | Requires an `IModelGateway`; fails start-up with a `ConfigurationError` that says to call `AddPrismGateway` when none is registered |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ModelAccessTests` | Component | the request carries tenant, target, fallbacks, requirements, deadline and all four tags · one request for each step, none shared across tenants · no `IModelGateway` registered fails start-up with the fix |
| `ModelCapabilityTests` | Unit | a step that needs tools asks for the capability · a model without it is refused before the call with `model.capability_missing` mapped to `ModelFailed` |
| `ModelRetryTests` | Component | a transient failure that the gateway recovered is one step with `Attempts` above one · a failure after the gateway's retries ends the step, and the stepper does not call again · the deadline passed is the run's remaining time |
| `ModelFallbackTests` | Component | the definition's fallbacks reach the request in order · a response from a fallback records `FailedOver` and the model that answered |
| `ModelParameterTests` | Unit | every parameter maps to its `ChatOptions` member · `Additional` is passed through · an unsupported parameter follows the descriptor |
| `UsageAndCostTests` | Component | tokens by kind and cost reach the step record and the run's totals · a response with no usage is recorded as unknown, not zero · the price version is kept |
| `PromptCacheTests` | Component | the caching hint of the definition reaches the request · cached tokens are reported apart |
| `ThirdPartyProviderSampleTests` | Samples | an agent runs on a provider that a third party registered with Prism Gateway, with no change in Prism-Agents (MDL-3) |
| `BudgetChatClientTests` | Unit | a call within budget passes · one whose estimate exceeds the remaining budget is refused with the reason · usage after the call reduces the budget |

*Revised 2026-12-23 (STATUS.md, section 4):* the host calls `AddPrismGateway`, because the core may reference Prism Gateway's abstractions only; start-up fails with the fix when the host has agents and no `IModelGateway`, and a host with no agent starts without one. `StepUsage` gains the cache-write and reasoning tokens, and the reader of the gateway's usage is `StepUsageReader`, which makes a `ModelCallReport`. `StepJournalChatClient` records and replays through a seam that the stepper implements over `IStepJournal`; the barrier stays WP-1.5's. A reasoning effort or the caching hint (`Parameters.Additional[GatewayKeys.PromptCacheHint]`) that a model of the route does not declare is dropped with a warning, and an effort that names no effort is refused. Six codes of Prism Gateway join the catalogue so that its code reaches the error unchanged. `ModelChainTests` and `ModelErrorMapperTests` are added; the chain's factory is built by the stepper, not taken from the container.

Conformance of the providers themselves is Prism Gateway's suite `TCK-MODEL-CHAT`. Design 14 still calls it `TCK-MODEL`; work package 9.2 runs it for Anthropic, OpenAI and Ollama as a release criterion (MDL-2, MDL-10).

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `architecture`

**Done when:** no type of Prism-Agents retries a model call, holds a price or names a provider; a step's usage and cost come from the gateway's response alone; the chain is built in the order `FunctionInvokingChatClient` → `StepJournalChatClient` → `ContextStrategyChatClient` → `BudgetChatClient` → the gateway's client.

---

### WP-1.5 — The stepper and the step journal

**Requirements:** AGT-2, STA-4, STA-13, STA-14, STO-5; design 04 §5; design 02 §6 · **Depends on:** WP-1.3, WP-1.4, WP-0.5 · **Size:** XL

**Code** — `src/Prism.Agents` (`Prism.Agents.Runtime`)

| Type | Responsibility |
|---|---|
| `IRunStepper`, `RunStepper` | `AdvanceAsync(RunCursor, IRunSegment, ct)`: advances a run by exactly one step and returns a `StepOutcome` (`Continue`, `Wait`, `Suspend`, `Finished`). Stateless between calls: everything it needs is in the cursor and the journal |
| `RunCursor` | The serialisable position of a run: run, tenant, agent version, next step, format version. Small enough for a host's checkpoint |
| `InnerAgentFactory` | Builds the framework's `ChatClientAgent` for a step with `UseProvidedChatClientAsIs`, the definition's tools as wrapped functions, and the chain of WP-1.4 |
| `StepJournalChatClient` | The barrier of design 04 §5.3: writes the model's response to the journal before the function-invoking client sees it, and on replay returns the journalled response instead of calling the model |
| `StepBarrier` | Ends the loop after one model response and its tool calls. Implemented as the probe showed is needed: `Terminate` alone does not suffice, so the barrier also answers the loop's next model call from the journal |
| `StepReplayPlanner` | Reads the journal for the step and decides, for each row of the replay table of §5.4, what is skipped, what is repeated and what needs a person: a tool call with a recorded result is not run again; one with intent and no result is run again only if it is idempotent, and otherwise the step waits or fails as its policy says |
| `ToolInvocationRecorder` | Writes a tool call's intent before it runs and its result after it; this is the seam the tool pipeline of phase 2 takes over |
| `StepCommitter` | Commits the step conditionally. `AlreadyCommitted` is success. `Superseded` abandons the segment without side effects |
| `PrismAgentSession` | The framework session of a run: identifiers and the state bag the inner agent needs |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentLoopTests` | Component | text only: one step, finished · one tool call then an answer: two steps · several tool calls in one response are one step · a response with no content and no call ends as the design says |
| `StepExecutionTests` | Component | each write T0 to T5 happens in order · exactly one model call for a step that is not replayed · the cursor after a step points at the next · the stepper keeps no state between two calls |
| `StepBarrierTests` | Component | the loop does not make a second model call in one step · a tool that asks to terminate ends the step · the barrier holds on the streaming path · each behaviour B1 to B11 that the barrier depends on has a case |
| `StepReplayTests` | Component | one case for each row of the replay table: a crash before the response is journalled calls the model again · after it, the response is reused and the model is not called · a tool with a recorded result is not run again · an idempotent tool with intent only is run again · a non-idempotent one is not, and the step takes the path its policy names · a committed step is skipped whole |
| `StepSupersededTests` | Component | two steppers on one run: one commits, the other observes `Superseded`, runs no tool after that, and emits nothing |

*Revised 2026-12-23 (STATUS.md, section 4):* the port's types are in `Prism.Agents.Abstractions` (`Prism.Agents.Hosting`), as design 08, section 1 gives them, and the cursor is the design's: run, tenant, step and format version, without the agent version, which the run record keeps. `IRunSegment` has `HostInstance`, `StopRequested` and `Answers`; `EmitAsync` joins with WP-1.9. `StepOutcome` gains `Superseded`, for a segment that learnt that another committed its step, and `PendingRequest` carries the step, the call and the tool until WP-4.6 gives it the approval request. `StepJournalChatClient` is WP-1.4's; the stepper implements its seam (`StepExecution`), and `StepBarrier` answers every request of a segment after the first. Screening at T1 is the allow-list and the agent's approval rules (`StepCallScreener`) until WP-2.2. A call that was started and has no result runs again with the same call id and the next attempt, as design 04, section 5.4 and STA-4 (at least once) have it, and not "only if it is idempotent": no tool declares itself idempotent, and the call id is how a tool recognises a repeat. *Done when* is read accordingly: no call with a recorded result runs again, and only a call interrupted between T3 and T4 can. A read-only call with no result runs again without being marked started. `PrismAgentSession` is internal: it gives each step's agent a new framework session holding the session's history, and the public session of a `PrismAgent` joins with WP-1.12. `StepReplayPlannerTests` (unit) is added; the mutation scope of the stepper is `build/mutation-scope.Prism.Agents.json`.

**Coverage:** core thresholds; mutation score at least 70% for `Prism.Agents.Runtime` · **Verify:** `test-unit`, `test-component`, `mutation -Project Prism.Agents`

**Done when:** exit criterion 3 holds; a test drives a run to completion by calling `AdvanceAsync` in a loop with a new stepper instance each time; no side effect of a tool happens twice in any replay case except where the tool declares itself idempotent.

---

### WP-1.6 — Starting a run: the request, admission and idempotent start

**Requirements:** AGT-14, AGT-4, TEN-2; design 04 §4 · **Depends on:** WP-1.2, WP-1.3 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions`, `src/Prism.Agents` (`Prism.Agents.Runtime`)

| Type | Responsibility |
|---|---|
| `RunRequest` | Agent name and optional version, input messages, `Session`, `User`, `Caller`, `Limits` that may only narrow, `IdempotencyKey`, `DryRun`, metadata |
| `IAgentRunner` | `StartAsync` returns a `RunHandle`; `RunAsync` and `RunStreamingAsync` are conveniences over it |
| `RunHandle` | The run's identifier, with `WaitAsync`, `StreamAsync` and access to `IRunControl` |
| `RunAdmission` | The ordered checks before a run exists: the tenant is resolved and active, the caller may start the agent, the definition and version exist, the request's limits narrow, the quota for concurrent runs admits it. A refusal throws `RunRefusedException` and creates nothing |
| `IdempotentStart` | A request with a key that was seen returns the first run's handle when the request hash matches, and refuses with `Conflict` when it does not |
| `ITenantResolver`, `SingleTenant()` | The resolution seam; the default single-tenant resolver. A request with no resolvable tenant is refused |

*Revised 2026-12-23 (STATUS.md, section 4):* the design holds where this table differs from design 04 §4. `RunRequest.Limits` replaces the agent's limits within the ceiling, which it may not exceed; it is not limited to narrowing. The checks run in the design's order: tenant, tenant status, agent and version, the tenant's tool and model policy (`policy.not_permitted`, this table's "forbidden": `IAgentRunner` checks no permission of the caller), the input, the limits, then the quota in the create. `RunAdmission` is the design's name of the run store's result, so the checks are the runner's own; `IdempotentStart` is the request hash and the store's create. `IAgentRunner` has `StartAsync`, and `RunHandle` the run, its tenant and its session: `RunAsync`, `AttachAsync`, the events, the completion and the steering arrive with WP-1.8 and WP-1.9, and until then a run rests in `Pending`. `TenantResolvers` also has `FromClaim` and `From` (design 09 §1).

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `IdempotentStartTests` | Component | the same key and request return the same run · the same key with another request is `Conflict` · two concurrent starts with one key create one run · a key is scoped to its tenant |
| `RunAdmissionTests` | Component | each refusal in order, with its code: unresolved tenant, suspended tenant, forbidden, unknown agent, unknown version, limits that widen, quota · a refused start leaves no run record |
| `TenantResolutionTests` | Component | the single-tenant resolver · a resolver that returns nothing refuses the start · the tenant of a session must be the tenant of the request |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** a run cannot come into being without a tenant; a retried start never creates a second run; every refusal has a code from the catalogue.

---

### WP-1.7 — Limits, budgets and the reasons a run ends

**Requirements:** AGT-3, AGT-4, AGT-15; design 04 §6 · **Depends on:** WP-1.5 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Runtime`)

| Type | Responsibility |
|---|---|
| `RunBudget` | The remaining steps, tokens, cost and active time of a run, computed from the journal so that it survives a resume. Checked before each step and before each model call |
| `ActiveTimeClock` | Counts time while a step executes and not while the run waits for a person or a host (ADR-023) |
| `LoopDetector` | Ends the run with `LoopDetected` when the same tool is called with the same arguments more than `RepeatedCallLimit` times in a row |
| `RunEndReason`, `RunEnder` | The one place a run ends: maps each cause to its reason, writes the end to the run record once, and emits the final event |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `RunEndReasonTests` | Component | a case that reaches each of `Completed`, `StepLimit`, `TokenBudget`, `CostBudget`, `TimeLimit`, `LoopDetected`, `ModelFailed`, `ToolFailed`, `Cancelled` · the reason is written once · a run that has ended cannot be advanced |
| `RunLimitsTests` | Component | the step limit ends the run at the limit, not after it · the token and cost budgets count every step's usage · active time excludes a wait · a request's limits narrow the definition's |
| `LoopDetectionTests` | Component | the same call repeated ends the run · different arguments reset the count · a limit below one is refused when the agent is built |
| `RunBudgetResumeTests` | Component | a budget computed after a resume equals the budget before the crash |

*Revised 2026-12-23 (the owner's decision; STATUS.md, section 4):* `RepeatedCallLimit` must be positive, as design 04, section 6 and the validator of phase 0 have it, so loop detection cannot be turned off; the case of a limit of zero that disables it is removed, and a limit below one is refused with `limits.invalid` when the agent is built.

*Revised 2026-12-23 (WP-1.7; STATUS.md, section 4):* the types are internal to `Prism.Agents.Runtime`, and `RunEndReason` is WP-1.6's. `RunBudget` is computed from the totals the run's committed steps wrote to its record and checked before each step (steps, tokens, cost, active time, in that order); the model chain's budget of WP-1.4 checks each call. `LoopDetector` reads the session's history, which the step reads anyway, and ends the run before the model is asked again when the last `RepeatedCallLimit` calls are one tool with one set of canonical arguments (design 04, section 6: "`RepeatedCallLimit` times in a row"). `ActiveTimeClock` counts a segment and carries the model call of a response that an earlier segment recorded; the step's cancellation is set to the active time that remains, and a time limit reached mid-step ends the run without a commit. `RunEnder` writes an end that no commit wrote through the run store's projection, once; a step that ends the run with its calls settled commits the end. Beyond the plan: a response asks for at most `MaxToolCallsPerStep` calls and the rest are denied at screening; a tool marked `ErrorsEndRun` that fails ends the run with `tool.failed`. The component class `RunLimitsTests` is `RunLimitsComponentTests`, since WP-1.1's unit class has the name; `RunLimitsUnitTests` is added.

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** exit criterion 4 holds for the reasons listed; no limit is kept in memory only.

---

### WP-1.8 — The run-host port and the in-process host

**Requirements:** STA-10, STA-11, AGT-6, AGT-12, NFR-PERF-3; design 08 §1, §2, §8 · **Depends on:** WP-1.5 · **Size:** L

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Hosting`), `src/Prism.Agents` (`Prism.Agents.Hosting.InProcess`), `src/Prism.Agents.Conformance`

| Type | Responsibility |
|---|---|
| `IRunHost` | `StartAsync`, `AnswerAsync`, `SuspendAsync`, `ResumeAsync`, `CancelAsync`, `GetStateAsync`, `ReadEventsAsync`, `EraseAsync`, `EraseTenantAsync`; `Descriptor` with `RunHostCapabilities` |
| `IRunSegment` | What a host gives the stepper for one segment: `EmitAsync` for events, `StopRequested`, `Answers` for pending requests, the cancellation token |
| `RunHostStartRequest`, `RunStartMode`, `RunHostStart`, `RunHostState`, `RunHostEvent`, `PendingRequest`, `PendingRequestKind`, `RequestAnswer` | The port's data types, as design 08 §1 |
| `InProcessRunHost` | Runs each run as a task that calls `IRunStepper.AdvanceAsync` in a loop. Holds an event log of bounded capacity per run (`Prism:Agents:RunHost:InProcess:EventLogCapacity`), parks a run that waits, and resumes it on an answer. Declares that it is not durable |
| Shutdown handling | On `IHostApplicationLifetime.ApplicationStopping`: sets `StopRequested`, lets the step in flight commit, and ends runs that cannot continue with `HostFailed` |
| `RunHostConformance` (`TCK-RUNHOST`) | The suite of design 08 §8; cases are selected by the capabilities a host declares |

**Tests** — `src/Prism.Agents.Conformance`, `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-RUNHOST` | Conformance | start runs the stepper to the end · a second start with the same run is a duplicate · state follows the run through running, waiting and ended · events are ordered, and can be read from a sequence number · an answer resumes a waiting run exactly once · cancel ends a running and a waiting run · suspend and resume · the cases marked `Durable` are skipped for a host that does not declare it |
| `RunStatusTests` | Component | each status a caller can see, and each transition between them, on the in-process host |
| `ConcurrentRunsTests` | Component | several hundred runs in one process complete with no cross-talk between their events or journals · memory returns to its baseline after they end (NFR-PERF-3) |
| `InProcessShutdownTests` | Component | stopping the host lets a step commit · a run that cannot finish ends with `HostFailed` · the event log drops the oldest events at capacity and reports the gap |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-conformance`

**Done when:** exit criterion 2 holds for the host; the stepper has no knowledge of which host calls it; the core has no reference to a workflow package (`PackageDependencyRuleTests`).

*Revised 2026-12-23 (WP-1.8; STATUS.md, section 4):* the port's types are in `Prism.Agents.Hosting` with the stepper's; `RunHostStartRequest` names the agent and version as strings; `run.not_found` joins the catalogue for a run the tenant does not have. `InProcessRunHost` is internal, registered as `IRunHost` with `TryAdd`, with `InProcessRunHostLifetime` for the shutdown; it declares `OperatorSuspend` and `Erase`, retries an advance that fails as a failure of the host (`MaxAttempts`, `RetryDelay`) before `host.retries_exhausted`, and reports a gap in its log with a transient `events.dropped`. Expiry of a request, and the start-up sweep that marks a stopped process's runs `host.lost`, wait for WP-4.6 and WP-4.11, and WP-1.13. `TCK-RUNHOST` is `RunHostConformanceTests<TFixture>` over `IRunHostFixture`, with `ScriptedRunStepper`; the lifecycle group joins with WP-4.3 and the durable group with WP-4.1 and WP-4.13. The step 7 of admission is built: `IAgentRunner` gains `RunAsync`, `RunStreamingAsync` and `AttachAsync(tenant, run)`, and `RunHandle` its events, completion and steering. `ConcurrentRunsTests` measures the return to baseline as the host holding nothing of a run once its retention has passed. Beyond the plan: `InProcessRunHostTests`, `AgentRunnerHostTests`, `RunHostOptionsValidationTests`, and `PostgreSqlRunHostTests` in `tests/Prism.Agents.IntegrationTests`, which runs the host on the PostgreSQL stores.

---

### WP-1.9 — Events, the streaming path and the result

**Requirements:** AGT-5, AGT-10, ORC-6, NFR-PERF-2; design 04 §7 · **Depends on:** WP-1.8 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Events`), `src/Prism.Agents` (`Prism.Agents.Runtime`)

| Type | Responsibility |
|---|---|
| `RunEvent` and its kinds | The event hierarchy of design 04 §7.1: run started, step started, text and reasoning deltas, tool call proposed, started and completed, approval requested and decided, input requested, usage, step completed, run ended. Each carries the run, the step, a sequence number and the agent that produced it (ORC-6) |
| `RunEventWriter` | Assigns sequence numbers and emits through `IRunSegment.EmitAsync`. Durable events are written before they are visible; deltas are transient and marked so |
| `StreamingBridge` | Turns the inner agent's updates into deltas as they arrive, with no buffering beyond what a guardrail's release rule requires |
| `RunResult` | Output text, structured output, `EndReason`, `Error`, usage and cost totals, steps, `Sources`, `Citations`, the messages added |
| `RunResultBuilder` | Builds the result from the journal, so that a result read later equals the one returned at the end |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.Benchmarks`

| Test class | Tier | Cases |
|---|---|---|
| `RunEventSequenceTests` | Component | the event sequence of a text run, a tool run and a failed run matches the snapshot · sequence numbers have no gap among durable events · a replayed step emits no duplicate durable event |
| `StreamingOrderTests` | Component | deltas arrive in order and before the step's completion event · a consumer that is slow does not block the step beyond the bounded buffer · a consumer that leaves does not end the run |
| `RunResultTests` | Component | the result of every end reason carries what design 04 §7.3 lists · totals equal the sum of the steps · a result rebuilt from the journal equals the one returned |
| `EventAttributionTests` | Component | every event names the agent that produced it (the multi-agent cases are WP-7.1) |
| `StreamingLatencyBenchmark` | Perf | the time from the model's first chunk to the caller's first delta, against the budget of NFR-PERF-2 |

**Coverage:** core thresholds · **Verify:** `test-component`, `bench -Project Prism.Agents.Benchmarks`

**Done when:** exit criterion 5 holds; the event snapshots are committed; a caller can stream a run and read its result afterwards and see the same content.

*Revised 2026-12-23 (WP-1.9; STATUS.md, section 4):* the host gives a stored event its sequence (design 08, section 1), so `RunEventWriter` builds and emits events and does not number them. The kinds are design 04, section 7.1's of phase 1, one `RunEndedEvent` for the three ends, and a transient `events.dropped`; "usage" is `model.completed` and `step.completed`. A segment emits only what it did, so a replayed step emits no duplicate. `RunResult` has no `Sources` or `Citations` until WP-5.7, lists `RunModelCall`s, and adds `Steps`, `ActiveTime` and `Messages`. `StreamingBridge` turns each update that `StepJournalChatClient` forwards into deltas; the stepper the container holds streams where every model of the step's route can. `StreamingLatencyBenchmark` is a component test of `tests/Prism.Agents.Tests` in a collection of its own (no `tests/Prism.Agents.Benchmarks` exists); the snapshots are `tests/Prism.Agents.Tests/Snapshots/run-events-*.txt`.

---

### WP-1.10 — Hooks

**Requirements:** AGT-9, SEC-9; design 04 §8 · **Depends on:** WP-1.5 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Hooks`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `IRunHook`, `IModelCallHook`, `IToolCallHook` | Before and after a run, a model call and a tool call |
| `HookDecision` | Continue, change (messages, arguments or a result) or veto with a reason |
| `HookPipeline` | Runs hooks in registration order before, and in reverse after. A veto ends the run with `HookVetoed`. A hook that throws or exceeds its time limit fails closed: the operation does not proceed |
| Replay rule | A hook's change to a model call or a tool call is journalled with the step, so that a replay applies the recorded change and does not ask the hook again |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `HookTests` | Component | each hook observes its operation · each can change it, and the change is what runs · each can veto, and the run ends with `HookVetoed` and the reason · order before and after · a replayed step applies the journalled change |
| `FailClosedTests` | Component | a hook that throws stops the operation · a hook that times out stops the operation · neither is reported as an approval (the same class gains cases in WP-2.2 and WP-2.8) |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** a hook can observe, change and veto each of the three operations; no failure of a hook lets its operation through.

*Revised 2026-12-24 (WP-1.10; STATUS.md, section 4):* the public types are in `Prism.Agents.Hooks` of the abstractions (`IRunHook`, `IModelCallHook`, `IToolCallHook`, `HookDecision<TEdit>`, the edits and contexts of design 04 §8, and `HookSet` on `AgentDefinition.Hooks`, with its time limit); `HookPipeline` is internal in the core, with `ToolCallHookStage` (screening), `ModelCallHookChatClient` (beneath the journal client), `ToolResultHooks` (execution, before T4) and `RunHooks` (the after-run hooks in the commit, and their observation of a run that ends without an answer through `RunEnder.Observe`). The before-run hook runs in admission, before the run is written; its veto ends the created run with `hook.vetoed` and refuses the start. Hooks registered for the deployment (`PrismAgentsBuilder.AddHook`) run before an agent's own. `FailClosedTests` is a partial class, the hooks' cases in `tests/Prism.Agents.Tests/Hooks`.

---

### WP-1.11 — Structured output, inputs, parallel calls, cancellation and dry run

**Requirements:** AGT-6, AGT-7, AGT-8, AGT-11, AGT-17; design 04 §9 · **Depends on:** WP-1.5 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Runtime`)

| Type | Responsibility |
|---|---|
| `OutputContract`, `OutputMode` | `WithOutput<T>()`: `Native` uses the model's schema support through `ChatResponseFormat.ForJsonSchema`; `Validated` validates the text and asks the model to repair it, up to `MaxOutputRepairs`, then ends with `OutputInvalid` |
| `InputPartValidator` | Image and file inputs as `DataContent` and `UriContent`: checks the model's capability, the size limit `Prism:Agents:Files:MaxModelPartBytes` and the media type |
| `ParallelToolGate` | Lets calls of one response run side by side up to `MaxParallelToolCalls`, and only those whose tools are `ParallelSafe`; the others run in order |
| `RunCanceller` | `CancelAsync`: marks the run, cancels the step in flight through its token, and ends the run with `Cancelled` once the step has stopped. A tool call that had started is recorded with what is known |
| `DryRunMode` | With `DryRun`, tools with side effects are not executed: the pipeline returns a synthetic result that says what would have run, and the run is marked so that it is never mistaken for a real one |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `StructuredOutputTests` | Component | native mode returns the typed value · validated mode repairs an invalid answer · the repair limit ends the run with `OutputInvalid` · a model without schema support falls to validated mode |
| `MultimodalInputTests` | Component | an image reaches the model · an input above the size limit is refused before the run starts · a model without the capability is refused |
| `ParallelToolCallTests` | Component | safe calls overlap in time, up to the limit · an unsafe call runs alone · results return in the order of the calls |
| `CancellationTests` | Component | cancelling between steps · during a model call · during a tool call · while waiting · cancelling twice is harmless · the result says `Cancelled` |
| `DryRunTests` | Component | no tool with side effects runs · read-only tools run · the run and its events are marked as a dry run |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** each of the five behaviours has its component tests green on both the streaming and the non-streaming path.

*Revised 2026-12-24 (WP-1.11; STATUS.md, section 4):* `OutputContract`, `InputPartValidator`, `ParallelToolGate` and `DryRunMode` are internal in `Prism.Agents.Runtime`; `OutputMode` and `OutputSchema` were WP-1.1's. `RunCanceller` is not a type: the run host maps a cancellation (WP-1.8) and the stepper checks the token before a step; a started call keeps its T3 and no result. `ParallelToolGate` orders the calls of one response; the slots are the run's `ConcurrencyGate` of WP-2.3 (design 06 §4.4), which every executing call passes, so the gate is not duplicated. Public additions: `Prism:Agents:Files:MaxModelPartBytes`, `ToolCallOutcome.NotExecuted`, `RunEvent.DryRun` and `RunResult.DryRun`.

---

### WP-1.12 — An agent as a framework agent, and governing one that exists

**Requirements:** PLT-1, PLT-9; design 04 §3 · **Depends on:** WP-1.8 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Framework`)

| Type | Responsibility |
|---|---|
| `PrismAgent` | An `AIAgent` over a definition. `RunCoreAsync` and `RunCoreStreamingAsync` start a governed run and map its events to `AgentResponseUpdate`, with reasoning, calls, results and usage as their framework content types. Sessions are created, serialised and restored through the session store |
| `PrismRunOptions` | The framework run options that carry a tenant, a user and a caller into a run started through the framework's surface |
| `UsePrismAgents` | Governs an agent that already exists: wraps its chat client factory with the chain of WP-1.4 and its tools with the pipeline of phase 2, and journals its steps. States what cannot be governed for an agent that is not a `ChatClientAgent` |
| Failure mapping | A run that ends in failure throws `AgentRunFailedException` on the framework surface only, since that surface has no result with an end reason |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `FrameworkAgentCompatibilityTests` | Component | a `PrismAgent` runs wherever the framework takes an `AIAgent`: run, streaming run, as a function of another agent, as a participant of a framework workflow · sessions round-trip through serialisation · usage is reported in the framework's shape |
| `GovernedAgentTests` | Component | an existing `ChatClientAgent` gains journalling, limits and the tool pipeline with one call · its own middleware is kept · what cannot be governed is refused at registration with the reason |

**Coverage:** core thresholds · **Verify:** `test-component`, `architecture`

**Done when:** a framework orchestration accepts a `PrismAgent` with no adapter code; governing an existing agent needs one line and changes none of its definition.

*Revised 2026-12-23 (WP-1.12; STATUS.md, section 4):* the types are in `Prism.Agents.Framework`: `PrismAgent` (public; a keyed `AIAgent` of each agent registered by name), `PrismAgentSession`, `PrismRunOptions`, `GovernedAgentOptions` and `PrismAgentBuilderExtensions.UsePrismAgents`; `GovernedAgent` is internal. `UsePrismAgents` does not wrap the chat client factory: that factory decorates the client above the agent's own function-invoking client, so the step limit is counted in rounds of tool calls by the function-invocation middleware, the tokens are counted after the run from its response, and a governed run is journalled as one step when its loop ends (design 04, section 3.2, revised). Its tool controls are a risk class per tool, the tenant's tool policy and a timeout per call; the phase 2 pipeline's approval and guardrails join with their work packages.

---

### WP-1.13 — Reading and controlling runs

**Requirements:** AGT-13, OBS-6; design 04 §11 · **Depends on:** WP-1.8 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions`, `src/Prism.Agents` (`Prism.Agents.Management`)

| Type | Responsibility |
|---|---|
| `IRunReader` | Gets a run, lists runs by tenant, session, status and time with paging, reads a run's steps, tool calls and events. `ReconstructStepAsync` is declared here and implemented in WP-8.3 |
| `IRunControl` | `CancelAsync`, `SuspendAsync`, `ResumeAsync`, `AnswerAsync`, `DecideAsync`, `ProposeArgumentsAsync`, `GetApprovalRequestAsync`. Every operation takes the caller and is authorised before it acts |
| `RunStatusResolver` | The status a caller sees: the host is the authority, and the run record is its projection (ADR-018); the resolver reconciles the two and reports a stale projection |
| Content rule | Reading the content of messages and tool arguments needs a permission of its own, apart from reading a run's metadata |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `RunReaderTests` | Component | get, list and page · filters by session, status and time · another tenant's run is not found, and the answer does not differ from one that does not exist · metadata without content when the caller lacks the content permission |
| `RunControlTests` | Component | each operation on a run in each status: allowed, refused with `Conflict`, or a no-op, as the table of design 04 §11 says · each is refused without its permission |
| `RunStatusTests` | Component | the resolver reports the host's status when the projection lags (adds to the class of WP-1.8) |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** every way to read or change a run goes through `IRunReader` or `IRunControl`, each checks the caller, and none leaks whether another tenant's run exists.

*Revised 2026-12-23 (WP-1.13; STATUS.md, section 4):* `IRunReader` reads steps and tool calls with `ReadStepsAsync` and `ReadToolCallsAsync`; `ReconstructStepAsync` is declared with WP-8.3, which defines its result `StepReconstruction`. `IRunControl.GetApprovalRequestAsync` returns the host's `PendingRequest` until WP-4.6's `ApprovalRequestSpec`, and `ProposeArgumentsAsync` checks and hashes the arguments without storing them yet. The permission check needed the seam of WP-3.6, so `IPermissionAuthorizer`, `Permissions`, `ResourceRef` and an internal `AuthorizationGate` (refusals audited, an authorizer that throws refuses, nothing granted by default) are built here; WP-3.6 keeps the rest. The table of each operation in each status is in design 04, section 11 (revised). The start-up sweep of `host.lost` (WP-1.8's hand-off) is left to WP-3.6, which makes the system scope that reads across tenants.
