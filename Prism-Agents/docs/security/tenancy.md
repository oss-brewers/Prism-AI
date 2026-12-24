# Tenants

A tenant is an organisation, a customer or a workspace whose data is kept apart from every other's. Every run, session, file, setting,
quota and audit record belongs to exactly one tenant. This page shows how a host decides the tenant of a call, how tenants are created and
administered, how a tenant's settings and quotas narrow the deployment's, and how a tenant is suspended, exported and deleted.

## Single-tenant or a resolver

A host is one of two kinds, set by `Prism:Agents:Tenancy:Mode`.

**Single-tenant.** Every call belongs to one tenant, created when the host starts. Use it for an application that serves one organisation:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#single-tenant -->
```csharp
services.AddPrismAgents(configuration, o => o.Tenancy.SingleTenant("acme"));
```

Without a name, the tenant is `Prism:Agents:Tenancy:DefaultTenant` (`default`). A single-tenant host's default minimum sandbox isolation is
the shared kernel; a multi-tenant host's is the user-space kernel ([sandbox setup](../operations/sandbox-setup.md)).

**A resolver** (the default mode). The host gives an `ITenantResolver`, which finds the tenant of each call from the caller. The usual one
reads a claim of the authenticated caller, so the tenant is bound to the credential:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#resolver -->
```csharp
services.AddPrismAgents(configuration)
    .UseTenantResolver(TenantResolvers.FromClaim("tenant_id"));
```

A resolver of your own implements one method. Returning null means the caller has no tenant, and the call is refused with
`tenant.unresolved`:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#custom-resolver -->
```csharp
// A resolver of your own: the tenant from the caller's organisation claim, or none, which refuses the call with tenant.unresolved.
public sealed class OrganisationResolver : ITenantResolver
{
    public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct) =>
        ValueTask.FromResult(context.Caller?.FindFirst("org")?.Value is { Length: > 0 } org ? TenantId.Parse(org) : (TenantId?)null);
}
```

`TenantResolvers.FromHeader("X-Tenant-Id")` reads a request header that nothing checks against the caller. It exists for development, and
a host that uses it in any other environment refuses to start.

A tenant identifier is letters, digits, hyphens, underscores and dots, at most 128 characters, compared exactly (`ACME` is not `acme`).
`$system` is reserved for what belongs to no tenant.

## Administering tenants

`ITenantAdministration` is the one interface for tenant administration. Every member takes the caller, asks the host's authorizer for its
permission in the tenant it names, and writes an audit record. The server package exposes it over HTTP (`/tenant/...` for a tenant's own
administrator, `/admin/tenants/...` for an operator; see [the HTTP interface](../operations/http-api.md)), and the command-line tool's
`tenants` commands call it through the host's composition ([the CLI](../operations/cli.md)). The operator console is a user interface over
the same routes ([the operator console](../operations/operator-console.md)).

| Operation | Member | Permission | Audit action |
|---|---|---|---|
| Create a tenant, or return it when it exists | `CreateAsync` | `tenants.manage` | `tenant.create` |
| Read a version of the settings | `ReadSettingsAsync` | `settings.read` | — |
| Write a new version of the settings | `UpdateSettingsAsync` | `settings.write`, and `policy.write` for a change of the approval policy | `settings.change` |
| Replace the approval policy | `UpdateApprovalPolicyAsync` | `policy.write` | `policy.change` |
| Read or set the tenant's quotas | `ReadQuotasAsync`, `UpdateQuotasAsync` | `settings.read`, `settings.write` | `quota.change` |
| Suspend, resume | `SuspendAsync`, `ResumeAsync` | `tenants.manage` | `tenant.suspend`, `tenant.resume` |
| Request or withdraw the deletion | `RequestDeletionAsync`, `WithdrawDeletionAsync` | `tenants.manage` | `tenant.delete` |
| Follow an operation (a deletion, an export, a data deletion) | `GetOperationAsync` | `tenants.manage` | — |
| Export everything the tenant holds | `ExportAsync` | `tenants.export` | `tenant.export` |
| Delete a run, a session, a user's data or memory | `DeleteRunAsync`, `DeleteSessionAsync`, `DeleteUserDataAsync`, `DeleteUserMemoryAsync` | `data.delete` | `data.delete` |
| List every tenant (a read across tenants) | `ListTenantsAsync` | `runs.read_all_tenants`, in the system scope | `runs.read_all_tenants` |

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#create -->
```csharp
var tenants = services.GetRequiredService<ITenantAdministration>();
var acme = TenantId.Parse("acme");
await tenants.CreateAsync(administrator, acme, new NewTenant { DisplayName = "Acme Ltd", CreatedAt = DateTimeOffset.UtcNow }, ct);
```

A run starts only for a tenant that exists and is active. A tenant that is suspended refuses starts with `tenant.suspended`; one being
deleted with `tenant.deleting`; one that does not exist with `tenant.not_found`.

## Settings: a tenant narrows the deployment

The deployment's configuration sets what is allowed. A tenant's settings (`TenantSettings`) can narrow it and never widen it:

| Setting | What a tenant can do |
|---|---|
| `Tools` | Permit fewer tools (`Allowed`), lower the highest risk class (`MaxRisk`), permit hosted-tool kinds among those `Prism:Agents:Tools:HostedTools` permits, register MCP servers on hosts `Prism:Agents:Tools:McpServerHosts` permits |
| `LimitCeiling` | Lower the ceilings of a run's limits (steps, tokens, cost, time, depth, agents) |
| `Sandbox` | Raise the minimum isolation level, lower the limits, allow network destinations among `Prism:Agents:Sandbox:AllowedDestinations` |
| `Approvals` | Require approval for more tools or risk classes, under its own approvers; relax an author's rule only where the deployment allows it |
| `Retention` | Keep runs and sessions for a period within `Prism:Agents:Retention:Minimum` and `Maximum` |
| `CaptureContent`, `AllowUriInput` | Turn on only what the deployment has turned on too |
| `PrismRag` | Connect the tenant's agents to its Prism-RAG workspace ([knowledge](../guides/knowledge-with-prism-rag.md)) |
| `LifecycleDeliveries` | Have each lifecycle event of its runs posted, signed, to a URL of its own |

A write that would widen the deployment is refused with `settings.exceeds_deployment`, naming the setting. If the deployment later lowers a
value, a stored tenant value above it is applied as the deployment's when it is read. Settings are versioned: a write names the version it
read, and a write over a stale version is refused with `settings.version_conflict`. A new version applies to runs that start after it, within
`Prism:Agents:Tenancy:SettingsCacheExpiry` (30 seconds), without a restart; a run in flight keeps the version it started with.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#settings -->
```csharp
// Read the current version, change it, and write it back over that version: a write over a stale version is refused.
var current = await tenants.ReadSettingsAsync(administrator, acme, version: null, ct)
    ?? throw new InvalidOperationException("The tenant has no settings.");
var narrower = current.Settings with
{
    Tools = current.Settings.Tools with { Allowed = ["find_order", "refund_order"] },
    CaptureContent = false,
};
await tenants.UpdateSettingsAsync(administrator, acme, narrower, current.Version, ct);
```

The audit record of a settings change names the fields that changed, never their values. Model credentials, permitted models and token and
cost quotas are Prism Gateway's own tenant settings.

## Quotas

Prism-Agents keeps one quota: the number of a tenant's root runs that are pending or running at once (`QuotaKind.ConcurrentRuns`). Quotas
on tokens and cost are Prism Gateway's, which checks them at each model call.

| Setting | Meaning |
|---|---|
| `Prism:Agents:Quotas:DefaultConcurrentRuns` | The limit of a tenant that has no limit of its own. None by default |
| `Prism:Agents:Quotas:MaxConcurrentRuns` | The ceiling of a tenant's own limit. When it is not set, the ceiling is `DefaultConcurrentRuns`: a tenant may lower the deployment's default, not raise it. When neither is set, there is no ceiling |
| `Prism:Agents:Quotas:WarningFraction` | The share of a limit at which an admission logs a warning and counts `prism.agents.quota.warnings` (0.8) |

A tenant administrator with `settings.write` may set the tenant's own limit up to the ceiling. A limit above it is refused with
`settings.exceeds_deployment`, naming the ceiling and its setting; nothing is written, and the attempt is recorded in the tenant's audit
trail as `quota.change` with the outcome `denied`. A limit stored before the ceiling was lowered is applied as the ceiling.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#quota -->
```csharp
try
{
    await tenants.UpdateQuotasAsync(administrator, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 20)], ct);
}
catch (AgentException e) when (e.Error.Code == AgentErrorCodes.SettingsExceedsDeployment)
{
    // Above Prism:Agents:Quotas:MaxConcurrentRuns (or DefaultConcurrentRuns when no ceiling is set): nothing was written,
    // and the attempt is in the tenant's audit trail as quota.change with the outcome denied.
    Console.WriteLine(e.Error.Message);
}
```

A deployment that wants tenants to have limits above its default sets `MaxConcurrentRuns`. This changed in 1.0: before it, a tenant's own
limit replaced the default without a ceiling, so a deployment that gave tenants higher limits must now set the ceiling ([changes in 1.0 that need your action](../operations/release-notes-actions.md)).
A start beyond the limit is refused with `quota.exceeded`, which a client may retry later, and counted in `prism.agents.quota.refusals`.
The counter is kept in the run store with the run's admission, so it holds when many instances start runs at once; if it cannot be written,
the start is refused.

## Suspension, deletion and export

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Tenancy.cs#lifecycle -->
```csharp
await tenants.SuspendAsync(operatorCaller, acme, "Unpaid invoice", ct);
await tenants.ResumeAsync(operatorCaller, acme, ct);

// A deletion waits for Prism:Agents:Tenancy:DeletionGrace, and can be withdrawn until then.
var deletion = await tenants.RequestDeletionAsync(operatorCaller, acme, ct);
var operation = await tenants.GetOperationAsync(operatorCaller, acme, deletion, ct);
Console.WriteLine($"{operation?.State}, not before {operation?.NotBefore:u}, deadline {operation?.Deadline:u}");
await tenants.WithdrawDeletionAsync(operatorCaller, acme, ct);

// One zip archive of everything the tenant holds.
await using var archive = File.Create("acme-export.zip");
await tenants.ExportAsync(operatorCaller, acme, archive, ct);
```

- **Suspending** refuses new runs with `tenant.suspended` and suspends every run of the tenant that has not ended, at its next step.
  Resuming lifts the suspension and resumes those runs.
- **Deleting** stops new runs at once. After `Prism:Agents:Tenancy:DeletionGrace` (7 days) a host process deletes every run, session, file,
  setting and quota of the tenant, what the run host holds, and what each registered `IUserDataEraser` holds; it must be done within
  `DeletionDeadline` (30 days), and `prism-agents-tenant-deletions` reports degraded on any instance that finds one overdue. The deletion is
  an operation that survives restarts. The tenant's audit records stay for their own retention. Until the grace period has passed, the
  deletion can be withdrawn. A host process does the deletions when it runs the retention service (`Prism:Agents:Retention:Interval`), with
  a management connection ([retention and deletion](retention-and-deletion.md)).
- **Exporting** writes one zip archive of the tenant's data, decrypted, with its audit chain as an export that verifies by itself
  ([the format](retention-and-deletion.md#the-tenant-export)).

From the command line, with the host's composition (`--host`) and the operator's name (`--operator`, which the host's authorizer decides on
and the audit trail records):

```text
prism-agents tenants create  --tenant acme --display-name "Acme Ltd" --host ./MyHost.dll --operator ops-alice
prism-agents tenants suspend --tenant acme --reason "Unpaid invoice" --host ./MyHost.dll --operator ops-alice
prism-agents tenants delete  --tenant acme --host ./MyHost.dll --operator ops-alice
prism-agents tenants export  --tenant acme --output acme.zip --host ./MyHost.dll --operator ops-alice
```
