# Phase T2 — The Runtime Pack: Agents

**Goal:** an agent plan in the store becomes a governed agent in Prism-Agents. The plan is written by hand in this phase: no canvas and no compiler exist yet. Written against [L05](../low-level-design/L05-runtime-pack.md), sections 1 to 3 and 7 to 8.

**Work packages:** 7 · **Engineer-weeks:** 6.5 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| T2.1 | The agent plan, version 1 | S | T1.1 |
| T2.2 | The agent source and the core of the builder | M | T2.1, T1.3 |
| T2.3 | Tool sources | L | T2.2 |
| T2.4 | MCP tools from the tenant's registrations | S | T2.3 |
| T2.5 | The guardrail pack | M | T2.2 |
| T2.6 | Delegates, handoffs and pinned names | M | T2.2 |
| T2.7 | The sandbox policy, the code tool and the effect ledger | S | T2.3 |

**Exit:** a runtime test puts a plan with tools, a guardrail, a delegate and an output schema into the store, starts it through the agent plane, and Prism-Agents runs it with a scripted model.

---

### T2.1 — The agent plan, version 1

**Requirements:** STU-AGT-1, STU-AGT-10 · **Design:** L01, section 5.1; design 04, section 2 · **Depends on:** T1.1 · **Size:** S

| | |
|---|---|
| Starts from | The plan records of T1.1 |
| Code | `Prism.Studio.Abstractions/Plans`: the JSON Schema of `prism.studio/agent/1`, embedded; `AgentPlanReader.Read(bytes)` with schema validation and a clear error for a plan of another version; `AgentPlanWriter.Write(plan)` to canonical bytes; `AgentPlanVersion.Of(workspace, plan)`, the SHA-256 of the workspace and the canonical plan. `tests/fixtures/plans/agents/`: hand-written plans, from the smallest (instructions and a model) to one that uses every part |
| Tests | `AgentPlanReaderTests`: each fixture reads; a missing required part, an unknown risk and an unknown schema version are refused with their path · `AgentPlanVersionTests`: equal plans in one workspace have one version; the same plan in two workspaces has two |
| Verify | `test-unit` |
| Done when | A plan can be written by hand, validated and given its version, with no other part of Studio |

### T2.2 — The agent source and the core of the builder

**Requirements:** STU-AGT-2, STU-AGT-3, STU-AGT-7, STU-AGT-10, STU-PUB-13, STU-DEP-5 · **Design:** L05, sections 1, 3 and 3.1 · **Depends on:** T2.1, T1.3 · **Size:** M

| | |
|---|---|
| Starts from | New. `Prism.Agents.IAgentDefinitionSource`, `AgentBuilder`, `ModelTarget` |
| Code | `Prism.Studio.Runtime`: `AddPrismStudioRuntime(configure)` and `StudioRuntimeBuilder` (`UsePostgreSqlArtefacts`, `AddPlugin`); start-up validation. `StudioAgentSource : IAgentDefinitionSource`: null for a tenant that is not a workspace, for a missing version unless the name is pinned, and for an unknown artefact; the store's exception let through. `AgentPlanBuilders` by schema; `AgentPlanBuilderV1` for the core: name, `WithVersion`, description, instructions, the model target (`UseRoute`, `UseModel`), fallbacks, parameters, limits, the output schema, the context strategy, output release. `InstructionsContextProvider`, which renders the instructions' template for each run from the run's input. `BuiltDefinitionCache`. The target `test-runtime` |
| Tests | `StudioAgentSourceTests`: each null case; a store failure is an exception; a second lookup builds nothing · `AgentPlanBuilderTests`: each core part reaches the definition · `TwoBuildsEqualTests`: two builds of each fixture plan give definitions that Prism-Agents hashes alike · runtime: a core-only plan in the store runs with `PrismAI.Agents.Testing`'s scripted steps and answers; the run records the plan's version |
| Verify | `test-unit`, `test-runtime`, `arch` (rules 5 and 8) |
| Done when | Prism-Agents runs an agent that exists only as a row of `published_artefacts` |

### T2.3 — Tool sources

**Requirements:** STU-AGT-4, STU-CAT-3, STU-SEC-3 · **Design:** L05, section 7; design 05, section 4.1 · **Depends on:** T2.2 · **Size:** L

| | |
|---|---|
| Starts from | New. `Prism.Agents.Tools.ToolDescriptor`, `ToolRisk`, `AgentBuilder.AddTool(AIFunction, ToolRisk, Action<ToolOptions>)`, the built-in tools of `PrismAI.Agents.Tools`; the forked guarded HTTP client |
| Code | `PlannedFunction : AIFunction`, whose name, description and schema are the plan's. `ToolSourceRegistry`. `BuiltinToolSource` over `PrismAI.Agents.Tools` (`http_fetch`, `file_read`, `file_write`, `file_list`). `HttpToolSource`: binding of arguments to path, query, header and body; the outbound guard on the address and on each redirect; the credential read by name at call time through `ToolActivation.ReadCredential` and placed as bearer, header, query or basic; an idempotency key for a tool that is not read-only; the mapping of status codes to results, tool errors and transient failures; `TestAsync`. In the builder: each `tools[]` entry added with the plan's risk and its options; `approval: always` as an approval rule. A minimal `Prism.Studio.Catalogue` with `tool_credentials` and `secrets` (names only), and `SecretReader` over the host's `Prism.Gateway.ISecretProvider` with the name `studio/<workspace>/<name>`; the redactor is given each secret a run resolved |
| Tests | `HttpToolSourceTests`: each binding; a private address refused, also after a redirect; each credential placement; 2xx, 4xx, 5xx and timeout; the idempotency header · `PlannedFunctionTests`: the descriptor a model sees is the plan's, whatever the source · `SecretLeakTests` (first cases): a marker credential used by a tool appears in no log, event or tool result · runtime: a plan with an HTTP tool against a stub server; a tool marked `always` raises an approval |
| Verify | `test-unit`, `test-runtime`, `test-security` |
| Done when | A tool described entirely in a plan is called by an agent, with its credential read at the last moment and its risk exactly as published |

### T2.4 — MCP tools from the tenant's registrations

**Requirements:** STU-CAT-4 · **Design:** L05, section 3.1 · **Depends on:** T2.3 · **Size:** S

| | |
|---|---|
| Starts from | New. Prism-Agents' `TenantMcpServer` in its tenant settings, `McpToolProvider.CreateAsync(registration, pool, tenant, ct)`, `PinnedToolsHash` |
| Code | In the builder: for each `mcp[]` entry, the tenant's registration of that name is read from Prism-Agents' tenant settings, a provider is created restricted to the plan's tools with the plan's pinned hash, and added with `AddTools(provider, tools)`. A registration that is missing fails the build with `studio.runtime.mcp_not_registered` |
| Tests | `McpPlanTests`: with `PrismAI.Agents.Testing`'s MCP double, the listed tools are offered under `<server>__<tool>`; a server whose tool list no longer matches the pinned hash offers none; a missing registration fails the build clearly |
| Verify | `test-unit`, `test-runtime` |
| Done when | A plan names an MCP server by name and gets its accepted tools, and a changed server withholds them |

### T2.5 — The guardrail pack

**Requirements:** STU-AGT-9, STU-CAT-7, STU-DEP-7, STU-GOV-5 · **Design:** L05, section 8; design 05, section 4.2 · **Depends on:** T2.2 · **Size:** M

| | |
|---|---|
| Starts from | New. Prism-Agents' `IInputGuardrail`, `IToolCallGuardrail`, `IOutputGuardrail`, `GuardrailVerdict`; the forked `PatternRedaction` |
| Code | `GuardrailRegistry` and `IGuardrailFactory`. The pack: `pii.mask`, `pattern.block`, `topic.allow`, `injection.detect`, `output.schema`, `length.limit`, each with its settings schema and stages. A guardrail's `Id` is `<id>@<hash prefix>`. One that calls a model takes its client from `IModelGateway` with the run's tenant and tags and the feature `agents.guardrail.<id>`; on failure it follows its `onError`, `block` by default. In the builder: `AddGuardrail` by stage, with `escalateTo` for a tool-call guardrail; `ReleaseOutput(AfterGuardrails)` when an output guardrail may change or block. Marked as the interim measure of STU-DEP-7 |
| Tests | `GuardrailPackTests`: for each guardrail, its verdicts on a table of inputs; its failure behaviour · `InjectionDetectTests`: a corpus of injected instructions in tool results is blocked or escalated · runtime: a plan with `pii.mask` on output changes the answer before it is released; one with `topic.allow` blocks an off-topic input without a tool call |
| Verify | `test-unit`, `test-runtime`, `test-security` |
| Done when | A plan names guardrails by identifier with settings as data, and Prism-Agents applies them |

### T2.6 — Delegates, handoffs and pinned names

**Requirements:** STU-ORC-2, STU-ORC-3, STU-ORC-8, STU-DEP-6 · **Design:** L05, sections 3.1 and 3.3; L04, section 3.1 · **Depends on:** T2.2 · **Size:** M

| | |
|---|---|
| Starts from | New. Prism-Agents' `DelegateBinding` (`Agent`, `Description`, `Risk`, `PassConversation`, `FailureEndsRun`, `MaxResultBytes`), `HandOffTo(params string[])`, `HandoffHistory`; none of them carries a version |
| Code | In the builder: `DelegateTo(new DelegateBinding { … })` with the plan's risk and description set explicitly, `HandOffTo`, `WithHandoffHistory`. `StudioAgentSource`: for a pinned name with no version, `FindOnlyVersionAsync`; any other name without a version is unknown. The limits of the tree (`MaxDepth`, `MaxAgents`) from the plan. Fixtures: a supervisor with two delegates stored under pinned names; a handoff triangle |
| Tests | `PinnedNameTests`: a pinned name resolves to its one artefact; two artefacts under one pinned name resolve to nothing; an ordinary name without a version resolves to nothing · runtime: a supervisor delegates to a pinned child, which runs as a child run under the parent's remaining budget; a child published later under the same base name is not picked up by the old parent; a handoff continues the conversation with the history rule the plan names |
| Verify | `test-unit`, `test-runtime` |
| Done when | A parent always runs the delegate it was published with, although the component's binding has no version. The measure is marked with STU-DEP-6 |

### T2.7 — The sandbox policy, the code tool and the effect ledger

**Requirements:** STU-CAT-8, STU-FLW-7 · **Design:** L05, sections 3.1 and 5; L02, section 7 · **Depends on:** T2.3 · **Size:** S

| | |
|---|---|
| Starts from | New. Prism-Agents' `SandboxPolicy`, `AddCodeExecution`, the fake sandbox provider of its testing package |
| Code | In the builder: `WithSandbox(policy)` from the plan's `sandbox`, and the code tool when `codeExecution` is set. Migration `0005_runtime.sql` (0004 holds the secrets' names of T2.3): `run_effects` and `runtime_timers`. `IRunEffectLedger` (`BeginAsync`, `CompleteAsync`, `FindAsync`, each taking the workspace for its row-level security) and `IdempotencyKeys.For(run, node, step, call)` in the Abstractions, so that the store implements them without referencing the runtime; `PostgreSqlRunEffectLedger` in the store; for the flow nodes of T7. The HTTP tools keep the stable `Idempotency-Key` of T2.3 and do not write the ledger: Prism-Agents journals a tool call itself |
| Tests | `SandboxPlanTests`: the isolation and limits of the plan reach the policy; without a sandbox in the plan no code tool is offered · `RunEffectLedgerTests`: a key begun twice answers false the second time; a completed key is found after a restart; two workspaces do not see each other's keys |
| Verify | `test-unit`, `test-component`, `test-runtime` |
| Done when | The exit condition of the phase holds: the fixture plan that uses every part runs, without `context` (no context nodes before T10), `skills` (T8.4) and `mcp` (shown in T2.4), and without its cost budget, which Prism-Agents refuses on an unpriced model |
