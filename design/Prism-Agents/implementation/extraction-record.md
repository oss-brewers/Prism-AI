# Extraction record

**Work package 0.8, extraction spikes** · Requirements PLT-11, PLT-12 · Design [01 §11](../design/01-solution-structure-and-conventions.md) · Written 2026-12-23 · *In review: not yet committed or reviewed.* Completed by WP-9.5 (section 11), which runs the same kits on the shipped code; the final record, the parts extracted after this record and the gap list are in [records/wp-9.5-prism-rag-parity.md](records/wp-9.5-prism-rag-parity.md).

This record says, for each part that the design extracts from Prism-RAG, which Prism-RAG types it is, at which commit, what was replaced to build it in Prism-Agents, what was left behind, which tests it passed in Prism-RAG and passes after the lift, and the verdict. The model gateway is not a part: it went to Prism Gateway (decision D14).

## 1. Source, method and verdicts

**Source.** Prism-RAG's code in this repository at commit `dfcd05ab143814d2e6775d6ce9957da8b0a333ad` (the monorepo's HEAD on 2026-12-23). The last commit that changed `Prism-RAG/` is `aa0e3ad7d46bb6a8d5de99828c2cdc808c0b20bd`, and `Prism-RAG/` had no uncommitted changes when the spikes were taken. Prism-RAG targets .NET 10 and Agent Framework 1.28.0; its work packages for these parts are *In review* in its own `docs/implementation/STATUS.md` (WP-1.11, WP-2.8, WP-3.5, WP-6.8, WP-6.9, WP-6.10, WP-9.10).

**Not a released Prism-RAG 1.0.** The plan gates WP-0.8 on `RAG-1.0`. The owner decided on 2026-12-23 to run it now against Prism-RAG's current code, to record each part's verdict, to unblock the work packages that wait on WP-0.8, and to re-check each extracted part against the frozen kits when Prism-RAG 1.0 ships ([STATUS.md](STATUS.md), section 4; the re-check is part of WP-9.5, section 9 below).

*Revised 2026-12-30:* no Prism-RAG 1.0 is released as the platform this record lifts from. Before anything was released, the owner decided that Prism-RAG is the suite's context layer; most of the parts named here have since left Prism-RAG's code. The source stays what it was: the code at `dfcd05ab`, whose `src` and `tests` trees are kept unchanged under the tag `prism-rag-platform-fixed-point` (section 9).

**Method.** The spike solution is [`Prism-Agents/build/spikes/extraction`](../../../products/Prism-Agents/build/spikes/extraction/README.md), not shipped and not part of `Prism.Agents.slnx`. Each part is a project of its own, built with the solution's settings (`net11.0`, warnings as errors, the analyzers' recommended level), that references only `Prism.Agents.Abstractions` (the types of WP-0.3) and the packages the part itself needs: this is exit criterion 5's "empty solution". Each project was built alone, and the solution builds with zero warnings. Beside each part is a test project holding the tests the part passed in Prism-RAG, copied, with only the namespaces changed except where a line had to change; every such line, in code and tests, carries a comment that starts `Spike:`. The plan's `ExtractionParityTests` is these five test projects.

**Verdicts.**

| Verdict | Meaning |
|---|---|
| **Extract** | Moves as it is: the namespace, Prism-RAG's identifiers and port exceptions replaced, nothing else |
| **Adapt** | Moves, and changes shape where Prism-Agents' design differs; the changes are listed |
| **Rewrite** | Not moved: written anew, for the reason given (PLT-11) |

**The result.** Every part builds in an empty project. 166 tests pass, of which 164 are Prism-RAG's tests or adapted from them and 2 are the spike's own comparisons; none fails and none is skipped. They take about 25 seconds on a Windows workstation with Docker Desktop 29.5.3.

| Part | Prism-RAG types | Verdict | Feeds | Prism-RAG's tests in the spike | `Spike:` changes (code / tests) |
|---|---|---|---|---|---|
| Tool governance | `JsonSchemaChecker`, `ToolTimeouts`, `ToolResultPolicy`, `ToolLoopGuard`, `IAgentToolProvider`, `ToolActivationContext` | Extract, adapt and rewrite by type (section 2) | WP-2.1, 2.2, 2.3, 2.4, 1.7 | 31 of 31 | 6 / 0 |
| The outbound guard | `SsrfGuard`, `GuardedHttpClientFactory`, `OutboundHttpOptions`, `CappedContent` | Extract (the guard), adapt (the factory) | WP-2.6 | 71 of 71, and 1 comparison | 9 / 4 |
| The MCP client | `McpClientConnector`, `McpConnectionPool`, `McpToolSource`, `McpToolProvider`, `McpUrlPolicy`, `McpServerSettings`, `McpOptions` | Adapt | WP-2.7 | 11 of 11 (`TCK-TOOL` among them) | 11 / 13 |
| The sandbox | `ICodeSandbox` and its records, `ContainerSandbox`, `RemoteSandbox` | Rewrite (the port), adapt (the providers, the kit), extract (the escape set) | WP-6.1, 6.2, 6.5, 6.9 | 47 of 47 (`TCK-SANDBOX` on both providers, the escape set) | 23 / 6 |
| The audit chain | `AuditTables`, `AuditLogWriter`, `AuditLogReader.VerifyAsync`, the auditor's `AuditChain` | Adapt (the rule, the verifier), rewrite (the writer), extract (the independent verifier) | WP-3.8 (and WP-3.2, done) | 4 of 4, and 1 comparison | 23 / 18 |

Across the parts, five things recur.

| Finding | Effect | For |
|---|---|---|
| Moving from .NET 10 to .NET 11 changed nothing in the lifted code. One lifted test line meets a .NET 11 analyzer rule (CA2026), suppressed in its project | None | — |
| Prism-RAG's port exceptions are a hierarchy (`TimeoutPortException` and `ThrottledPortException` are `TransientPortException`s; `AuthenticationPortException` and `CapabilityNotSupportedException` are `PermanentPortException`s). WP-0.3's are siblings under `PortException`, with `Retryable`. Design 01 §8 says they are "Prism-RAG's, moved", which holds for their names and meaning, not for their hierarchy | Every lifted `throw` compiles unchanged. A `catch (TransientPortException)` written to mean "retryable" no longer catches a timeout: `GuardedHttpServiceCollectionExtensions.Failure` and `RemoteSandbox` throw `TimeoutPortException` where a Prism-RAG caller would catch it as transient. No lifted test exercises it. An adapter should test `PortException.Retryable`, not a type. Design 01 §8 now says so | WP-2.6, 2.7, 6.2, 6.5 |
| Prism-RAG removes the host's standard HTTP resilience from its guarded and sandbox clients (`RemoveAllResilienceHandlers()`, from `Microsoft.Extensions.Http.Resilience`), so that a tool's POST or a sandbox run is sent once. The core may not reference that package (design 01 §3), so the spike drops the call | A host that adds standard resilience to every client (`ConfigureHttpClientDefaults`) would make the guarded client and the remote sandbox send a request again after a failure or a slow answer. The work packages must keep their clients out of the host's defaults, for instance by building the `HttpClient` over their own handler rather than through a named client | WP-2.6, 6.5 |
| Prism-RAG's plugin classes (`PrismRagPluginBase`, `IPluginBuilder`) are replaced by registration methods on `PrismAgentsBuilder` (`AddMcpTools`, `AddContainerSandbox`, `AddRemoteSandbox`), as design 01 §11 says | Mechanical | WP-2.7, 6.2, 6.5 |
| Prism-RAG's identifiers (`WorkspaceId`, a Guid `RunId` and `UserId`) become `TenantId`, WP-0.3's `RunId` and the subject's `UserId`. Where a Guid was written to a `uuid` column or into a hash's text, the column becomes text and the hashed text changes | Section 6 | WP-3.8 |

## 2. Tool governance

**Source.** `Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.Abstractions.Agents/JsonSchemaChecker.cs`; `src/BuildingBlocks/PrismRag.AI/Agents/AgentTools.cs` (`ToolTimeouts`); `src/Modules/Agents/PrismRag.Agents/Application/Tools.cs` (`ToolLoopGuard`, `ToolResultPolicy`); `src/BuildingBlocks/PrismRag.Abstractions.Agents/Tools.cs` (`IAgentToolProvider`, `ToolActivationContext`). Spike: `Prism.Agents.Spikes.Tools`, 347 lines, which references `Microsoft.Extensions.AI` and the abstractions.

**Replaced.** `WorkspaceId Workspace` by `TenantId Tenant`, and Prism-RAG's `RunId` and `UserId` by WP-0.3's, in `ToolActivationContext`; `IAgentToolProvider` renamed `IToolProvider`, whose `Describe()` returns WP-1.1's `ToolDescriptor` (a risk class, the schema as a `JsonElement`, no settings schema, no `HasSideEffects` or `RequiresApprovalByDefault`). The four other types moved with their namespace alone.

**Left behind.** `ToolActivator`, `ToolCatalog` and `ToolCredentials` (the Agents module's database, its secret store, its credential routes); `ApprovalToolWrapper` (design 06 §12: approval is a verdict of screening, per call); `ToolActivationContext.Sandbox` (the operator's one `ICodeSandbox`; in Prism-Agents a code tool acquires a sandbox for its tenant and session, WP-6.1, WP-6.8). `CappedContent`, which the plan lists here, lives in Prism-RAG's guarded HTTP file and is lifted with the outbound guard (section 3).

**Tests.** From `tests/PrismRag.Abstractions.Tests/Agents/JsonSchemaCheckerTests.cs` (28, unit, Prism-RAG WP-3.5), `tests/PrismRag.Agents.Tests/ToolFrameworkTests.cs` (`ToolLoopGuardTests` 1 and the result-policy case of `ToolResultPolicyTests` 1, unit, Prism-RAG WP-6.8) and `tests/PrismRag.AI.Tests/Agents/AgentPartsTests.cs` (the `ToolTimeouts` case, 1). All 31 pass with the namespaces changed and nothing else. Left behind with their types: `ToolActivatorTests`, `SandboxRequirementTests`, and the cases of `ApprovalToolWrapper` and `ToolActivator.CredentialName`.

| Type | Verdict | Feeds | Why, and what the work package changes |
|---|---|---|---|
| `JsonSchemaChecker` | Extract | WP-2.2 (screening's argument check), and the structured output of WP-1.11 | No dependency on Prism-RAG. Its subset of JSON Schema (type, properties, required, additionalProperties, enum, const, the bounds, items) is what tool schemas made by `AIFunctionFactory` use |
| `ToolTimeouts` | Extract | WP-2.3 | No dependency. WP-2.3 adds the default limit and reads `ToolDescriptor.Timeout`; Prism-RAG tells the model in text that the tool timed out, where design 06 §4.2 records an error with a code |
| `ToolResultPolicy` | Adapt | WP-2.4 | Masking of revealed credentials and the `<tool-result name="…">` delimiting move verbatim. The limit changes from 16,000 characters, cut at the head with a notice, to `ToolDescriptor.MaxResultBytes` (64 KiB) with three quarters kept at the head and one at the tail (design 06 §5); `Store` is new |
| `ToolLoopGuard` | Rewrite (replaced) | WP-1.7 (`LoopDetector`) | It counts identical calls in memory for one activation and answers the fourth with a message. A run of Prism-Agents is advanced in segments that each start afresh, so an in-memory count would be lost at every segment; and design 04 §6 ends the run (`run.loop_detected`, AGT-15) after `RepeatedCallLimit` identical calls compared in canonical form from the journal. The plan already replaced it |
| `IAgentToolProvider`, `ToolActivationContext` | Adapt | WP-2.1 | WP-2.1 has already defined `IToolProvider` (with a `Name`, and returning `AIFunction`s rather than `AITool`s) and a `ToolActivationContext` record of tenant, run, agent, principal and services; the HTTP client, the settings and the credentials that Prism-RAG's context carried reach a tool through `ToolContext` at call time. The spike's shape is the step between the two |
| `TCK-TOOL` (5 cases) | Adapt | WP-2.3 | Run on the MCP provider (section 4): all 5 pass after two changes. Its first case no longer checks a settings schema (the descriptor has none) and reads the schema as a `JsonElement`; it does not check the risk class, which WP-2.3 should add. Its kit context gives a tool an HTTP client and credentials, which WP-2.1's `ToolActivationContext` does not carry: the kit's fixture must give them through `ToolContext`. WP-2.3's *Done when* ("passes here on the extracted code before any new case is added") holds with these changes, not with none |

## 3. The outbound guard

**Source.** `Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.Infrastructure/Resilience/ProviderResilience.cs` (`SsrfGuard` only) and `src/BuildingBlocks/PrismRag.Infrastructure/Http/GuardedHttp.cs` (`OutboundHttpOptions`, `IGuardedHttpClientFactory`, `GuardedHttpClientFactory`, `CappedContent`, `AddGuardedHttp`, `Failure`). Spike: `Prism.Agents.Spikes.Net`, 291 lines, which references `Microsoft.Extensions.Http` and the abstractions.

**Replaced.** The guard took `ProviderHttpOptions`, the model providers' options, of which it read `AllowPrivateNetworks` and `AllowedHosts`; it takes `OutboundHttpOptions`, which has both, and the factory no longer copies one into the other. The section `PrismRag:Http:Outbound` became `Prism:Agents:Http:Outbound`, the client name and the user agent Prism-Agents'. The port exceptions are WP-0.3's. `RemoveAllResilienceHandlers()` is dropped (section 1).

**Left behind.** The rest of `ProviderResilience.cs`: the resilience pipeline, the circuit breaker and its health check, `ProviderHttpClients`. They are the model providers' HTTP layer, which went to Prism Gateway with the model gateway (decision D14).

**Tests.** `SsrfGuardHandlerTests` from `tests/PrismRag.Infrastructure.Tests/Resilience/ProviderResilienceTests.cs` (22, unit, Prism-RAG WP-2.8), with `new ProviderHttpOptions` written `new OutboundHttpOptions` in six places; and `SsrfFixtureTests` from `tests/PrismRag.Security.Tests/SsrfFixtureTests.cs` (49 of Prism-RAG's 50, security, WP-9.10): the 35 private and 6 public addresses, the 7 spellings of loopback through the guarded handler, and the redirect to a private address. Its fiftieth case drives Prism-RAG's file-import endpoint and stays behind with the API host, as do `SsrfToolSetTests` and `SsrfConnectorSetTests`, which drive Prism-RAG's tool and connector plugins. All 71 pass. `CappedContent` has no test of its own in Prism-RAG.

**The spike's comparison.** Design 06 §8 holds the three products to the same refusal rules and vectors. `GuardVectorComparisonTests` runs Prism-RAG's 41 vectors through the lifted guard and through Prism Gateway's reference guard, `PublicEndpointGuard` (`PrismAI.Gateway` 1.0.0-alpha.1). Both refuse all 35 private addresses. They differ on 2 of the 6 public ones: `::ffff:8.8.8.8` and `64:ff9b::808:808`, a public IPv4 address in its IPv4-mapped and its NAT64 form, which Prism-RAG judges by the address they carry and Prism Gateway refuses as forms that carry one.

| Type | Verdict | Feeds | Why, and what WP-2.6 changes |
|---|---|---|---|
| `SsrfGuard` | Extract | WP-2.6 (`OutboundGuard`) | Only its options type changed, and every test passes. It resolves once inside `ConnectCallback`, connects to the address it checked, and a redirect is a new connection checked again, as design 06 §8 requires. WP-2.6 adds what the design adds: the scheme check, `RequireTls`, refusing credentials in an address, and `OutboundBlockedException` (`outbound.blocked`, audited); today a refusal is a `PermanentPortException` inside the `HttpRequestException` that `SocketsHttpHandler` throws |
| `GuardedHttpClientFactory`, `OutboundHttpOptions` | Adapt | WP-2.6 | The resilience removal must be replaced (section 1); `MaxResponseBytes` is an option the factory does not apply, so a caller must read through `CappedContent`; per-tenant narrowing of the allow-list is new |
| `CappedContent` | Extract | WP-2.6, WP-2.4 | No dependency; WP-2.6 writes its first tests |
| The vectors | Extract | WP-2.6 (`TCK-GUARD`, `outbound-guard-vectors.json`) | Design 06 §8's counts hold: 35, 6, 7 and the redirect. Before the file is shared by the suite, WP-2.6 settles the two vectors on which Prism-RAG's and Prism Gateway's guards disagree, with Prism Gateway, and registers the guard behind Prism Gateway's `IEndpointGuard` (`CheckEndpointAsync`, `CheckAddress`), so that the gateway's connections and the runtime's are judged by one rule |

## 4. The MCP client

**Source.** `Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.AI/Agents/Mcp.cs` (`McpTransports`, `McpOptions`, `McpToolSettings`, `McpServerSettings`, `IMcpServerDirectory`, `IMcpToolSource`, `McpUrlPolicy`) and `src/Plugins/Tools/PrismRag.Plugins.Tools.Mcp/McpTools.cs` (`IMcpClientConnector`, `McpClientConnector`, `McpConnectionPool`, `McpToolSource`, `McpToolProvider`). Spike: `Prism.Agents.Spikes.Mcp`, 545 lines, which references `ModelContextProtocol` 2.4.0 (Prism-RAG's version), the abstractions, and the guard and tool spikes, as Prism-RAG's plugin references its guarded clients and `ToolTimeouts`.

**Replaced.** `McpServerSettings.Workspace` by `Tenant`, which keys the pool, so one tenant's connection never serves another (TEN-7); `McpServerSettings.DefaultRisk` added (defaulting, in the spike only, to `Destructive`, since design 06 §7 makes it required); `ListAsync` returns WP-1.1's descriptor with the schema as a `JsonElement` and the server's risk, and has nowhere to put `RequiresApprovalByDefault`; `McpToolProvider` implements the spike's `IToolProvider`; the section `PrismRag:Agents:Mcp` became `Prism:Agents:Mcp`; `McpToolsPlugin` became `AddMcpTools` on `PrismAgentsBuilder`; `McpUrlPolicy` uses the lifted guard.

**Left behind.** The implementation of `IMcpServerDirectory`: the Agents module's table of a workspace's registered servers, with their header secrets revealed from its secret store. In Prism-Agents a tenant's servers are tenant settings (WP-3.3 left the member to WP-2.7) and header values are secret references read through `ISecretProvider` (WP-3.7). Prism-RAG's `McpServerTests` and `McpImportExportTests`, which drive its API host.

**Tests.** `tests/PrismRag.Plugins.Tools.Tests/McpTests.cs` whole, with Prism-RAG's in-process MCP test server (`tests/PrismRag.Testing.ApiHost/McpTestServer.cs`) and `ToolHosts.Services`: `McpToolProviderTests` 3, `McpConnectionPoolTests` 3 (component) and `McpToolConformance` 5 (`TCK-TOOL`), the 11 that Prism-RAG's WP-6.9 record lists. All 11 pass. Changed: the tenant in place of a workspace id, the schema read without `.Root`, and the assertion that the `echo` tool's descriptor requires approval by default, replaced by one on its risk class; `TCK-TOOL` as section 2 says.

**Verdict: adapt** (WP-2.7). The connector, the pool (idle close, reconnect with backoff, the tool list kept until the server announces a change or `ToolListRefresh` passes), the stdio policy and the URL policy move with the changes above. What WP-2.7 must change beyond them, because the lifted behaviour contradicts design 06 §7:

| Lifted behaviour | Design 06 §7 and the plan | Change |
|---|---|---|
| A tool whose settings ask for approval is wrapped in the framework's `ApprovalRequiredAIFunction` | Approval is a verdict of screening; `ApprovalRequiredAIFunction` is not used (ADR-007, WP-2.2) | Map the setting to an approval rule; drop the wrapping |
| A call on a dropped connection is made once more on a new one, whatever the tool | Only a read-only tool is called again; a state-changing one fails and the model decides | Make the retry depend on the risk class |
| A server's or connection's failure is returned to the model as text ("The tool … failed: …") | A failure is the pipeline's `tool.failed`; the server's message is untrusted text | Throw to the pipeline; delimit the message if it is shown |
| Tool names as the server lists them | `<server>__<tool>`, so two servers cannot collide | Prefix |
| Idle connections are closed when the pool is next used | A reaper closes them after five minutes, and no connection outlives `Prism:Agents:Secrets:MaxAge` | Add the reaper and the age bound |
| Header values arrive revealed in the settings | Header values are secret references fetched at connect (SEC-4, SEC-12) | Resolve through `ISecretProvider` |
| — | `PinnedToolsHash`, the call id and idempotency key in `_meta`, the per-tenant cap, refusing sampling, roots and elicitation | New, as the design says |

## 5. The sandbox

**Source.** `Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.Abstractions/Sandbox/Sandbox.cs` (`ICodeSandbox`, `SandboxDescriptor`, `SandboxRequest`, `SandboxResult`, `SandboxFile`, `SandboxCapabilities`), `src/Plugins/Sandbox/PrismRag.Plugins.Sandbox.Container/ContainerSandbox.cs` and `src/Plugins/Sandbox/PrismRag.Plugins.Sandbox.Remote/RemoteSandbox.cs`. Spike: `Prism.Agents.Spikes.Sandbox`, 982 lines, which references `Docker.DotNet.Enhanced` 4.3.3 (Prism-RAG's), `Microsoft.Extensions.Http` and the abstractions.

**Replaced.** Prism-RAG's `HealthReport` by WP-6.1's `SandboxHealth`; the port exceptions by WP-0.3's; the plugin classes by `AddContainerSandbox` and `AddRemoteSandbox` on `PrismAgentsBuilder` (keyed `ICodeSandbox` singletons); `RemoveAllResilienceHandlers()` dropped from the remote provider's client (section 1).

**Left behind, and what depended on Prism-RAG's storage.** The lifted code uses no storage of Prism-RAG's: a run's output files come back in memory in its result. Prism-RAG's blob store is used by its code node and node plugins, which stay behind; in Prism-Agents `IFileStore` (WP-6.4) takes the role, through the code tool (WP-6.8). What did depend on Prism-RAG was its settings: `SandboxDescriptor.SettingsSchema` (the form of its admin console) and `SandboxRequest.Settings` (an administrator's saved settings, the remote token revealed from its secret store), which both providers laid over their options; they are removed and the providers read their .NET options alone. Also left behind: `ISandboxAccess` (the operator's one selected sandbox, from Prism-RAG's settings and plugin registry; Prism-Agents chooses through `SandboxPolicyEvaluator`, WP-6.1); `ExecutorConformance`, which needs Prism-RAG's executor image (design 10 §16 rewrites the executor, WP-6.6); `CodeRunsTests`, the code plugin's.

**Tests.** `TCK-SANDBOX` (`tests/PrismRag.Conformance/CodeSandboxConformanceTests.cs`, 12 cases) on the container provider (`ContainerSandboxConformance`, 12 and its own 2) and on the remote provider against Prism-RAG's in-process fake executor (`RemoteSandboxConformance`, 12), both from `tests/PrismRag.Plugins.Sandbox.Tests/SandboxConformance.cs`; `SandboxEscapeTests` whole (8 cases and 10 escape attempts: mount, ptrace, unshare, chroot, setuid, a raw socket, sysrq, `/sys`, the metadata address, the engine's API); `RemoteSandboxEdgeTests` (3). All 47 pass on Docker Desktop on Windows, with the images at the digests `ContainerSandbox` pins, and leave no container or volume behind. Changed: the kit's descriptor case no longer checks a settings schema and reads health as `Healthy`; the remote health case likewise (two lines); the remote settings case takes the address, token and limit from the options and keeps its assertion. `SandboxConformance.cs` and `SandboxEscapeTests.cs` are verbatim but for namespaces.

| Part | Verdict | Feeds | Why, and what the work package changes |
|---|---|---|---|
| The port, `ICodeSandbox` | Rewrite | WP-6.1 (done, in review) | One stateless execution per call. Design 10 §1's `ISandboxProvider` and `ISandbox` (sessions, isolation levels, limits, a network policy, files by stream) replace it, and WP-6.1 has built them |
| `ContainerSandbox` | Adapt | WP-6.2 | It lifted with no change to its engine calls, hardening, warm pool, pruning, archive packing or output capping, and passes the kit and the escape set. Already in it: user 65534, a read-only root, every capability dropped, no new privileges, CPU, memory and process limits, a `noexec` temporary file system, no network and no host mounts. WP-6.2 changes its shape: a container per tenant and session that lives until it is disposed or idle, where today one is made and removed for each execution; execution by `exec` with a kill at the wall-clock limit; files through `CopyInAsync`, `ListOutputAsync` and `CopyOutAsync` with size and path checks, where today one archive goes in and `/work/out` comes back flattened; `SandboxExecution` with `OutputTruncated` and `LimitsReached`, where today the markers are text in standard error; refusing an isolation level or a destination list it cannot give, where today the network is all or nothing through one named network; the isolation probe and `runsc`; a sweep at start-up under a label of Prism-Agents (it is still `prismrag.sandbox`), where today stale containers are pruned lazily after an hour; a seccomp option and a disk limit. The two stock images pinned by digest are Prism-RAG's until WP-6.7 |
| `RemoteSandbox` | Adapt | WP-6.5 | Its protocol 1.0 messages (`RemoteExecuteRequest`, `RemoteExecuteResponse`, `RemoteSandboxFile`) move as they are. WP-6.5 adds the guarded client, version negotiation and 1.1, mutual authentication in place of a bearer token, and post-once; and a connection lost during an execution must be a failed execution that is never retried, where today it is a retryable `TransientPortException` |
| `TCK-SANDBOX` (12 cases) | Adapt | WP-6.9, on WP-6.1's `SandboxProviderConformanceTests` | Two assertions changed; its cases must be expressed as acquire, then execute, with the new result flags. Design 10 §16's count of 12 holds |
| `SandboxEscapeTests` | Extract | WP-6.9, WP-6.2 | Verbatim and passing; it needs only a fixture of the new shape |
| The executor | Rewrite (not lifted) | WP-6.6 | As design 10 §16 says |

## 6. The audit chain

**Source.** `Prism-RAG/Prism-RAG/src/Modules/Platform/PrismRag.Platform/Infrastructure/PlatformInfrastructure.cs` (`AuditTables.HashOf`, `DetailsOf`, `ChainLock`; `AuditLogWriter`; the walk of `AuditLogReader.VerifyAsync`), the contract `src/Modules/Platform/PrismRag.Platform.Contracts/Audit.cs`, and the schema in `src/BuildingBlocks/PrismRag.Infrastructure.Migrations.Postgres/Migrations/Platform/20261126171244_Initial.cs`. Spike: `Prism.Agents.Spikes.Audit`, 321 lines with the schema, which references Npgsql 11.0.0 and the abstractions.

**Replaced.** `WorkspaceId` by `TenantId` and the Guid `UserId` by WP-0.3's on the record and the response; Prism-RAG's options of its database by a connection string; its SQL dialect's advisory lock by the statement it produces; the reader's Entity Framework query by the same rows read with Npgsql, the walk unchanged. What this forces on Prism-RAG's schema, which the spike carries as `PrismRagAuditSchema.sql`: `workspace_id` and `actor` become `text` instead of `uuid`, and the 24 monthly partitions are reduced to the default one (they serve Prism-RAG's retention, not the chain). It also changes the hashed text: a Guid's 36-character form becomes the identifier as it is, so Prism-RAG's documented rule no longer describes it.

**Left behind, and what depended on Prism-RAG's schema.** The Entity Framework entity, context and migrations (ADR-008 gives Prism-Agents the driver directly); `ListAsync` and `ExportAsync` with their test (Entity Framework queries with Prism-RAG's filters; WP-3.8's export is newline-delimited JSON with an anchor); the single database-wide chain, held in line by one advisory lock and numbered by a sequence that can leave gaps, which design 09 §8.2 replaces with one chain per tenant, a lock on the tenant's row of `audit_heads`, a gap-free sequence and anchors; the source address, which is in Prism-RAG's record and hash and not in design 09's.

**Tests.** From `tests/PrismRag.Platform.Tests/PlatformTests.cs` (`AuditLogTests`, Prism-RAG WP-1.11), on PostgreSQL 17 in a container with a small harness in place of Prism-RAG's: records chain and the chain verifies; a record changed by the owner with the trigger off is found at that record (sequence 2); the log is append-only for the application role and for the owner (SQLSTATE 42501). From `tests/PrismRag.Platform.Tests/ComplianceScenarioTests.cs`: the auditor's independent `AuditChain` verifier, lifted, agrees with `VerifyAsync` on the records written (details with `é` and `<&>+` included) and finds a changed copy at record 2. All 4 pass. Changed in the tests: the harness, the identifiers, and a raw query in place of `ListAsync` in the first case.

**The spike's comparison.** `HashRuleComparisonTests` hashes one record under the lifted rule and under design 09 §8.2's, which WP-3.2 implements (`prism_agents.append_audit` in SQL, `AuditChain.Hash` in `PostgreSqlAuditStore.cs`). Prism-RAG hashes 11 fields: previous hash, sequence, ticks, workspace, actor, action, outcome, target kind, target id, source address, details. Design 09 hashes 13: previous hash, tenant, sequence, ticks, actor kind, actor id, action, target kind, target id, outcome, run id, trace id, details. The tenant comes before the sequence, the actor gains its kind, the outcome moves after the target, the source address leaves, the run and trace join. The details' canonical JSON is byte-identical under both (ordinal key order; .NET's default escaping, `é` as `\u00E9`).

| Part | Verdict | Feeds | Why, and what the work package changes |
|---|---|---|---|
| The hash rule | Adapt | WP-3.2 (done), WP-3.8 | The fields change as above; WP-3.2 already hashes design 09's fields. WP-3.8 makes the in-memory store use the same rule (it hashes a JSON form of its own, WP-3.2's note) |
| The writer | Rewrite | WP-3.2 (done, in review) | A global advisory lock and a global sequence over Prism-RAG's table cannot give one gap-free chain per tenant. WP-3.2's `prism_agents.append_audit` is the rewrite |
| The verifier | Adapt | WP-3.8 | Its walk (each record's `prev_hash` is the previous hash, and its hash its own) moves. WP-3.2's `VerifyAsync` already adds ranges, sequence continuity (so a deletion or insertion is named by its sequence, where Prism-RAG's walk sees a deletion only at the next record) and a reason; anchors are WP-3.8's |
| The independent verifier | Extract | WP-3.8 (`IndependentVerifierTests`) | It moves almost verbatim, with design 09's fields. Prism-RAG publishes its rule in `Prism-RAG/Prism-RAG/docs/compliance/evidence-pack.md` ("Verifying the audit sample yourself"), including the escaping of non-ASCII and HTML-sensitive characters as `\uXXXX`, which WP-3.8's document for the independent verifier must also state |
| The tests | Adapt | WP-3.8 (`AuditChainTests`, `AuditTamperTests`) | The tamper shape (the owner disables the trigger, changes one field, the first broken sequence is expected), the append-only case for both roles, and "a changed copy breaks at that record" carry over with a new harness. Prism-RAG tests a changed field only; WP-3.8 adds the deleted, inserted and reordered cases, two tenants' chains, concurrent appends and anchors |

## 7. Work packages fed

| Work package | Takes from this record | State of its dependency on WP-0.8 |
|---|---|---|
| WP-1.7 | Section 2: `ToolLoopGuard` is not moved | — |
| WP-2.1, 2.2, 2.3, 2.4 | Section 2 | Phase 2's entry criterion "WP-0.8 has delivered the extraction record for tool governance, the outbound guard and the MCP client" is met by this record |
| WP-2.6 | Section 3, and section 1's port exceptions and resilience removal | May start: it no longer waits for `RAG-1.0` |
| WP-2.7 | Section 4 | Through WP-2.6 |
| WP-3.8 | Section 6 | May start (with WP-3.2) |
| WP-6.2, 6.5, 6.9 | Section 5 | WP-6.2 may start (with WP-6.1); WP-6.5 through WP-2.6 |
| WP-9.5 | Section 9 | The final record and the re-check at `RAG-1.0` |

## 8. Sizes re-checked

The plan asks that a part whose verdict is "rewrite" have its work package's size re-checked. None changes.

| Rewrite | Work package and size | Re-check |
|---|---|---|
| `ToolLoopGuard` | WP-1.7, M | The plan already replaced it by `LoopDetector`; nothing was counted as moved. M stands |
| `ICodeSandbox` | WP-6.1, M | The rewrite is WP-6.1's port, already built (in review). M stands |
| `AuditLogWriter` | WP-3.8, L | The rewrite was done in WP-3.2 (XL, in review) as `append_audit`, ahead of WP-3.8. WP-3.8 keeps anchors, export, the readers, the coverage of §8.1 and the independent verifier. L stands |
| The executor | WP-6.6, M | Not lifted; the plan always counted it as rewritten. M stands |

The parts that adapt carry the changes their work packages already list (WP-2.6, 2.7, 6.2, 6.5); the spike found no work outside those lists but the two findings of section 1 (port exceptions, resilience removal), each a few lines.

## 9. The re-check at Prism-RAG 1.0

When Prism-RAG 1.0 is released, and as part of WP-9.5:

1. Diff each source file named in sections 2 to 6, and each test file lifted, between `aa0e3ad7` and the release.
2. Where a file changed, take the change into the spike (or, once a part has moved, into its work package's code), and run its kit as it stands at the release: the kits are frozen there.
3. Record here the release's commit, the files that changed, and any verdict that changes; a verdict that becomes "rewrite" re-checks its work package's size in `STATUS.md`.

*WP-9.5, 2026-12-24:* run against Prism-RAG's current code, these steps find nothing to do: `git diff aa0e3ad7 HEAD -- Prism-RAG/` is empty and the tree has no change in `Prism-RAG/`, so every file named here is as it was lifted, and every kit passes on the shipped code ([the parity record](records/wp-9.5-prism-rag-parity.md), sections 1 and 8). The steps stay open for the release of Prism-RAG 1.0, with `openapi/v1.json` added to the files diffed (the client contract of WP-5.5).

*Revised 2026-12-30:* the release these steps wait for is not made. Prism-RAG's change into the context layer was decided before any release, and the platform as first built is kept under the tag `prism-rag-platform-fixed-point` (commit `3c02b3e1`), not released. The steps are closed against that tag:

1. The repository's layout changed on 2026-12-24, so the comparison is of trees: `git rev-parse dfcd05ab:Prism-RAG/Prism-RAG/src` and `git rev-parse prism-rag-platform-fixed-point:products/Prism-RAG/Prism-RAG/src` give the same tree (`a2ded3f3`), and so do the two `tests` folders (`e59a6b51`) and the two `openapi` folders (`3db06065`). `aa0e3ad7` and `f69bdd81` have the same Prism-RAG tree as `dfcd05ab`. No source or test file named in sections 2 to 6 differs between the extraction and the tag.
2. Nothing is lifted again, and no kit is run again for this: the kits are those of 2026-12-24.
3. No verdict changes.

What stays open is not a step of this record: the client contract of WP-5.5 was read from the description of Prism-RAG as first built, and is read again against the description of the context layer, which Prism-RAG's first release will carry ([the parity record](records/wp-9.5-prism-rag-parity.md), section 9).

## 10. How this record differs from the plan

| The plan (WP-0.8) said | What was done |
|---|---|
| Depends on `RAG-1.0` | Run against Prism-RAG's current code by the owner's decision (section 1) |
| A verdict of "move or rewrite" | Extract, adapt or rewrite, as the owner asked, so that a part that moves with changes is told from one that moves as it is |
| `ExtractionParityTests`: each part passes its Prism-RAG tests "unchanged except for namespaces" | Five test projects, one per part. Most tests pass with namespaces changed and nothing else; where Prism-Agents' types differ (the descriptor, health, the settings, the identifiers) a line changed, and each is marked `Spike:` and counted in section 1. Tests of what was left behind were not lifted, and each is named |
| Tool governance includes `CappedContent` | Lifted with the outbound guard, in whose file it is |
| The sandbox spike "lists what depends on Prism-RAG's storage" | None of the lifted code does; its settings did (section 5) |

## 11. The final record (WP-9.5)

WP-9.5 ran each part's Prism-RAG kit on the shipped code, case by case, and ported what the shipped tests lacked into `…ExtractionParityTests` classes in the test projects that see each part's internals ([records/wp-9.5-prism-rag-parity.md](records/wp-9.5-prism-rag-parity.md)). Every part passes its kit, with the deliberate differences that record lists against the decision or the design section that asked for each. It adds three parts extracted after this record (the knowledge formatter, WP-5.6; the memory provider, WP-5.8, a rewrite; the compaction selector, phase 5) and the client contract of WP-5.5, which matches Prism-RAG's `openapi/v1.json`. It found and fixed one parity defect (the knowledge formatter's escaping had been narrowed; the same rule was applied to context blocks) and keeps the gap list. The re-check at Prism-RAG 1.0 (section 9) and the adoption trial (PLT-13) stay open. *Revised 2026-12-30:* the re-check is closed against the tag `prism-rag-platform-fixed-point` (section 9), and the adoption trial cannot be made as planned, since Prism-RAG's agent runtime was removed and not replaced ([the parity record](records/wp-9.5-prism-rag-parity.md), section 9). The review of this record (PLT-11) stays open.
