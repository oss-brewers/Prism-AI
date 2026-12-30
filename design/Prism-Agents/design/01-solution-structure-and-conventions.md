# 01 — Solution Structure and Conventions

This document specifies how Prism-Agents is divided into packages, what each may depend on, how a host application composes them, and the conventions that every package follows: configuration, errors, identifiers, versions. It also states what is taken from Prism-RAG's runtime and what is not. It satisfies section 6 of the requirements, and sections 7.16, 7.17, 8.5 and 8.6 in part.

The system view is in the [architecture document](../architecture/prism-agents-architecture.md). Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. Names

| Kind | Form | Example |
|---|---|---|
| Package | `PrismAI.Agents`, then the area | `PrismAI.Agents.Stores.PostgreSql` |
| Assembly and root namespace | `Prism.Agents`, then the area | `Prism.Agents.Stores.PostgreSql` |
| Configuration | Keys under `Prism:Agents:` | `Prism:Agents:Limits:Ceiling:MaxSteps` |
| Database | Schema `prism_agents`, roles `prism_agents_owner` and `prism_agents_app` | |
| Telemetry | Source and meter `Prism.Agents`; metrics `prism.agents.*` | |
| Command-line tool | `prism-agents` | |
| Container images | `prism-agents-sandbox`, `prism-agents-sandbox-executor` | |

Package identifiers start with `PrismAI`, as those of Prism AI Workflow (`PrismAI.Workflow`) and of Prism-RAG's client (`PrismAI.RAG.Client`) do. Namespaces start with `Prism.Agents`, as Prism AI Workflow's start with `Prism.Workflows`. No namespace has a segment named `Workflow`: inside such a namespace the framework's `Workflow` type could not be written unqualified, which is the reason Prism AI Workflow gives for its plural. ADR-003 records the choice as proposed.

## 2. Packages

![The packages of Prism-Agents: two core packages over Prism Gateway's abstractions, adapters for stores, the run host, the sandbox, MCP and Prism-RAG, tooling for tests and operations, and what each depends on](../architecture/images/prism-agents-packages.svg)

*Figure 1. Packages and the direction of their dependencies.*

| Package | Contains | Depends on, beyond the abstractions | In 1.0 |
|---|---|---|---|
| `PrismAI.Agents.Abstractions` | Every interface of [03](03-extension-points-and-conformance.md), the records they exchange, the error model, the run events | `Microsoft.Agents.AI.Abstractions`, `Microsoft.Extensions.AI.Abstractions`, the .NET hosting abstractions, `PrismAI.Gateway.Abstractions` | yes |
| `PrismAI.Agents` | The engine: the stepper, the three pipelines, the model-access decorators that sit above Prism Gateway ([05](05-model-gateway.md)), guardrails, the in-process host, the in-memory stores, the audit chain, the outbound guard, the code tool, health checks | `Microsoft.Agents.AI`, `Microsoft.Extensions.AI` | yes |
| `PrismAI.Agents.Stores.PostgreSql` | The PostgreSQL stores, their migrations | `Npgsql` | yes |
| `PrismAI.Agents.PrismWorkflow` | The Prism AI Workflow run host, and the agent node for business workflows | `PrismAI.Workflow` | yes |
| `PrismAI.Agents.Mcp` | The MCP client | `ModelContextProtocol` | yes |
| `PrismAI.Agents.PrismRag` | The Prism-RAG context provider, retrieval tools and memory | `PrismAI.RAG.Client`, `PrismAI.Agents.Mcp` | yes |
| `PrismAI.Agents.Sandbox.Container` | The container provider | A client of the container engine's API | yes |
| `PrismAI.Agents.Sandbox.Remote` | The remote provider | — | yes |
| `PrismAI.Agents.Testing` | `AgentTestHost`, record and replay, test doubles for tools, approvals and the clock, over Prism Gateway's scripted model | `PrismAI.Gateway.Testing`, `PrismAI.Agents.Stores.PostgreSql`, Testcontainers | yes |
| `PrismAI.Agents.Conformance` | The conformance suites | `PrismAI.Agents.Testing`, the test framework | yes |
| `PrismAI.Agents.Cli` | The `prism-agents` tool | `PrismAI.Agents.Stores.PostgreSql` | yes |
| `PrismAI.Agents.Server` | Runs over HTTP, and the operator console it serves | ASP.NET Core, `PrismAI.Agents.PrismWorkflow` | Should |
| `PrismAI.Agents.OpenTelemetry` | Resource and subscription helpers | The OpenTelemetry hosting package | Should |
| `PrismAI.Agents.Evaluation` | The evaluation harness | `Microsoft.Extensions.AI.Evaluation` | Should |
| `PrismAI.Agents.Declarative` | Agents from declarative files | The framework's declarative package | Should |
| `PrismAI.Agents.Tools` | HTTP fetch, file access | — | Could |
| `PrismAI.Agents.Protocols.A2A` | The Agent-to-Agent adapter. A preview | The protocol's own SDK, `A2A.AspNetCore` (a preview; not the framework's hosting package, which brings a tokenizer: WP-7.5) | after 1.0 |

Two things ship that are not packages: the executor application, as a container image, and the default sandbox image ([10](10-sandbox-and-files.md), sections 9 and 10). The operator console is static files inside the server package.

*Revised 2026-12-24 (decision D14):* there is no model provider package and no tokenizer package. A model provider's SDK, a tokenizer and a price table are Prism Gateway's, and `build/dependency-rules.json` forbids them in every project of this solution. A host names Prism Gateway's engine and providers (`PrismAI.Gateway`, `PrismAI.Gateway.Providers.Anthropic`, `.OpenAI`, `.Ollama`) in its composition root, beside `PrismAI.Agents`.

Two packages that a durable deployment needs belong to Prism AI Workflow: `PrismAI.Workflow.Stores.PostgreSql` and `PrismAI.Workflow.Messaging.PostgreSql`. They are conditions FLW-1 and FLW-3 ([08](08-run-hosting-and-human-in-the-loop.md), section 5), met by Prism AI Workflow's FL-1 and FL-2.

## 3. Dependency rules

An architecture test project enforces each rule and fails the build when one is broken. The packages each project may reference are listed in `build/dependency-rules.json`, which the tests read.

| # | Rule | Requirement |
|---|---|---|
| 1 | `Prism.Agents.Abstractions` references the framework's two abstraction packages, the .NET abstractions and `PrismAI.Gateway.Abstractions`, and nothing else | EXT-2; decision D14 |
| 2 | `Prism.Agents` adds `Microsoft.Agents.AI` and `Microsoft.Extensions.AI`. It references no provider SDK, no database driver, no web framework, no Prism-RAG package, no Prism AI Workflow package and no part of Prism Gateway beyond its abstractions | EXT-2 |
| 3 | An adapter references the abstractions, the core where it must, and its own dependency. Adapters do not reference one another, except where the dependency table says so: the Prism-RAG connection uses the MCP client; the conformance suites and the evaluation harness use the testing package, which uses the PostgreSQL stores; the tool uses the PostgreSQL stores and the evaluation harness; the server uses the Prism AI Workflow host; the executor uses the container provider | EXT-1 |
| 4 | No package references a preview package unless it is itself marked as a preview | PLT-4 |
| 5 | No experimental type of the framework appears in a public signature. A suppression of an experimental diagnostic is allowed only in the adapter files that the test lists | PLT-4 |
| 6 | Models are `IChatClient`, tools are `AIFunction`, context sources are `AIContextProvider`, history stores are `ChatHistoryProvider`, context strategies are `IChatReducer`. No package declares an interface that stands in for one of these | PLT-2 |
| 7 | Nothing reaches a non-public member of the framework: no reflection with non-public binding outside test projects, and no access granted to internals | PLT-3 |
| 8 | Every public member that returns a task, or an asynchronous sequence, takes a cancellation token | PLT-7 |
| 9 | Banned outside the places that own them: creating an `HttpClient` or a socket, starting a process, loading code dynamically, reading the system clock, writing to the console | SEC-11, SBX-1 |
| 10 | The session setting that opens a scope across tenants is written by two types only: one for the management scope, one for the system scope | TEN-14 |
| 11 | No project references a model provider's SDK, a tokenizer or a price table, directly or through another package. `PrismAI.Workflow` is referenced by `Prism.Agents.PrismWorkflow` only, and `PrismAI.RAG.Client` by `Prism.Agents.PrismRag` only | Decision D14; EXT-2 |

Dependencies point down: a host application references adapters, adapters reference the abstractions, and the abstractions reference the framework. In the suite the same holds between components: Prism-RAG uses Prism-Agents, Prism-Agents uses Prism AI Workflow, and both reach models through Prism Gateway, which uses none of them.

## 4. Solution layout

```
src/
  Prism.Agents.Abstractions/        Prism.Agents/
  Prism.Agents.Stores.PostgreSql/   Prism.Agents.PrismWorkflow/
  Prism.Agents.Mcp/                 Prism.Agents.PrismRag/
  Prism.Agents.Sandbox.Container/   Prism.Agents.Sandbox.Remote/    Prism.Agents.Sandbox.Executor/
  Prism.Agents.Server/              Prism.Agents.WebUI.Operator/    Prism.Agents.OpenTelemetry/
  Prism.Agents.Cli/                 Prism.Agents.Tools/             Prism.Agents.Declarative/
  Prism.Agents.Testing/             Prism.Agents.Conformance/       Prism.Agents.Evaluation/
  Prism.Agents.Protocols.A2A/
tests/
  <one unit-test project per source project>
  Prism.Agents.ArchitectureTests/   Prism.Agents.FrameworkProbe/    Prism.Agents.PrismWorkflow.Probe/
  Prism.Agents.IntegrationTests/    Prism.Agents.SecurityTests/     Prism.Agents.Benchmarks/
samples/
  QuickStart/  Approvals/  DurableApprovals/  CodeInterpreter/  KnowledgeAgent/  MultiAgent/
  Evaluation/  Server/  ThirdPartyProvider/
images/
  sandbox/  executor/
build/                               pinned versions, banned symbols, the licence allow-list, pipeline scripts
```

The specifications — `product/requirements/`, `architecture/`, `design/`, `implementation/` — are in `design/Prism-Agents` of the suite's repository, beside the solution's folder `products/Prism-Agents`.

## 5. Conventions of the public API

| Topic | Rule |
|---|---|
| Language | C# on the suite's .NET version (.NET 11), nullable reference types on, warnings as errors. *Revised 2026-12-23: was .NET 10; the owner's decision, NFR-MNT-3* |
| Types | `sealed` unless designed for inheritance. Data is a `record` with `required` and `init` members. Options are mutable until the host is built and read-only after |
| Asynchrony | `ValueTask` on paths that often complete at once, `Task` otherwise, `IAsyncEnumerable` for a stream. The cancellation token is the last parameter. No member blocks on a task (PLT-7) |
| Time | `TimeProvider`, injected. Nothing reads the system clock, so every timeout, expiry and limit can be tested without waiting (EVL-5) |
| Serialisation | `System.Text.Json` with source-generated contexts. Camel case on the wire and in events; snake case inside `jsonb` |
| Trimming | The two core packages are trimmable and compatible with ahead-of-time compilation, as the framework's are |
| Documentation | Every public type and member has a documentation comment. A missing one is a build error (NFR-MNT-2) |
| Analyzers | The .NET analyzers at the latest level, the public-API analyzer with checked-in baselines, the banned-API analyzer with the list of section 3 |
| Preview surface | Marked with `[Experimental("PRISMAGENTS001")]`, so that using it is a deliberate act |

## 6. Composition

Prism-Agents integrates with the .NET generic host: services through dependency injection, settings from .NET configuration, logs through `ILogger` (PLT-6).

```csharp
public static PrismAgentsBuilder AddPrismAgents(this IServiceCollection services,
    IConfiguration? configuration = null, Action<PrismAgentsOptions>? configure = null);
```

`AddPrismAgents` registers the engine with the in-process run host, the in-memory stores, the deny-all authorizer and the configuration secret provider. With Prism Gateway registered beside it, which supplies the models, that is a working runtime with no external service other than a model provider (DX-1). Each later call on the builder replaces or adds one thing.

*Revised 2026-12-23 (WP-1.3):* the in-memory stores are refused at start-up when the host's environment is production, unless `Prism:Agents:Stores:InMemory:AllowInProduction` is true (plan 02, WP-1.3), so that a production host with no durable store fails before it loses a run. The .NET generic host takes production as its environment when none is set, so the quick start below runs as written in the development environment (`DOTNET_ENVIRONMENT=Development`, as `dotnet run` with a launch profile sets it), and anywhere else with that setting. *Revised 2026-12-23 (the owner's decision):* the refusal stays, and the quick start is not exempt: it is run with `DOTNET_ENVIRONMENT=Development`, or with `Prism:Agents:Stores:InMemory:AllowInProduction` set (STATUS.md, section 4).

**The quick start (DX-3).** A working agent with one tool, in fewer than 20 lines of application code:

```csharp
using System.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Tools;
using Prism.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic();
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("helper", agent => agent
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithInstructions("You answer briefly.")
        .AddTool(AIFunctionFactory.Create(Weather, "weather"), ToolRisk.ReadOnly));

using var host = builder.Build();
await host.StartAsync();
var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest { Agent = "helper", Input = [new(ChatRole.User, "What is the weather in Pune?")] }, default);
Console.WriteLine(result.Output);
await host.StopAsync();

[Description("Gets the weather for a city.")]
static string Weather([Description("The city.")] string city) => $"Sunny in {city}.";
```

Prism Gateway reads the model's credential from configuration (`Prism:Gateway:Secrets:anthropic`) through its default secret provider. The sample is a project in `samples/QuickStart`, compiled and run by a test with Prism Gateway's scripted model in place of the provider, so it cannot rot; the sample also falls back to that model when no key is set (`UseScriptedModelWhenNoKey`).

*Revised 2026-12-24 (WP-8.9):* the code first shown here predated decision D14's split, and now follows the sample: the sample (`samples/QuickStart/Program.cs`, shown unchanged by `docs/getting-started/quick-start.md`) registers Prism Gateway with `AddPrismGateway(builder.Configuration).AddAnthropic()`, builds its `RunRequest` with an initializer, names the tool (`AIFunctionFactory.Create(Weather, "weather")`, since a local function's own name is compiler-generated), and starts and stops the host around the run; it is 15 lines of application code (STATUS.md, section 4).

## 7. Configuration and validation

| Rule | Detail |
|---|---|
| One root | Every key is under `Prism:Agents:`. [11](11-observability-hosting-and-operations.md), section 8 lists the sections |
| Options | Each section binds to an options class with validation attributes and a validator, checked when the host starts |
| Errors name the setting and the fix (EXT-3) | A failed validation says which key, what value it found, and what would be valid: "`Prism:Agents:Sandbox:MinimumIsolation` is `UserSpaceKernel`, and the container provider's runtime gives `SharedKernel`. Set `Prism:Agents:Sandbox:Container:Runtime` to a runtime with a kernel of its own, such as `runsc`, or lower the minimum on purpose." |
| Agents | An agent's definition is validated when the agent is built, with the checks of [04](04-agent-runtime.md), section 2.4. Every error of one agent is reported together |
| When | At start-up, for options and for agents registered in code. On first use, for an agent that a source supplies |
| Never during a run | A setting that is wrong is found before a run starts. A run does not fail on a missing capability or a rule with no approver |

```csharp
public sealed record ConfigurationError(string Code, string Setting, string Message, string Fix);

public sealed class AgentConfigurationException : AgentException
{
    public string? Agent { get; }
    public IReadOnlyList<ConfigurationError> Errors { get; }
}
```

## 8. The error model

Failures are reported as a documented set of error types with stable codes. Each states whether a retry can succeed (EXT-6).

```csharp
namespace Prism.Agents;

public sealed record AgentError(string Code, ErrorKind Kind, string Message, bool Retryable,
    TimeSpan? RetryAfter = null, IReadOnlyDictionary<string, object?>? Metadata = null);

public enum ErrorKind
{
    Unexpected, Validation, Forbidden, NotFound, Conflict, Unprocessable,
    RateLimited, LimitExceeded, PolicyDenied, DependencyFailed, Cancelled
}

public class AgentException : Exception { public AgentError Error { get; } }
```

| Where | Form |
|---|---|
| An operation that is refused or fails | An `AgentException`, or a subclass: `AgentConfigurationException`, `RunRefusedException`, `PermissionDeniedException`, `AgentRunFailedException` |
| A run that ends | Not an exception. `RunResult.Error` carries the `AgentError`, and `RunResult.EndReason` says how the run ended |
| A port | An adapter throws the port exceptions below. The component that called it maps them to an `AgentError` |
| Over HTTP | Problem details with `code`, `retryable` and the trace id, which is the suite contract's error shape |

| Port exception | Meaning | A retry can succeed |
|---|---|---|
| `TransientPortException` | The dependency failed in a way that may pass | yes |
| `ThrottledPortException` | It refused for load, and may say when to return | yes, after the delay |
| `TimeoutPortException` | It did not answer in time | yes |
| `PermanentPortException` | The request can never succeed as it is | no |
| `AuthenticationPortException` | The credential was refused | no |
| `CapabilityNotSupportedException` | The adapter cannot do what was asked | no |

These exceptions are Prism-RAG's, moved, so the extracted sandbox, MCP and audit code throws what it throws today. A model call's failures are Prism Gateway's exceptions, with the `model.*` codes below (decision D14). *Revised 2026-12-23 (WP-0.8, [extraction record](../implementation/extraction-record.md), section 1):* their names and meaning moved, not their hierarchy. In Prism-RAG a timeout and a throttle are kinds of `TransientPortException`; here every port exception derives from `PortException` directly and states `Retryable`. Extracted code that catches `TransientPortException` to mean "retryable" tests `Retryable` instead.

| Area | Codes |
|---|---|
| General | `unexpected` (a failure that was not foreseen; its message says nothing of the cause), `configuration.invalid` (the error of an `AgentConfigurationException`, whose `Errors` carry the codes of each setting). *Revised 2026-12-23: both added by WP-0.3, which needed a code for each* |
| Tenant | `tenant.unresolved`, `tenant.suspended`, `tenant.unavailable`, `tenant.not_found`, `tenant.deleting`. *Revised 2026-12-24: the last two added by WP-3.10: an administration call on a tenant that does not exist, and one that the tenant's deletion does not allow (withdrawing a deletion that has started, suspending a tenant being deleted)* |
| Agent | `agent.unknown`, `agent.model_unknown`, `agent.version_conflict`, `agent.version_unavailable`, `agent.target_unknown` |
| Model | `model.capability_missing`, `model.auth_failed`, `model.rate_limited`, `model.timeout`, `model.unavailable`, `model.bad_request`, `model.bad_response`, `model.unknown`, `connection.unknown`, `route.unknown`, `model.not_permitted`, `endpoint.blocked`, `gateway.unavailable`. *Revised 2026-12-23: the last six added by WP-1.4, Prism Gateway's codes, so that a failed model call reaches the error with the gateway's code unchanged ([05](05-model-gateway.md), section 5.1)* |
| Tool | `tool.invalid`, `tool.risk_missing`, `tool.not_available`, `tool.arguments_invalid`, `tool.failed`, `tool.approval_unavailable`. *Revised 2026-12-23: `tool.arguments_invalid` added by WP-2.2, the code of a call whose arguments do not match the tool's schema (the verdict `Invalid` of [06](06-tools-and-guardrails.md), section 2), which `tool.invalid`, a tool's definition, does not name* |
| Policy | `policy.not_permitted`, `policy.denied`, `policy.unavailable`, `settings.exceeds_deployment`, `settings.version_conflict` (a write of a tenant's settings over a version that is no longer current; the same code as Prism Gateway's). *Revised 2026-12-23: `settings.version_conflict` added by WP-1.3, for the stale write that `ITenantStore` refuses* |
| Approval | `approval.rule_invalid`, `approval.expired`, `approval.decision_refused`. *Revised 2026-12-24: the last added by WP-4.11: a decision that the approver rules do not admit (not an assignee, the user the run acts for where duties are separated, or an edit the rule does not allow), refused by a host that enforces them and audited ([08](08-run-hosting-and-human-in-the-loop.md), sections 4.3 and 4.7); plan 05 named the refusal `Forbidden`* |
| Limits and quotas | `limits.invalid`, `limits.above_ceiling`, `limits.cost_unpriced`, `quota.exceeded`, `quota.exhausted` |
| Run | `run.idempotency_conflict`, `run.not_found`, `run.not_waiting`, `run.already_answered`, `run.not_suspended`, `run.already_ended`, `run.not_ended`, `run.step_limit`, `run.token_budget`, `run.cost_budget`, `run.time_limit`, `run.loop_detected`, `run.cancelled`, `run.depth_limit`, `run.agent_limit` (WP-7.1). *Revised 2026-12-24: `run.already_answered` added by WP-4.7 and WP-4.10: a second decision on an approval, or a second answer to a question, once the first is journalled (plan 05 named it `Conflict` and `AlreadyAnswered`)* |
| Guardrails and hooks | `guardrail.blocked`, `guardrail.unavailable`, `hook.vetoed` |
| Output and context | `output.invalid`, `context.window_exceeded`, `knowledge.unavailable`, `context.strategy_rejected`, `context.integrity_violated`. *Revised 2026-12-24: the last two added by WP-5.2: a strategy whose result separated a call from its result, replaced by the window strategy (a warning; [07](07-context-memory-and-knowledge.md), section 3), and a history that no strategy could make whole* |
| Session | `session.busy`, `session.expired`, `session.format_unsupported`. *Revised 2026-12-24: added by WP-5.1: a start on a session that another run is advancing, a session past its expiry, and a message written in a format this release cannot read ([07](07-context-memory-and-knowledge.md), section 2)* |
| Sandbox and files | `sandbox.unavailable`, `sandbox.isolation_too_low`, `sandbox.image_not_pinned`, `sandbox.control_unavailable`, `file.corrupt`, `file.limit_exceeded`, `file.media_type_not_allowed`. *Revised 2026-12-23: the last two added by WP-6.4, for a write that passes a limit of `Prism:Agents:Files` and a media type it does not allow* |
| Security | `auth.forbidden`, `outbound.blocked`, `redaction.failed`, `content.key_unavailable`, `content.corrupt`. *Revised 2026-12-23: the last three added by WP-3.9: a redactor that failed, so that the content was not stored (SEC-9); a key the provider cannot give or no longer holds; a stored value that fails its authentication or that this release cannot read ([02](02-domain-and-data-design.md), section 9)* |
| Host and store | `host.start_refused`, `host.lost`, `host.retries_exhausted`, `checkpoint.unsupported`, `checkpoint.corrupt`, `store.unavailable`, `host.erase_failed`. *Revised 2026-12-24: `host.erase_failed` added: the run host did not erase what it holds of a run or a tenant (Prism AI Workflow's eraser answered that the instance is still running, retryable, or that a store cannot erase, final); it was `host.start_refused`* |
| The server package | `request.invalid`, `request.too_large`, `request.stream_limit` (retryable), `file.not_found`, `host.not_supported`. *Revised 2026-12-24: added by WP-8.4: a request over HTTP whose body, route value or query value is not well formed; a body above the server's limit; one event stream more than a caller may hold open; a file that the run does not have; and an operation the run host does not offer, such as a suspension or a queue of approvals (a `CapabilityNotSupportedException` answered over HTTP, 501). The server answers each as problem details ([11](11-observability-hosting-and-operations.md), section 9)* |

*Revised 2026-12-23 (WP-1.8):* `run.not_found` added: the run host refuses a call on a run the tenant does not have with it, and a run of another tenant is not found either (TEN-3); `IRunControl` (WP-1.13) answers with it too.

The codes are constants of `AgentErrorCodes` in the abstractions package, each described in `AgentErrorCatalogue` with its kind, whether a retry can succeed and a default message. A test fails when one is removed or renamed, and the catalogue is held to a committed snapshot.

## 9. Identifiers, time and formats

| Topic | Rule |
|---|---|
| Identifiers | Opaque and time-ordered: version 7 UUIDs, generated by the application. A host may supply its own run id and session id ([02](02-domain-and-data-design.md), section 2) |
| The run id | One identifier for a run in all three products. It is the idempotency key of the Prism AI Workflow instance |
| The tool-call id | The provider's id for the call. It is the same on every attempt and after every resume (STA-4) |
| Time | UTC, in RFC 3339 on every interface |
| Format versions | Every value that outlives a process states the version that wrote it: a cursor, a journal row, a content envelope, a `jsonb` value, an export. A release reads what any earlier release of the same major version wrote (STA-5) |

## 10. Platform and versions

| Requirement | Design |
|---|---|
| NFR-MNT-3 | Packages target the suite's .NET version, the one every component of the Prism AI suite targets: .NET 11 for version 1.0. Every release is tested on it. There is no matrix of .NET versions: a test that checks the target framework of the built assemblies (`BuildSmokeTests`) proves it. *Revised 2026-12-23: was .NET 10, tested on every supported version; the owner's decision* |
| NFR-PRT-1 | Windows, Linux and macOS, and a Linux container. A sandbox provider states the platforms it supports |
| PLT-5 | Each release states the range of framework versions it supports, and its pipeline runs the tests against the lowest and the highest. For version 1.0 the lowest is Agent Framework 1.29 (decision D9) |
| PLT-4 | The core depends on stable releases only. One part of a stable package is marked experimental and is used: the compaction strategies. They are behind one adapter file ([07](07-context-memory-and-knowledge.md), section 3) |
| PLT-3 | Prism-Agents extends the framework through its public extension points: `IChatClient` decorators, the function-invoking client's invoker, context and history providers, the agent builder. Rule 7 of section 3 keeps it so |
| PLT-8 | The probe project compiles and runs against the pinned framework version and fails the build when a type, a member or a behaviour that the design relies on has changed. [04](04-agent-runtime.md), section 12 lists what it pins |
| The suite | A suite release names one .NET version and one framework version, and all three products build against them. Prism-Agents' probe is the start of the shared probe that the suite plans |

The framework releases a minor version about every ten days. The probe, the supported range and the one adapter file are what keep that from becoming a standing emergency.

## 11. The extraction

Version 1.0 is built by extraction from the agent runtime of Prism-RAG (decision D12), from its current code by the owner's decision of 2026-12-23, with each part checked again when Prism-RAG 1.0 ships. The requirements name four parts to start from: tool governance, the MCP client, the sandbox and the audit chain. The fifth part of that runtime, the model gateway pipeline, is extracted into Prism Gateway and not here (PLT-11; decision D14).

*Revised 2026-12-30 (decision D12, as revised):* no check "when Prism-RAG 1.0 ships" follows, because no Prism-RAG 1.0 is released as the platform this section read. Before anything was released, the owner decided that Prism-RAG is the suite's context layer, and the runtime described here has left it. The code this section read is kept under the tag `prism-rag-platform-fixed-point`: its `src` and `tests` trees are the ones the extraction ran against (the [extraction record](../implementation/extraction-record.md), section 9). The table below says what existed in Prism-RAG then, not what Prism-RAG holds now.

Prism-RAG's code was read for this design, type by type. The reading confirms the decision and corrects one assumption. The requirements expect that most of what Prism-Agents adds already exists in that runtime. About half does.

| Concern | What exists in Prism-RAG | Verdict | Specified in |
|---|---|---|---|
| Model gateway | The decorators for usage, rate limiting, redaction and metadata; failover over a model group; retry in the HTTP layer; the resolver | Goes to Prism Gateway, not here (decision D14) | Prism Gateway's [design 08](../../Prism-Gateway/design/08-extraction-and-adoption.md); [05](05-model-gateway.md), section 1 |
| Provider clients | Plugins for Anthropic, OpenAI, OpenAI-compatible endpoints and Ollama, each with an error-mapping decorator | Go to Prism Gateway, not here (decision D14) | Prism Gateway's [design 08](../../Prism-Gateway/design/08-extraction-and-adoption.md) |
| Tool governance | A tool descriptor, the result policy, timeouts, a loop guard, an approval wrapper | Moves in part. The result policy and timeouts move. Approval and the loop guard are replaced | [06](06-tools-and-guardrails.md), section 12 |
| MCP client | Connector, connection pool, tool source | Moves with small adapters | [06](06-tools-and-guardrails.md), section 7 |
| Sandbox | The port, the container and remote providers, an executor, the conformance kit, the escape tests | Moves with adapters, except the executor, which is rewritten. The port grows | [10](10-sandbox-and-files.md), section 16 |
| Audit chain | A hash-chained log, with verification and export; one chain per database | Moves with a change: one chain per tenant, and an anchor | [09](09-tenancy-security-and-audit.md), section 8 |
| Outbound guard | The guard, the guarded client factory, the vectors | Moves | [06](06-tools-and-guardrails.md), section 8 |
| Agent construction | A factory over `ChatClientAgent`, the strategy selector, the structured-output handler, the schema checker | Moves | [04](04-agent-runtime.md), [07](07-context-memory-and-knowledge.md) |
| Test doubles and kits | The scripted model, cassettes, the conformance base classes, four kits | Move, except the scripted model and the model kit, which go to Prism Gateway | [13](13-test-strategy-and-quality-gates.md) |
| The framework probe | 25 tests with no reference to Prism-RAG | Moves as it is | [04](04-agent-runtime.md), section 12 |
| Prism AI Workflow's stores on PostgreSQL | Seven of the twelve, inside Prism-RAG's host plugin, with no dependency on the platform | Move to the Prism AI Workflow repository, as the base of FLW-1 | [08](08-run-hosting-and-human-in-the-loop.md), section 5 |
| Protocol adapters | Agent-to-Agent, AG-UI, declarative conversion | Move after 1.0, with Prism-RAG's adoption of Prism-Agents. *Revised 2026-12-30:* there is no such adoption to move them with: Prism-RAG deleted its own adapters in its change into the context layer (its work package C0.6) and references no Prism-Agents package. Prism-Agents' Agent-to-Agent package is its own preview, work package 7.5 | [04](04-agent-runtime.md), section 10.5 |

| Not in Prism-RAG, and therefore new | Specified in |
|---|---|
| The step journal, replay, and one step per segment | [04](04-agent-runtime.md), section 5 |
| The run-host port as an engine contract, and approvals raised from inside a step | [08](08-run-hosting-and-human-in-the-loop.md) |
| A budget over a tree of runs. Prices and cost are Prism Gateway's, and new there | [04](04-agent-runtime.md), section 6; [05](05-model-gateway.md), section 6 |
| Guardrails | [06](06-tools-and-guardrails.md), section 9 |
| Risk classes; argument validation at call time; tool retry; storing a large result | [06](06-tools-and-guardrails.md) |
| A limit on a whole run's time; ending a run on repeated calls; idempotent start | [04](04-agent-runtime.md) |
| An audit record for each tool call, approval, sandbox execution and retrieval | [09](09-tenancy-security-and-audit.md), section 8.1 |
| Sandbox sessions, isolation levels, a network list, the protocol's version | [10](10-sandbox-and-files.md) |
| Tenants as a concept of the library: settings, quotas, a resolver, a database policy of its own | [09](09-tenancy-security-and-audit.md); [02](02-domain-and-data-design.md), section 7 |
| The store interfaces and the file store | [02](02-domain-and-data-design.md) |
| Handoff and delegation as runs | [04](04-agent-runtime.md), section 10 |

**What every moved part needs.** Each depends on something of Prism-RAG's that Prism-Agents replaces.

| Prism-RAG's | Prism-Agents' |
|---|---|
| `WorkspaceId`, `RunId`, `UserId` | `TenantId`, `RunId`, `RunPrincipal` |
| The static workspace scope | An explicit tenant argument, and the run context |
| `Result<T>` and `Error` | `AgentError` and the exceptions of section 8 |
| The plugin builder and manifests | Registration methods on `PrismAgentsBuilder` |
| Its database contexts and migrations | The store interfaces, and SQL migrations |
| Its settings service and outbox | .NET options, tenant settings, lifecycle handlers |
| Its secret store | `ISecretProvider` |

**Rewrites, with the reason PLT-11 asks for.** The rewrites of a model call's retry and of the model resolver went with the model gateway to Prism Gateway, which records their reasons in its design 08.

| Part | Why it is rewritten and not moved |
|---|---|
| The run service and the built-in host | They are Prism-RAG's durable host, which the suite retires in favour of Prism AI Workflow. Prism-Agents builds no durable host (decision D11) |
| Sandbox selection | It reads Prism-RAG's settings and plugin registry |
| The sandbox executor | Prism-RAG's runs each program as a child process inside its own container. A sandbox for one tenant and one session, at a level that is reported, needs the container provider underneath ([10](10-sandbox-and-files.md), section 9) |
| Persistence | Prism-RAG's is an object-relational mapper over its own model. Prism-Agents' stores are a handful of keyed writes, so they use the PostgreSQL driver directly; ADR-008 records it |

**The spike comes first.** The simplification plan asks for a spike before anything is moved: lift the model gateway into an empty solution and list what it drags with it. This design is that list, made by reading. The spike confirms it by compiling: the gateway's nine core files, the Anthropic provider and the scripted model, in a solution that references only the framework, with the adapters of the table above written as stubs. It passes when `TCK-MODEL` runs green there. *Revised 2026-12-23 (WP-0.8):* the model gateway went to Prism Gateway (decision D14), so the spike of WP-0.8 lifted the five other parts instead, each into an empty project, against Prism-RAG's current code rather than a released 1.0 by the owner's decision, to be re-checked when 1.0 ships (WP-9.5). The verdicts confirm the table above, part by part, with the changes the [extraction record](../implementation/extraction-record.md) lists.

**Parity (PLT-12, PLT-13).** Each extracted part passes the kit that it passed in Prism-RAG, before the kit grows. Prism-RAG then runs its assistants and canvas agents on Prism-Agents through six seams: a definition source over its stored agents, its models obtained from Prism Gateway with its workspace's connections (its change RG-10), its context providers attached in process, its usage read from the gateway's ledger (RG-11), the audit store, and a tenant resolver that reads its workspace. Prism-RAG's own test suites are the proof that nothing changed, with two differences that are meant and that those suites are adjusted for: a call that is repeated ends the run, where Prism-RAG's loop guard answered the fourth call with a message; and approval is decided for each call, where Prism-RAG decided once for all the calls of a turn ([06](06-tools-and-guardrails.md), section 12).

## 12. Licence and distribution

| Requirement | Design |
|---|---|
| NFR-LIC-1 | Source and packages are under the Apache License 2.0. The repository has `LICENSE` and `NOTICE`, and every package declares the licence expression `Apache-2.0` |
| NFR-LIC-2 | A package that a deployment must install depends only on components under licences that permit redistribution under Apache-2.0 terms. `build/licences.json` is the allow-list, and a build step fails on a dependency, direct or transitive, that is not on it. A dependency under another licence may appear only in an optional package whose description says so |
| NFR-LIC-3 | Each release includes `THIRD-PARTY-NOTICES`, generated from the resolved dependency graph |
| NFR-SEC-3 | Packages and images are signed and carry a bill of materials ([09](09-tenancy-security-and-audit.md), section 11) |
| Publishing | Packages go to nuget.org from a tag, by the pipeline. Nothing is published per commit |

The pinned version of every dependency is in the architecture document, section 10, and in `build/Directory.Packages.props`. A version is changed there and nowhere else.
