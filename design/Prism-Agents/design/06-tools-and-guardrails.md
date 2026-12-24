# 06 — Tools and Guardrails

A tool is a capability that a model can call. Prism-Agents does not invoke tools itself: Agent Framework's function-invoking client does. What Prism-Agents adds is the **tool pipeline** that every call passes on its way to a tool, and the guardrails that judge a run's input, its tool calls and its output. This document specifies both, and with them the Model Context Protocol client and the outbound network guard. It satisfies sections 7.3 and 7.11 (SEC-1, SEC-2, SEC-3, SEC-9, SEC-11) of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. The tool model

A tool is an `AIFunction` of `Microsoft.Extensions.AI` with a descriptor beside it. The framework's type carries the name, the description and the schema. The descriptor carries what the framework has no place for.

```csharp
namespace Prism.Agents.Tools;

public enum ToolRisk { ReadOnly = 0, StateChanging = 1, Destructive = 2 }       // Destructive: destructive, or visible outside the deployment

public sealed record ToolDescriptor
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required JsonElement ParameterSchema { get; init; }
    public required ToolRisk Risk { get; init; }                                // no default: a tool must say (TOOL-6)
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
    public ToolRetryPolicy? Retry { get; init; }                                // null: by risk class, as section 4.2 says
    public bool ErrorsEndRun { get; init; }
    public int MaxResultBytes { get; init; } = 64 * 1024;
    public ResultOverflow OnOverflow { get; init; } = ResultOverflow.Truncate;  // or Store
    public bool? ParallelSafe { get; init; }                                    // null: true for a read-only tool, false otherwise
    public bool RequiresSandbox { get; init; }
    public IReadOnlyList<string> CredentialKinds { get; init; } = [];
}
```

**Registering a .NET method (TOOL-1).**

```csharp
[Description("Finds an order by its number.")]
static Task<Order?> Find([Description("The order number, such as ORD-1042.")] string number, ToolContext context) => …;

agent.AddTool(Find, ToolRisk.ReadOnly);
agent.AddTool(Refund, ToolRisk.Destructive, tool => tool.Timeout = TimeSpan.FromSeconds(20));
```

| Aspect | Design |
|---|---|
| Name, description, schema | Derived by `AIFunctionFactory.Create` from the method's signature and its `Description` attributes |
| An explicit schema | `AddTool(AIFunction function, ToolRisk risk, …)` takes any `AIFunction`, one made with a hand-written schema included |
| The risk class | A required argument. There is no default, because a wrong default is either unsafe or noisy |
| The context | A parameter of type `ToolContext` is bound by the pipeline and left out of the schema ([04](04-agent-runtime.md), section 5.7). The model never sees it (TOOL-7) |
| Reuse | `AddTools(registry => …)` registers tools once by name. An agent, or a declarative file, then refers to a name |
| Tool packages | A package contributes tools through `IToolProvider`: `Describe()`, and `CreateToolsAsync(ToolActivationContext)`. This is Prism-RAG's `IAgentToolProvider`, renamed, and its tool plugins fit it |

**Only what was given (SEC-2).** The tools of a step are exactly the agent's tools after the tenant's policy and the selector of section 6. They are the request's `ChatOptions.Tools`. A model can name a tool it was not given; screening refuses that call, and the function-invoking client would not find it either.

*Revised 2026-12-23 (WP-2.1; STATUS.md, section 4):* `IToolProvider` is `Name`, `Describe()` and `CreateToolsAsync(ToolActivationContext, ct)`, returning `AIFunction`s; an agent takes a provider's tools with `AddTools(provider[, names])`, and the pipeline asks the provider for the real function when a run first calls one. `ToolFunctions.Create` is how a method's `ToolContext` parameter is bound and kept out of the schema. The registry by name of `AddTools(registry => …)` joins with the declarative definitions (WP-8.8). A tenant's policy is applied at admission, which refuses a run whose agent has a tool the tenant forbids, and again at screening; the step's `ChatOptions.Tools` is the agent's set narrowed by the selector. The function-invoking client keeps the agent's whole set, so that a call of an agent's tool that the step did not offer reaches screening and is denied there.

## 2. The tool pipeline

![The tool pipeline in two phases: screening when the model's response arrives, with hooks, allow-list, validation, policy, guardrails and approval rules; and execution when the call is invoked, with the journal, the verdict, the timeout and retry, the result limits and the audit record](images/tool-call-pipeline.svg)

*Figure 1. Every tool call, whatever its origin, passes these stages.*

A call passes the pipeline in two phases, which can be days apart.

| Phase | When | Stages | Ends with |
|---|---|---|---|
| **Screening** | The model's response has arrived and is not yet recorded | Before-call hooks → allow-list → argument validation → tool policy → tool-call guardrails → approval rules and tenant overrides | A verdict for each call, written to the journal with the response |
| **Execution** | The function-invoking client invokes the call through its `FunctionInvoker` | Journal lookup → the verdict → the concurrency gate → mark started → bind the context → invoke under timeout and retry → after-call hook → limit the result → record the result with its audit record | A result for the model |

```csharp
public abstract record ToolVerdict
{
    public sealed record Allow(JsonElement? ChangedArguments) : ToolVerdict;
    public sealed record Invalid(IReadOnlyList<string> Errors) : ToolVerdict;         // the arguments do not match the schema
    public sealed record Deny(string Code, string Reason) : ToolVerdict;              // the allow-list, the policy, a guardrail or a hook
    public sealed record NeedsApproval(ApprovalRequestSpec Request) : ToolVerdict;
    public sealed record NeedsInput(InputRequestSpec Request) : ToolVerdict;          // the built-in ask_user
}
```

The split is what makes a call resumable. Screening decides once, and its decision is in the journal before anything executes. Execution can then happen in another process, after a restart or after an approver has taken a week, and it reads the decision instead of making it again.

One pipeline serves every origin of a call: the model, code in a sandbox, and a delegate (section 11). There is no second path to a tool.

## 3. Screening

| Stage | What it does | A failure |
|---|---|---|
| Before-call hooks | A hook may change the arguments or veto the call ([04](04-agent-runtime.md), section 8). Everything after sees the changed arguments | `Deny`, `hook.vetoed` |
| Allow-list | The tool is one of the step's tools, and the tenant may use it (SEC-2, TEN-5) | `Deny`, `tool.not_available` |
| Argument validation | The arguments are checked against the tool's schema (TOOL-2) | `Invalid` |
| Tool policy | The deployment's and the tenant's rules: tools that are forbidden, a highest permitted risk class, the dry-run rule | `Deny`, `policy.denied` |
| Tool-call guardrails | Section 9. A guardrail may allow, change, block or escalate | `Deny`, or `NeedsApproval` |
| Approval rules | The deployment's rules, then the agent's policy, then the tenant's override ([08](08-run-hosting-and-human-in-the-loop.md), sections 4.1 and 4.5) | `NeedsApproval` |

| Rule | Detail |
|---|---|
| Fail closed (SEC-9) | A stage that throws, or does not answer within its time, denies the call with `policy.unavailable`. Screening never lets a call through because a check could not be made |
| A denial is a result | The model receives the reason as the tool's result, and the run continues. Only a tool marked `ErrorsEndRun`, or a guardrail on the run's input or output, ends a run |
| Validation before approval | Nobody is asked to approve arguments that the tool would refuse |
| Order of a response's calls | Each call is screened in the order the model gave. If one waits for approval, none of the response executes until it is decided ([04](04-agent-runtime.md), section 5.5) |
| Audit | A denial and a refused authorisation are audit records (SEC-7), and `tool.completed` events with the outcome `denied` |

*Revised 2026-12-23 (WP-2.2; STATUS.md, section 4):* the allow-list runs first, before the hooks (plan 03, WP-2.1: "enforced before any other stage"), so that the host's code is never shown a call of a tool the step does not have; the order is otherwise as above, with the deployment's approval rules and the tenant's overrides after the agent's own. Every stage has a time limit, ten seconds by default; a stage that fails is named in the denial, whose code is `policy.unavailable`, or `guardrail.unavailable` for a guardrail. Arguments that a stage changed are validated again before the call may run or wait, and are written with the verdict at T1 (`effective_arguments`). The journal keeps three verdicts, `allow`, `deny` and `approval` ([02](02-domain-and-data-design.md), section 4.5): `Invalid` is written as a denial with the code `tool.arguments_invalid`, the denial's reason is the text the model reads, `<code>: <reason>`, and `NeedsInput` is denied with `policy.unavailable` until the journal can keep a question (WP-4.10). A denied call of a tool marked `ErrorsEndRun` ends the run. The audit record of a denial joins with the audit trail (WP-3.8).

## 4. Execution

### 4.1 Argument validation (TOOL-2)

Validation happens at screening, and again in execution when an approver has edited the arguments. The schema checker is the one extracted from Prism-RAG. A failure is returned to the model as the tool's result: "The arguments are not valid", then each error with its path. The run goes on, and the model usually corrects itself in the next step.

### 4.2 Timeout and retry (TOOL-4)

```csharp
public sealed record ToolRetryPolicy(int MaxAttempts, TimeSpan BaseDelay, TimeSpan MaxDelay)
{
    public static ToolRetryPolicy None { get; } = new(1, TimeSpan.Zero, TimeSpan.Zero);
    public static ToolRetryPolicy ReadOnlyDefault { get; } = new(3, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));
}
```

| Aspect | Design |
|---|---|
| Timeout | 60 seconds unless the tool says otherwise (`Prism:Agents:Tools:DefaultTimeout`). The tool's cancellation token is cancelled at the timeout. A tool that ignores it is abandoned five seconds later, and the result is "the tool timed out" |
| Retry by default | A read-only tool is retried twice on a transient failure. A tool that changes state is not retried unless its author says so, because a retry of such a tool is a repeat |
| What is transient | `ToolTransientException`, `HttpRequestException`, `TimeoutException`, and the transient port exceptions of [05](05-model-gateway.md), section 5.1 |
| Identity | Every attempt of a call carries the same call id and the same idempotency key (STA-4) |
| One level (STA-15) | The pipeline is the only place that retries a tool. The model gateway does not, and the run host retries a step only after a failure of its own |

### 4.3 Errors (TOOL-3)

| What the tool does | What the model receives | What is recorded |
|---|---|---|
| Throws `ToolException` | Its message, which the tool's author wrote for the model | The call as failed, with the tool's error code |
| Throws anything else | "The tool failed", and an identifier | The exception in the log and on the trace span, under that identifier. Its message never reaches the model: it may name hosts, paths or keys |
| Is marked `ErrorsEndRun` and fails | Nothing | The run ends failed with `tool.failed` |

The pipeline catches these itself and returns a result. The function-invoking client therefore never counts a tool failure as an error of its own, and its detailed-errors option stays off.

### 4.4 The concurrency gate

A semaphore sized by `RunLimits.MaxParallelToolCalls` is shared by a run's tree. A tool that is not `ParallelSafe` takes every slot, so it runs alone ([04](04-agent-runtime.md), section 9.3).

*Revised 2026-12-24 (WP-2.3):* as built, the deployment's `Prism:Agents:Tools:DefaultTimeout` applies to a tool that leaves its timeout at 60 seconds, and a call that timed out is never retried, since an abandoned attempt may still run. A tool may be retried when it is read-only or its `Retry` says so, at most ten attempts; a port's or Prism Gateway's exception whose `Retryable` is true is transient. `ToolTransientException` derives from `ToolException`, so the model reads its message once no attempt is left. A tool's `ToolException.Code` is recorded as the call's error code. The gate is the run's until the tree shares its root's (WP-7.2), and a call from another origin does not take it: a sandbox call made inside a call that holds every slot would wait for ever.

## 5. Results

| Aspect (TOOL-8, SEC-3) | Design |
|---|---|
| Form | The tool's return value, serialised to JSON by the function's own serialiser options, then handled as text |
| Credentials | Any credential value that was revealed to the tool is masked in its result. This is Prism-RAG's result policy, carried over |
| The limit | `ToolDescriptor.MaxResultBytes`, 64 KiB by default |
| Over the limit, `Truncate` | The first three quarters and the last quarter of the allowance are kept, with a line between them that says how many bytes were left out |
| Over the limit, `Store` | The whole result is written to the file store. The model receives the head of it, the file's reference and its size, and can read more with a file tool or pass the file to the code tool |
| Telling the model | In both cases the result says what was done, and `tool.completed` carries the flag |
| Untrusted | A result is data. It is delimited as `<tool-result name="…">`, the agent's standing instructions say that such blocks are data and not instructions, and the framework's own components never place a result in the system instructions |
| Source | The journal records each result with its tool, its call and its step. A result is never detached from the call that produced it: no context strategy may separate them (MEM-3) |

*Revised 2026-12-24 (WP-2.4):* the result is recorded as compact JSON, so that its limit counts the same bytes on every platform. The journal and the history keep the bounded, masked result; the `<tool-result name="…" origin="…">` block is made in the request a model is sent, and names where the tool came from (`host`, or the provider's name). The line that says the block is data follows each block, rather than the agent's standing instructions, which stay as the developer wrote them. The redactor's purpose `ModelCall` applies to results where `Prism:Agents:Redaction:MaskToolResults` is set; credential values are masked whatever it says. A binary result is stored whatever its size, and a result that cannot be stored is truncated.

## 6. A tool set that changes

The tools of an agent can change per run and per step (TOOL-9).

```csharp
public interface IToolSelector
{
    ValueTask<ToolSelection> SelectAsync(ToolSelectionContext context, CancellationToken ct);   // the run, the step, the tools so far
}
```

| Rule | Detail |
|---|---|
| What a selector can do | Remove tools, and add tools that are registered and that the tenant may use. It cannot add a tool that policy forbids |
| When it runs | Before each step. The step's request manifest records the names and a hash of the declarations, so a reconstructed step shows the tools the model had |
| Approval under Prism AI Workflow | A tool that the agent's version did not declare is governed by the gate declaration of its risk class, `risk:<class>` ([08](08-run-hosting-and-human-in-the-loop.md), section 4.5) |
| MCP | A server's tool list can change. The pool refreshes it, and the next step sees the new list |

*Revised 2026-12-23 (WP-2.5; STATUS.md, section 4):* a selector narrows and never adds (plan 03, WP-2.5): a name outside the agent's set is ignored, and there is no host-wide registry for it to add from yet. `ToolSelection` is `All`, `None` or `Only(names)`; `ToolSelectionContext` carries the tenant, the run, the agent, the step, the messages about to be sent and the agent's descriptors. A selector that throws offers no tool, or every tool of the agent, as the agent's `OnToolSelectorFailure` says (`OfferNone` by default). The manifest records `tools`, `tools_sha256` and, when the selector failed, `tool_selector_failed`. The selector's type and the fallback are in the configuration hash only where an agent has a selector.

## 7. Model Context Protocol

The package `PrismAI.Agents.Mcp` connects an agent to MCP servers and offers their tools like any other tool (TOOL-5). It is extracted from Prism-RAG's connector, connection pool and tool source, which use the official `ModelContextProtocol` client.

```csharp
public sealed record McpServerRegistration
{
    public required string Name { get; init; }
    public required McpTransportKind Transport { get; init; }                  // Stdio or StreamableHttp
    public Uri? Url { get; init; }
    public string? Command { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();   // header → secret reference
    public required ToolRisk DefaultRisk { get; init; }
    public IReadOnlyDictionary<string, McpToolSettings> Tools { get; init; } = new Dictionary<string, McpToolSettings>();
    public IReadOnlyList<string>? AllowedTools { get; init; }                  // null: every tool the server lists
    public string? PinnedToolsHash { get; init; }
}
public sealed record McpToolSettings(ToolRisk? Risk = null, TimeSpan? Timeout = null, bool Enabled = true);
```

| Aspect | Design |
|---|---|
| Transports | Standard input and output through `StdioClientTransport`. Streamable HTTP through `HttpClientTransport` |
| Stdio is the operator's | A stdio server is a process on the host. It is allowed only when `Prism:Agents:Mcp:AllowStdio` is true and the command is listed in `StdioCommands`. A tenant's settings cannot register one |
| Tools | `McpClient.ListToolsAsync()` returns `McpClientTool`s, which are `AIFunction`s. Each is wrapped with a descriptor and joins the agent's tools |
| Names | A tool is offered as `<server>__<tool>`, so two servers cannot collide |
| Risk class | The registration's `DefaultRisk`, or the tool's own setting. A server's annotations about a tool come from the server, which is not trusted: an annotation may raise a tool's class, and never lowers it |
| Descriptions | A tool's description is text from the server that the model will read. `PinnedToolsHash` fixes the list, the descriptions and the schemas that an operator reviewed. If the server later lists something else, its tools are withheld until the pin is renewed |
| Connections | One client for a tenant, a server, a version of the registration and a version of its credentials. A connection is never shared between tenants (TEN-7). An idle connection is closed after five minutes by a reaper, and no connection outlives `Prism:Agents:Secrets:MaxAge`, so a rotated credential takes effect without a restart (SEC-12). A tenant has a cap |
| The call id | Every call carries the run's call id and its idempotency key in the request's `_meta`, as `prism/callId` and `prism/idempotencyKey`, so that a server can recognise a repeat (STA-4). A server that ignores them receives a repeated call as a new one, which is one more reason that an MCP tool is not retried unless its registration says it is safe |
| Tool list | Cached. Refreshed on the server's change notification, and every minute for a server that cannot send one |
| Credentials | Header values are secret references, fetched when the connection is made (SEC-4). A user's own token can be passed where the host supplies one |
| Outbound guard | An HTTP server's address passes the guard when it is registered and again at every connection (section 8) |
| A dropped connection | A call to a read-only tool is made once more on a new connection. A tool that changes state is not called again: its result is an error, and the model decides |
| What is not used | Sampling, roots and elicitation. A server that asks for one is refused |

*Revised 2026-12-24 (WP-2.7; STATUS.md, section 4):* a provider is made with `McpToolProvider.CreateAsync(registration, pool, tenant)`, which checks the registration and its address and lists the tools; its descriptors, which are hashed into the agent's version, are those of that list, and each run's functions come from the list of the run's tenant's connection, so a tool the server drops fails its call and one it adds is offered when the provider is made again. The registration adds `CredentialScope` (the tenant's scope by default, or the deployment's); a tenant's own registrations wait for a member of the tenant's settings. `McpToolSettings` adds `MaxResultBytes` and `OnOverflow`; approval is a rule of the agent's policy. The pin is `sha256:` over each tool's name, description and canonical input schema. A description is cut at `Prism:Agents:Mcp:MaxDescriptionLength` and placed, after a line that says it is data, in a `<mcp-tool-description>` block it cannot close; a name that had to change, or is too long, ends in a short hash. A failure of the server is `tool.failed`, a refusal of the guard `outbound.blocked` (recorded in the tenant's chain), stdio refused and a broken pin `tool.not_available`. A tenant holds at most `MaxConnectionsPerTenant` connections. The SDK's trace log, which holds whole messages, is dropped, and its other lines are masked of revealed secrets.

*Revised 2026-12-24 (WP-2.7's note):* a tenant's own registrations are its settings' `Tools.McpServers` ([09](09-tenancy-security-and-audit.md), section 2); `TenantMcpServers.ListAsync` gives those at a host the deployment lists, as registrations over Streamable HTTP in the tenant's credential scope, and `TenantMcpServers.CreateProviderAsync(services, tenant, name)` hands one to `McpToolProvider.CreateAsync`; a server the tenant does not have, or whose host is not listed, is `tool.not_available`.

*Revised 2026-12-24 (WP-9.4, findings R-16, R-17, R-19; STATUS.md, section 4):* a stdio server starts with an environment of its own and nothing inherited from the host's: `PATH` and `HOME` (on Windows `PATH`, `PATHEXT`, `SYSTEMROOT`, `SYSTEMDRIVE`, `TEMP` and `USERPROFILE`), and the registration's `Environment`, each variable a secret reference fetched when the process starts, in the registration's credential scope; an environment on an HTTP server is refused. A registration's `AllowPlainHttp` lets that server alone be reached over plain http, to its own host, where `Prism:Agents:Http:Outbound:RequireTls` requires TLS, and the log names the server when its provider is made. The pin covers each tool's title and annotations (the annotations' title and the four hints, an absent hint told from a false one) beside its name, description and schema, so a server cannot drop `destructiveHint` after the review; every pin stored before this change differs and must be renewed (a release note). The client takes its guarded clients under the purpose `mcp:<server>`.

## 8. The outbound guard

*Revised 2026-12-23 (WP-2.6; implementation/STATUS.md, section 4):* the interface, the options, the exception (with `OutboundBlockReason`), `PublicAddress` and `CappedContent` are in `Prism.Agents.Abstractions`, so that an adapter that references nothing else can take a guarded client; the guard and the factory are internal to the core (`Prism.Agents.Net`). Its clients are built over the guard's own handler, not through the host's `IHttpClientFactory`, so that no resilience a host adds to every named client sends a call twice; the handler uses no proxy, which would resolve the name itself, follows redirects itself (each target checked, never from `https` to `http`, credentials dropped when the origin changes), and offers TLS 1.2 and 1.3 only. **Decided by the lead:** the IPv6 forms that carry an IPv4 address are refused, as Prism Gateway refuses them, where this section first judged them by the address they carry. `OutboundEndpointGuard` is the guard behind Prism Gateway's `IEndpointGuard`, which a host registers with `UseEndpointGuard<OutboundEndpointGuard>()`; it is not registered by default, since the gateway's own default refuses every tenant endpoint. A tenant's list can add nothing because tenant settings hold no list yet; the audit record is written by the caller that knows the tenant.

*Revised 2026-12-24 (WP-9.4, findings R-16, R-18; STATUS.md, section 4):* an allow-list per purpose. `OutboundHttpOptions.AllowedHostsByPurpose` lists hosts for the clients of one purpose, keyed by the purpose or its family (the part of `CreateClient(purpose)` before the first `:`; configuration can name only a family): `sandbox` (the remote executor, `sandbox:remote`), `mcp`, `prism-rag`, `a2a`, `model` (a tenant's model endpoint, judged by `OutboundEndpointGuard`) and each tool's name, such as `http_fetch`. `AllowedHosts` stays the list every purpose shares, so a destination of the operator's belongs under its purpose, where a destination a model or a tenant chose cannot reach it. The factory keeps one handler, with its pool of connections, per set of allowances, so a connection made under one purpose's list is never reused by a client of another. Plain http is a connection's own opt-in: `IGuardedHttpClientFactory.CreateClient(purpose, OutboundClientOptions)` with `PlainHttpHosts`, which the remote provider's `AllowPlainHttp` and an MCP registration's `AllowPlainHttp` use for their own host alone (never on a redirect from https, nor to another host); a factory of the host's own that cannot honour it refuses it. `RequireTls = false` still turns plain http on for every client and is still named at start-up. A package reports the plain-text connections its settings allow through `IPlainTextConnectionSource`, and the start-up check names each with its address and setting.

A network destination that comes from a model, from a tool argument or from a tenant's settings passes a guard before any connection is made (SEC-11). The guard is Prism-RAG's, extracted with an options type of its own. The suite contract holds all three products to the same refusal rules and the same test vectors.

```csharp
namespace Prism.Agents.Security;

public interface IGuardedHttpClientFactory
{
    HttpClient CreateClient(string purpose);                 // a client whose every connection the guard has checked
    OutboundHttpOptions Options { get; }
}

public sealed class OutboundHttpOptions                      // Prism:Agents:Http:Outbound
{
    public bool AllowPrivateNetworks { get; set; }           // false
    public IList<string> AllowedHosts { get; } = [];         // exact host names
    public bool RequireTls { get; set; } = true;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public int MaxRedirects { get; set; } = 5;
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;
}
```

| Rule | Design |
|---|---|
| What is refused | Loopback, unspecified and broadcast addresses; the private IPv4 ranges; the carrier-grade range `100.64/10`; link-local, which holds the cloud metadata address; the reserved and multicast ranges; in IPv6 link-local, site-local, unique-local and multicast; the documentation, benchmarking and 6to4-relay ranges; in IPv6 everything outside the global unicast range `2000::/3`; and every IPv6 form that carries an IPv4 address (IPv4-mapped, IPv4-compatible, NAT64, 6to4, Teredo), whatever that address, because the address reached is not the one checked. This is Prism Gateway's rule (`PublicEndpointGuard.IsPublic`), written out as `PublicAddress.IsPublic`: the suite has one |
| The allow-list | A host named in `AllowedHosts` is permitted although its address is private. A tenant's settings can add nothing that the deployment's list does not contain |
| The address that was checked is the address that is used | The guard resolves the name once, inside `SocketsHttpHandler.ConnectCallback`, filters the addresses, and opens the socket itself. There is no second resolution for a rebinding attack to win |
| Redirects | Each hop is a new connection and is checked like the first. At most five |
| Scheme | `http` and `https` only, and `https` unless `RequireTls` is off (NFR-SEC-1). An address with credentials in it is refused |
| Size and time | A response is read through a cap, and every call has a timeout (NFR-REL-3) |
| A refusal | `OutboundBlockedException`, code `outbound.blocked`. It is not transient: retrying cannot help. It is audited as a refused authorisation |

| What the guard covers | How |
|---|---|
| The HTTP tool, and any tool that takes the client from its `ToolContext` | `IGuardedHttpClientFactory` |
| MCP connections over HTTP | The connector takes its client from the factory |
| Event deliveries of the server package | The factory |
| A model endpoint, or a Prism-RAG endpoint, that a tenant's settings name | The factory |
| What it does not cover | An endpoint in the deployment's own configuration, which is the operator's: a local Ollama, the sandbox executors, the database |

Prism-RAG's code has places that reach the network without the guard: a few tool plugins make their own clients. In Prism-Agents a banned-API analyzer keeps `HttpClient`, `SocketsHttpHandler` and raw sockets out of every package that handles a destination from a model or a tenant, so a new tool cannot repeat that.

The test vectors live in one data file, `outbound-guard-vectors.json`, taken from Prism-RAG's security tests: 35 private addresses, 2 IPv6 forms of a public IPv4 address that the suite refuses (Prism-RAG counted them among its 6 public ones), 4 public ones, 7 spellings of loopback, and the redirect to a private address. `TCK-GUARD` runs them. The file is what the suite's conformance kit shares between the products.

## 9. Guardrails

A guardrail is a check on a run's input, on a tool call or on a run's output. It can allow, change, block or escalate to a person (SEC-1). Prism-RAG has no such concept, so this part is new.

```csharp
namespace Prism.Agents.Guardrails;

public interface IInputGuardrail
{
    string Id { get; }
    ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct);
}
public interface IToolCallGuardrail
{
    string Id { get; }
    ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct);
}
public interface IOutputGuardrail
{
    string Id { get; }
    ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct);
}

public sealed record ToolCallGuardrailContext(TenantId Tenant, RunId Run, string Agent, int Step, string CallId,
    ToolDescriptor Tool, JsonElement Arguments, RunPrincipal? User);              // the input and output contexts carry the messages in its place

public abstract record GuardrailVerdict
{
    public sealed record Allow : GuardrailVerdict;
    public sealed record Change(JsonElement Replacement, string Reason) : GuardrailVerdict;
    public sealed record Block(string Reason) : GuardrailVerdict;
    public sealed record Escalate(string Reason) : GuardrailVerdict;
}
```

| Stage | Checked when | Change | Block | Escalate |
|---|---|---|---|---|
| Input | Before the first step, and on every later message from the user | The input is replaced | The run ends failed, `guardrail.blocked`, before any model call | The run waits for a person. An approval lets it proceed; a rejection ends it |
| Tool call | At screening | The arguments are replaced | The call is denied, and the model receives the reason | The call waits for approval |
| Output | On the final answer, after its schema is validated | The output is replaced | The run ends failed, and the output is withheld from the result | The run waits for a person before the output is released |

| Rule | Detail |
|---|---|
| Order | Guardrails of a stage run in registration order. A change feeds the next guardrail. The first block ends the stage |
| Fail closed (SEC-9) | A guardrail that throws, or does not answer within its time (10 seconds by default), blocks, with `guardrail.unavailable` |
| Recorded | Every verdict is an event, `guardrail.verdict`, and an audit record (SEC-7). It is in the journal, so a replayed step does not ask the guardrail again |
| Who is asked on escalation | The approvers of the approval rule that the guardrail's registration names. An escalation with no such rule is a configuration error, found when the agent is built |
| A guardrail that calls a model | Uses the gateway, under the run's budget. Its tokens are the run's, attributed to the guardrail |
| Scope | Registered on an agent, or for every agent of a deployment. A tenant's settings can add the deployment's named guardrails to its agents, and cannot remove one |

**Output guardrails and streaming.** Text deltas reach the caller as the model writes them. An output guardrail judges the whole answer, so it runs when the answer is complete. By default the deltas stream, and a block arrives after them as `run.failed`: the caller has seen text that the result then withholds. An agent whose output must never be seen before it is judged sets `OutputRelease.AfterGuardrails`. The deltas of the final answer are then held until the verdict, at the price of the delay. This is a choice per agent, and the default keeps the path unbuffered (NFR-PERF-2).

The core ships two guardrails: one that blocks or masks text matching a set of patterns, which reuses the extracted pattern redactor, and one that limits the size of an input. Anything that needs a model or a service is the developer's, or a separate package's.

*Revised 2026-12-24 (WP-2.8):* as built, the input guardrails run at admission, after the before-run hooks: a change is the input stored, and a block refuses the start with `guardrail.blocked` (or `guardrail.unavailable`), before any run, session message or model call exists. An escalation of the input or the output blocks until a run can wait for a person on them. The output guardrails judge the final answer before its step's commit; a block withholds it from the result and the session. A tool-call guardrail's registration carries its escalation rule (`AddGuardrail(guardrail, escalateTo: rule => …)`, `GuardrailSet.Escalations`), and an escalation with none, such as a deployment's guardrail's, denies the call. `GuardrailVerdict.Allowed` is the allow. A verdict that is not an allow is an audit record at every stage, and the event `guardrail.verdict` at the output stage. The two shipped guardrails are not built yet.

## 10. Built-in tools

| Tool | In | What it does | Risk |
|---|---|---|---|
| `ask_user` | Core | Asks the end user a question and waits for the answer. Its verdict is `NeedsInput`: the run parks, and the answer becomes the result (HIL-4) | read-only |
| `handoff_to_<agent>` | Core | Hands the conversation to another agent ([04](04-agent-runtime.md), section 10.3) | read-only |
| `delegate_to_<agent>` | Core | Calls another agent and returns its result ([04](04-agent-runtime.md), section 10.2) | that of the delegate's most dangerous tool |
| `execute_code` | Core, with a sandbox provider | Runs Python or JavaScript in a sandbox ([10](10-sandbox-and-files.md), section 11) | state-changing |
| `http_fetch` | `PrismAI.Agents.Tools` | Fetches a URL through the outbound guard, with a size cap | read-only |
| `file_read`, `file_write`, `file_list` | `PrismAI.Agents.Tools` | Read and write the files of the run and its session, through the file store | read-only; state-changing for `file_write` |

`PrismAI.Agents.Tools` is optional (TOOL-10, a Could). An agent has none of these tools unless its definition adds them.

*Revised 2026-12-24 (WP-2.9; implementation/STATUS.md, section 4):* as built. `ask_user` is `RuntimeTools.AskUser()`, recognised by screening by its function, whose last stage gives its call the verdict `NeedsInput`; `execute_code` is declared as `RuntimeTools.ExecuteCodeDescriptor`. The package's tools come from `BuiltInToolProvider`, one tool at a time (`AddBuiltInTools`, `BuiltInTools.Create`); `http_fetch` reaches only the hosts it was added with, none by default, through `IGuardedHttpClientFactory`, with a size cap and a content-type filter, and its refusals are audited as `outbound.blocked`.

*Revised 2026-12-24 (WP-2.9's note):* `http_fetch` also honours the tenant's `Tools.HttpFetchHosts`: a host, and the host a redirect ended at, must be on the tool's list and, where the tenant has one, on the tenant's; a refusal of the tenant's is audited as `outbound.blocked` with the reason `not_allowed_by_tenant`. `ask_user` takes a time limit from `Prism:Agents:Approvals:QuestionExpiry` ([08](08-run-hosting-and-human-in-the-loop.md), section 4.6).

## 11. Calls that do not come from the model

```csharp
public interface IToolCallPipeline
{
    ValueTask<ToolResult> InvokeAsync(ToolCallRequest request, CancellationToken ct);      // screens, then executes
}
public sealed record ToolCallRequest(string Tool, JsonElement Arguments, ToolCallOrigin Origin, string CallId);
public enum ToolCallOrigin { Model, Sandbox, Delegate, Provider }
```

| Origin | Path |
|---|---|
| The model | Screening as section 3, execution through the function-invoking client's `FunctionInvoker` |
| Code in a sandbox | `IToolCallPipeline.InvokeAsync`, with the origin `Sandbox`. The same policy, approval and audit apply (SBX-9). [10](10-sandbox-and-files.md), section 12 says what happens when such a call needs approval |
| A delegate's own tools | The delegate is a run, and its calls pass the pipeline in its own steps |
| A provider's hosted tool | Recorded and audited, with the origin `Provider`; it was executed by the provider ([05](05-model-gateway.md), section 10) |

In a dry run, a tool whose class is state-changing or destructive is not executed: execution returns "not executed: dry run", with the call it would have made ([04](04-agent-runtime.md), section 9.5).

*Revised 2026-12-24 (WP-2.10):* `ToolCallRequest` carries the run's tenant, run and step beside the four members above, and `ToolResult` is the outcome, the content the caller reads, the error code, and the flag and file of a bounded result. Which origins may call which tools is `OriginPolicy`, which allows the model's calls alone and is not a host setting in version 1.0 (ADR-024); its stage follows the allow-list. A direct call has no row in the step's journal, which keeps the calls of the model's response: it is recorded in the audit trail as `tool.call` with its origin, verdict and outcome. A direct call that needs approval is refused with `tool.approval_unavailable`.

## 12. What is extracted

| Part | In Prism-RAG | In Prism-Agents |
|---|---|---|
| Tool description | `ToolDescriptor`, with `HasSideEffects` and `RequiresApprovalByDefault` | Grows a risk class, a timeout, a retry policy and result limits. A tool with side effects maps to state-changing; approval by default becomes an approval rule |
| Tool packages | `IAgentToolProvider`, `ToolActivationContext` | Move as `IToolProvider` |
| Result handling | `ToolResultPolicy`: masks credentials, cuts at 16,000 characters, delimits | Moves into section 5. The limit becomes a setting, and storing a large result is new |
| Timeouts | `ToolTimeouts.Apply`; no default limit | Moves. A default limit is new |
| Repeated calls | `ToolLoopGuard`: answers the fourth identical call with a message | Replaced by the run's repeated-call limit, which ends the run (AGT-15) |
| Approval | `ApprovalToolWrapper` over the framework's `ApprovalRequiredAIFunction`, with one decision for every call of a turn | Not moved. Approval is a verdict of screening, decided per call |
| Schema checking | `JsonSchemaChecker` | Moves |
| MCP | Connector, pool, tool source, URL policy | Move. The reaper, the name prefix, the pin and the risk class are new |
| Outbound guard | `SsrfGuard`, `GuardedHttpClientFactory`, `CappedContent`, the vectors in a test class | Move. The vectors become a data file, and the analyzer rule is new |
| Guardrails | None | New |
| Risk classes, argument validation at call time, tool retry | None | New |
| The conformance kit | `TCK-TOOL`, 5 cases | Moves, for tool packages |
