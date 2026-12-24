# Extension points

Prism-Agents is built so that any provider, store, run host, guardrail, sandbox provider or exporter can be replaced without changing the
core. This page lists each extension point with its interface, how to register an implementation, and the conformance kit that proves an
implementation behaves like the shipped ones. It ends with worked examples. Every interface is in `PrismAI.Agents.Abstractions`.

## The extension points

| Extension point | Interface | Shipped implementations | Register with | Conformance kit |
|---|---|---|---|---|
| Stores | `IRunStore`, `IStepJournal`, `ISessionStore`, `ITenantStore`, `IAuditStore`, `IFileStore`, `IContextItemStore`, `ITenantDataStore`, `IManagementReader` | In memory; PostgreSQL | Replace the registrations (`services.Replace`), as `AddPostgreSqlStores` does | `TCK-STORE`, `TCK-TENANCY` |
| Run host | `IRunHost` | In process; Prism AI Workflow | Replace the registration, as `UsePrismWorkflowHost` does | `TCK-RUNHOST` |
| Sandbox provider | `ISandboxProvider` | Container; remote | `services.AddSingleton<ISandboxProvider, ...>()`; several may be registered | `TCK-SANDBOX` and its escape set |
| Sandbox executor | The remote sandbox protocol | The executor service | Deploy it; the remote provider calls it | `TCK-EXECUTOR` |
| Tools | `AIFunction`; `IToolProvider` for a package of tools | Host functions; the built-in tools; MCP servers | `AddTool` or `AddTools(provider)` on an agent | `TCK-TOOL` |
| Outbound guard | `IGuardedHttpClientFactory` | The guard | Replace the registration | `TCK-GUARD` |
| Guardrails | `IInputGuardrail`, `IToolCallGuardrail`, `IOutputGuardrail` | Patterns; input size | `AddGuardrail` on the runtime (every agent) or on an agent | — |
| Hooks | `IRunHook`, `IModelCallHook`, `IToolCallHook` | — | `AddHook` on the runtime or on an agent | — |
| Lifecycle events | `IRunLifecycleHandler` | Signed deliveries to a tenant's URL (`AddPrismAgentsLifecycleDeliveries`, server package) | `services.AddSingleton<IRunLifecycleHandler, ...>()`; they accumulate | — |
| Health | `IComponentHealthCheck` | The stores', the run host's, the sandbox's, MCP's | `services.AddSingleton<IComponentHealthCheck, ...>()` | — |
| Context strategy | `IChatReducer` (Microsoft.Extensions.AI) | Drop oldest; summarise; automatic; none | On an agent ([context and memory](../guides/context-and-memory.md)) | The history's integrity is checked after every strategy |
| Context source | `AIContextProvider` (Agent Framework) | Prism-RAG retrieval and memory | On an agent; `AddMemoryProvider` for long-term memory | — |
| Telemetry exporter | Any OpenTelemetry exporter subscribed to `Prism.Agents` | — | Your OpenTelemetry set-up ([telemetry](../operations/telemetry.md)) | — |

Model providers are Prism Gateway's extension point: a provider registered with Prism Gateway is used by every agent with no change
([models](../guides/models.md)), and Prism Gateway has its own conformance kit for them.

## What the host supplies

These interfaces speak of the host's users, secrets and data, so only the host can implement them.

| Interface | Answers | Default | Register with |
|---|---|---|---|
| `ITenantResolver` | Whose is this call? | None: single-tenant or a resolver | `UseTenantResolver` ([tenancy](../security/tenancy.md)) |
| `IPermissionAuthorizer` | May this caller do this? | Grants nothing | `services.AddSingleton<IPermissionAuthorizer, ...>()` ([the security model](../security/README.md#permissions)) |
| `ISecretProvider` (Prism Gateway's) | The value behind a reference | .NET configuration | Prism Gateway ([secrets](../security/secrets-and-content-protection.md#secrets)) |
| `IKeyProvider` | Which key encrypts this tenant's content? | None: not encrypted | `UseKeyProvider` |
| `IRedactor` | What must not be stored or emitted? | None | `UseRedactor` |
| `IUserTokenProvider` | A token for this user and this audience, such as Prism-RAG's | None | `services.AddSingleton<IUserTokenProvider, ...>()` ([knowledge](../guides/knowledge-with-prism-rag.md)) |
| `ITenantConnectionResolver` | Which database holds this tenant? | From `Prism:Agents:Stores:PostgreSql` | Register before `AddPostgreSqlStores` ([the database](../operations/database.md)) |
| `IAgentDefinitionSource` | A definition that was not registered at start-up | None | `AddAgentDefinitionSource` ([defining agents](../guides/defining-agents.md)) |
| `IToolSelector` | Which tools for this step? | The agent's tools, unchanged | `services.AddSingleton<IToolSelector, ...>()` |
| `IApprovalPolicyOverrides` | A tenant's tightening of an approval rule | From tenant settings; from Prism AI Workflow's gate policies under that host | Replace the registration |
| `IUserDataEraser` | Erase what you hold for this user, or this tenant | One per memory provider | `AddUserDataEraser` |

## Rules every implementation follows

| Rule | What it means |
|---|---|
| The tenant is explicit | A member that touches tenant-owned data takes a `TenantId`. Never read a tenant from an ambient place |
| Asynchronous and cancellable | Every member that does I/O returns a task and takes a cancellation token as its last parameter |
| Errors | Throw the runtime's port exceptions and say by their type whether a retry can succeed; never let a driver's or an SDK's exception escape |
| No retry inside | Do not retry on your own: the caller owns the retry, so a failure is retried at one level |
| A descriptor | Describe yourself: an id, what you support, whether you are durable. The runtime decides from the descriptor |
| Capabilities must be true | A capability you declare is tested by the kit; a case cannot be skipped for a capability you declare |
| Thread safety | An implementation is a singleton called from many runs at once |
| Health | An implementation that reaches a service adds an `IComponentHealthCheck` |
| Replacement | A later registration replaces an earlier one for the single-valued points (stores, the run host, the host's interfaces). Sandbox providers, guardrails, hooks, lifecycle handlers and health checks accumulate |

Prove your implementation with its kit before you ship it: [the conformance kits](conformance.md).

## Worked examples

### Lifecycle handlers

A lifecycle handler is told of each lifecycle event of every run, for notifications, billing or a dashboard of your own. A handler that fails
does not fail the run: the run host retries it, and `DeliveryId` lets the receiver drop a repeat.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ExtensionPoints.cs#lifecycle-handler -->
```csharp
// Told of each lifecycle event of every run: started, suspended, resumed, completed, failed, cancelled, approval requested and decided.
// A handler that fails does not fail the run; the run host retries it, and DeliveryId lets the receiver drop a repeat.
public sealed class RunNotifier(ILogger<RunNotifier> logger) : IRunLifecycleHandler
{
    public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        if (lifecycleEvent.Kind is RunLifecycleKind.Failed or RunLifecycleKind.ApprovalRequested)
        {
            logger.LogInformation("Run {Run} of {Tenant}: {Kind} (delivery {Delivery})", lifecycleEvent.Run, lifecycleEvent.Tenant, lifecycleEvent.Kind, lifecycleEvent.DeliveryId);
        }

        return ValueTask.CompletedTask;
    }
}
```

### Health checks

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ExtensionPoints.cs#health-check -->
```csharp
// A component's check, added to the host's health checks by AddPrismAgentsHealthChecks with a time limit. Required checks are tagged
// "ready"; optional ones "optional", and are never worse than degraded.
public sealed class CrmHealthCheck(HttpClient crm) : IComponentHealthCheck
{
    public string Name => "my-crm";

    public bool Required => false;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var response = await crm.GetAsync(new Uri("health", UriKind.Relative), cancellationToken);
        return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded("The CRM does not answer.");
    }
}
```

### A guardrail

A guardrail checks an input, a tool call or an output and allows it or blocks it. One registered on the runtime applies to every agent; one
registered on an agent applies to that agent. A guardrail that throws or does not answer in time blocks. See
[guardrails and hooks](../guides/guardrails-and-hooks.md) for the stages and verdicts.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ExtensionPoints.cs#guardrail -->
```csharp
// An input guardrail: blocks a request that carries what looks like a card number, before the model sees it.
public sealed class CardNumberGuardrail : IInputGuardrail
{
    public string Id => "no-card-numbers";

    public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) =>
        ValueTask.FromResult(System.Text.RegularExpressions.Regex.IsMatch(context.Text, @"\b(?:\d[ -]?){13,19}\b")
            ? new GuardrailVerdict.Block("The request holds what looks like a card number.")
            : GuardrailVerdict.Allowed);
}
```

### Erasing a user's data

If your application keeps data of its own about a user, register an eraser so that a deletion of the user's data, of the user's memory or of
the whole tenant reaches it too ([retention and deletion](../security/retention-and-deletion.md#deleting-on-request)).

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ExtensionPoints.cs#eraser -->
```csharp
// What your own store keeps of a user, erased when the user's data or memory is deleted, or the tenant is.
public sealed class ProfileEraser(IProfileStore profiles) : IUserDataEraser
{
    public ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct) => profiles.DeleteAsync(tenant.Value, user.Value, ct);

    public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct) => profiles.DeleteTenantAsync(tenant.Value, ct);
}

public interface IProfileStore
{
    public ValueTask DeleteAsync(string tenant, string user, CancellationToken ct);

    public ValueTask DeleteTenantAsync(string tenant, CancellationToken ct);
}
```

### Registering them

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ExtensionPoints.cs#register -->
```csharp
services.AddSingleton<IRunLifecycleHandler, RunNotifier>();
services.AddHttpClient<CrmHealthCheck>(c => c.BaseAddress = new Uri("https://crm.example/"));
services.AddSingleton<IComponentHealthCheck>(sp => sp.GetRequiredService<CrmHealthCheck>());
services.AddPrismAgents()
    .AddGuardrail(new CardNumberGuardrail())
    .AddUserDataEraser(new ProfileEraser(profiles));
```
