
*Revised 2026-12-23 (WP-3.7):* `ISecretProvider` is Prism Gateway's interface, and its default is Prism Gateway's provider over .NET configuration, registered by `AddPrismGateway`; its suite is Prism Gateway's `SecretProviderConformance`, which Prism-Agents runs through its secret cache. *(WP-6.1):* the contract cases of `TCK-SANDBOX` are self-tested on `FakeSandboxProvider` of the testing package, which runs no code; the cases that need a real runtime come with the container provider.
*Revised 2026-12-24 (decision D14):* models are not an extension point of Prism-Agents. A model is obtained from Prism Gateway's `IModelGateway`; a model provider is a package of Prism Gateway, proven by Prism Gateway's suites, and `TCK-MODEL` is gone from this catalogue (sections 3, 5, 6 and 8).
# 03 — Extension Points and Conformance

Everything that Prism-Agents reaches outside its own logic is reached through an interface: a store, a run host, a sandbox, a source of context, and for models Prism Gateway. Each interface has implementations in separate packages, and each of the four main ones has a conformance suite that every implementation must pass, whoever wrote it. This document is the catalogue. It satisfies section 7.16 of the requirements (EXT-1, EXT-2, EXT-5, EXT-7).

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. Goals

| # | Goal | Requirement |
|---|---|---|
| 1 | Replace any provider, store, run host, guardrail, context strategy, sandbox provider or exporter without changing the core | EXT-1 |
| 2 | Keep the core free of every provider SDK, database driver, web framework, Prism-RAG package and Prism AI Workflow package | EXT-2 |
| 3 | Use the framework's abstraction wherever it has one | PLT-2 |
| 4 | Prove that two implementations of an interface behave alike, with shared tests | EXT-7 |
| 5 | Find a missing capability when an agent is built, not during a run | MDL-4, SBX-11 |

## 2. The model in one page

Prism-Agents is a library, so it has no plugin host. An adapter is a package. A host application references the package and registers it on the builder, in its own composition root.

```csharp
builder.Services.AddPrismGateway(builder.Configuration)     // models: Prism Gateway's engine
    .AddAnthropic();                                        // and one of its provider packages
builder.Services.AddPrismAgents(builder.Configuration)      // core: engine, in-process host, in-memory stores
    .AddPostgreSqlStores()                                  // a store package
    .UsePrismWorkflowHost(…)                                // a run host package
    .AddContainerSandbox()                                  // a sandbox provider package
    .AddAgent("support", agent => …);
```

| Term | Meaning |
|---|---|
| Extension point | An interface that the core depends on. It is in `Prism.Agents.Abstractions`, or it is the framework's own |
| Adapter | A package that implements one. It references the abstractions and its own dependency, and nothing else of Prism-Agents |
| Composition root | The host's start-up code. It is the only place that names an adapter package |
| Conformance suite | An abstract test suite for an extension point. An adapter's test project derives it and supplies a fixture |

Prism-RAG's plugin model — manifests, a loader, dynamically loaded assemblies — is the platform's own and is not extracted. A Prism-RAG plugin registers a Prism-Agents adapter the way any host does.

## 3. The catalogue

| Extension point | Interface | Whose | Shipped implementations | Suite |
|---|---|---|---|---|
| Models | `IModelGateway`, which yields an `IChatClient`; `IModelCatalogue`, which describes a model | Prism Gateway; the client is the framework's | Prism Gateway, with its Anthropic, OpenAI and Ollama providers; its scripted model for tests | Prism Gateway's `TCK-MODEL-CHAT` and `TCK-GATEWAY-TENANCY` |
| Stores | `IRunStore`, `IStepJournal`, `ISessionStore`, `ITenantStore`, `IAuditStore`, `IFileStore`, `IManagementReader`. *Revised 2026-12-23 (WP-1.3): `IUsageStore` is gone; the usage ledger is Prism Gateway's (decision D14)* | Prism-Agents | In memory; PostgreSQL | `TCK-STORE`, `TCK-TENANCY` |
| History store | `ChatHistoryProvider` | Agent Framework | `StoredChatHistoryProvider`, over `ISessionStore` | with `TCK-STORE` |
| Run host | `IRunHost` | Prism-Agents | In process; Prism AI Workflow | `TCK-RUNHOST`, `TCK-TENANCY` |
| Sandbox provider | `ISandboxProvider` | Prism-Agents | Container; remote | `TCK-SANDBOX`; `TCK-EXECUTOR` for an executor |
| Guardrail | `IInputGuardrail`, `IToolCallGuardrail`, `IOutputGuardrail` | Prism-Agents | Pattern; input size | — |
| Context strategy | `IChatReducer` | `Microsoft.Extensions.AI` | Drop oldest; summarise; automatic; none | The integrity check runs on every strategy ([07](07-context-memory-and-knowledge.md), section 3) |
| Context source | `AIContextProvider` | Agent Framework | Prism-RAG retrieval; Prism-RAG memory | — |
| Tool | `AIFunction`; `IToolProvider` for a package of tools | `Microsoft.Extensions.AI`; Prism-Agents | The built-in tools; MCP servers | `TCK-TOOL` |
| Hook | `IRunHook`, `IModelCallHook`, `IToolCallHook` | Prism-Agents | — | — |
| Telemetry exporter | Any OpenTelemetry exporter subscribed to `Prism.Agents` | OpenTelemetry | None in the core | — |
| Usage and lifecycle | `IUsageSink`, `IRunLifecycleHandler` | Prism-Agents | A webhook handler, in the server package | — |
| Outbound guard | `IGuardedHttpClientFactory` | Prism-Agents | The guard of [06](06-tools-and-guardrails.md), section 8 | `TCK-GUARD` |

**What the host supplies.** These are interfaces that only the host can implement, because they speak of its users, its secrets and its data placement.

| Interface | Answers | Default |
|---|---|---|
| `ITenantResolver` | Whose is this call? | None: a host chooses single-tenant or supplies one |
| `IPermissionAuthorizer` | May this caller do this? | Grants nothing |
| `ISecretProvider` | What is the value behind this reference? | Reads .NET configuration |
| `IKeyProvider` | Which key encrypts this tenant's content? | None: content is not encrypted |
| `IRedactor` | What must not be stored or exported? | A pattern redactor, with no patterns. *Revised 2026-12-23 (WP-3.9):* none until the pattern redactor extracted by WP-0.8 arrives: nothing is redacted, and the host says so at start. `UseRedactor` and `UseKeyProvider` register the host's (design 09, section 9) |
| `IUserTokenProvider` | A token for this user and this audience | None |
| `ITenantConnectionResolver` | Which database holds this tenant? | One for all |
| `IAgentDefinitionSource` | A definition that was not registered at start-up | None |
| `IToolSelector` | Which tools for this step? | The agent's tools, unchanged |
| `IApprovalPolicyOverrides` | A tenant's tightening of an approval rule | From tenant settings; from Prism AI Workflow's gate policies under that host |
| `ITokenCounter` | How many tokens is this? | An approximate counter |
| `IUserDataEraser` | Erase what you hold for this user, or for this tenant | One per memory provider |

## 4. Rules for every extension point

| Rule | Detail |
|---|---|
| Where the interface lives | In `Prism.Agents.Abstractions`, which references the framework's abstraction packages and the .NET hosting abstractions, and nothing else |
| The tenant is explicit | A member that touches tenant-owned data takes a `TenantId`. No implementation of these interfaces reads a tenant from an ambient place. Prism AI Workflow's own store interfaces are not among them: they take no tenant, so their PostgreSQL implementation reads one from a scope that the host package sets ([02](02-domain-and-data-design.md), section 5) |
| Asynchronous and cancellable | Every member that performs I/O returns a task and takes a cancellation token as its last parameter, with no default value (PLT-7) |
| Errors | An adapter throws the port exceptions of [01](01-solution-structure-and-conventions.md), section 8, and says by the exception's type whether a retry can succeed. It never lets a driver's or an SDK's exception escape |
| No retry inside | An adapter does not retry on its own. The component that calls it owns the retry, so that a failure is retried at one level (STA-15) |
| A descriptor | Each adapter describes itself: an id, what it supports, whether it is durable. The core decides from the descriptor, never from the adapter's type name |
| Thread safety | An adapter is a singleton and is called from many runs at once |
| Health | An adapter that reaches a service contributes a health check ([11](11-observability-hosting-and-operations.md), section 7) |
| Replacement | A registration made later replaces an earlier one for the single-valued points: stores, the run host, the host's interfaces. The many-valued points — sandbox providers, guardrails, hooks, sinks — accumulate. Model providers are registered on Prism Gateway's builder, where they accumulate too |

## 5. Capability declarations

An adapter says what it can do, and the core adapts or refuses when an agent is built.

| Declaration | Values | Used to |
|---|---|---|
| Prism Gateway's `ModelCapabilities`, in the `ModelDescriptor` that `IModelCatalogue` returns for a model and a tenant | Streaming, tools, parallel tool calls, structured output, image input, file input, reasoning, prompt caching; and the context window | Refuse an agent that needs what its model lacks ([05](05-model-gateway.md), section 3). A tool that the provider runs itself is asked of `IHostedToolSupport`, which a host registers, until the descriptor declares it ([05](05-model-gateway.md), section 10) |
| `SandboxCapabilities`, per provider | File input and output, sessions, a network allow-list, streamed files, host tool calls | Refuse a request that needs a control the provider lacks ([10](10-sandbox-and-files.md), section 8.3) |
| `SandboxIsolation`, per sandbox | Shared kernel, user-space kernel, virtual machine | Refuse a sandbox below the minimum ([10](10-sandbox-and-files.md), section 2) |
| `RunHostCapabilities` | An approval queue, approver rules, tenant approval policy, operator suspend, erase | Tell the server package which routes to map, and a host application what it gets ([08](08-run-hosting-and-human-in-the-loop.md), section 1) |
| `Durable`, per store and per run host | True or false | Refuse a durable run host over a store that is not durable |

A declaration must be true. The conformance suites test each declared capability, and a suite does not let an adapter skip a test for something it declares.

## 6. Conformance suites

Each suite is an abstract xUnit class in the package `PrismAI.Agents.Conformance`, published as a test package (EXT-7). An adapter's test project derives one class per extension point and supplies a fixture:

```csharp
public sealed class PostgreSqlRunStoreConformance(PostgreSqlFixture fixture)
    : RunStoreConformanceTests<PostgreSqlFixture>(fixture), IClassFixture<PostgreSqlFixture>;
```

| Suite | For | What it proves, in outline | Specified in |
|---|---|---|---|
| Prism Gateway's `TCK-MODEL-CHAT` and `TCK-GATEWAY-TENANCY` | A model provider; the gateway's tenancy | Text, streaming, tools, structured output, usage, cancellation, error mapping, every declared capability true; no tenant reaches another's connections, settings or ledger. They are Prism Gateway's suites: a provider package passes them there, and Prism-Agents runs them against the gateway it builds on | [05](05-model-gateway.md), section 11 |
| `TCK-STORE` | Each store interface | Round trips; idempotent creation; the step commit's condition; journal replay; the audit chain; file streaming and checksums; paging; deletion | Below |
| `TCK-TENANCY` | Every store, every durable run host | No read or write crosses a tenant, with real, guessed and forged identifiers | [09](09-tenancy-security-and-audit.md), section 4 |
| `TCK-RUNHOST` | `IRunHost` | Idempotent start; stepping; events; parking and answers; cancel and suspend; lifecycle delivery; and for a durable host, resumption on a second instance. *Revised 2026-12-23 (WP-1.8):* built as `RunHostConformanceTests<TFixture>` over `IRunHostFixture`, with `ScriptedRunStepper`; lifecycle delivery joins with WP-4.3 | [08](08-run-hosting-and-human-in-the-loop.md), section 8 |
| `TCK-SANDBOX` | `ISandboxProvider` | Execution and limits; isolation level and its minimum; sessions; network; the escape set | [10](10-sandbox-and-files.md), section 16 |
| `TCK-EXECUTOR` | A remote executor | The remote sandbox protocol, versions 1.0 and 1.1 | [10](10-sandbox-and-files.md), section 16 |
| `TCK-GUARD` | The outbound guard | The suite's shared vectors | [06](06-tools-and-guardrails.md), section 8 |
| `TCK-TOOL` | `IToolProvider` | Valid schemas; a wrong call is answered, not thrown; outbound calls use the guarded client; no credential in a result | [06](06-tools-and-guardrails.md), section 12 |

**What `TCK-STORE` proves.**

| Interface | Cases, in outline |
|---|---|
| `IRunStore` | A second create with the same run id, or the same idempotency key, returns the first run. The same key with another request is refused. The concurrent-run quota holds under contention. Lists are paged stably and filtered by session, status, agent and time. A projection only moves forward |
| `IStepJournal` | A response is readable as soon as it is recorded. A result that is recorded is returned on every later read. A step commit is applied once: a repeat reports `AlreadyCommitted`, and a commit for a step behind `next_step` reports `Superseded` and writes nothing. A committed step's messages, usage and counters are all present or all absent |
| `ISessionStore` | Messages are returned in order. Deleting a session removes its messages, runs, journals, context items and files |
| `IAuditStore` | Sequences are gap-free per tenant. Two tenants' chains are independent. Verification passes on an untouched chain and reports the right sequence for a changed, a removed and an inserted record. The store refuses update and delete |
| `IFileStore` | A file larger than the process's memory budget is written and read as a stream. The checksum is verified on read, and a corrupted chunk is reported. The size limits hold |
| `ITenantStore` | Settings are versioned and a stale write is refused. The quota on concurrent runs holds under contention (a case of the `IRunStore` suite). *Revised 2026-12-23 (WP-1.3): the quota counters of tokens and cost are Prism Gateway's* |

| Convention | Detail |
|---|---|
| Shape | `public abstract class <Point>ConformanceTests<TFixture>`. The fixture makes the adapter and its dependency, and cleans up. *Revised 2026-12-23 (WP-1.3):* the store suites share one fixture, `IStoreFixture`, whose one method `CreateStoresAsync` returns a `StoreSet` of the adapter's six stores over one state, since the journal's commit reads the run store's `next_step`. The cases of a tampered audit chain and a corrupted file need access past the interfaces, and are each adapter's own tests |
| Real dependencies | A suite runs against the real thing: PostgreSQL in a container, a container engine, a scripted HTTP fake of a service's wire format. A fixture that cannot start its dependency fails; it does not skip |
| Capability-aware | A case that needs a capability is skipped, with the reason, for an adapter that does not declare it. An adapter cannot skip a case for a capability it declares |
| Self-tested | Each suite is run against the in-memory or fake implementation of its extension point, in the suite's own test project |
| Versioned | A suite has the version of the contracts it tests. An adapter's package states the version it passes |
| Carried over | `TCK-SANDBOX` and `TCK-TOOL` start from the kits that the extracted code passes in Prism-RAG (PLT-12); the model kit went to Prism Gateway with the model gateway, as `TCK-MODEL-CHAT`. `TCK-RUNHOST` is new, as its port is; it borrows cases from Prism-RAG's workflow-host kit where they apply |

A release is ready only when every shipped adapter passes its suites on every supported platform (release criteria 2 to 6 of the requirements).

## 7. Versioning the contracts

| Rule (EXT-5) | Detail |
|---|---|
| Semantic versioning | The public API changes incompatibly only in a major release |
| Adding to an interface | A member is added as a default interface member, or as a new interface that extends the old one. An adapter written against the older contract keeps compiling and keeps working |
| A baseline | The public API of every package is recorded in a baseline file in the repository. A change to it that nobody declared fails the build |
| Preview surface | A type or a package that depends on a preview of the framework is marked experimental, and a consumer must opt in to use it (PLT-4) |
| Deprecation | A deprecated member is marked obsolete with what to use instead, and keeps working for at least twelve months |

## 8. Worked examples

**A model provider.** It is a package of Prism Gateway, not of Prism-Agents (decision D14). It implements Prism Gateway's `IModelProvider`, registers on the gateway's builder with `AddModelProvider<T>()`, and passes Prism Gateway's `TCK-MODEL-CHAT` over a scripted fake of the vendor's wire format ([05](05-model-gateway.md), section 9; `samples/ThirdPartyProvider`). An agent then uses its models without a line of Prism-Agents code: the step journal, the budget, the deadline and the fallback models apply above the client that Prism Gateway returns, and retry, usage, cost and telemetry inside it.

**A store for another database.** A package implements the store interfaces of [02](02-domain-and-data-design.md), section 3 over its database, with the same keys and the same step-commit condition. Where the database has no row-level security it must enforce the tenant by another means in the database, such as a trigger that refuses a row of another tenant. Its test project derives every `TCK-STORE` class and `TCK-TENANCY`; the isolation suite passes or the package does not ship.

**A sandbox provider.** A package implements `ISandboxProvider` over its runtime. It declares its capabilities, and it establishes the isolation level from the runtime that actually runs a sandbox. It is bound by [10](10-sandbox-and-files.md), sections 1 to 6: no network by default, nothing of the host inside, one tenant and one session per sandbox. Its test project derives `SandboxConformanceTests` and runs the escape set.
