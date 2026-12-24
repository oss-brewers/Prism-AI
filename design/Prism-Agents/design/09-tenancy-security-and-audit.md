
*Revised 2026-12-23 (WP-3.7):* the interface, the reference and the value are Prism Gateway's own (`Prism.Gateway.Hosting.ISecretProvider`, `SecretReference`, `SecretValue`), whose tenant is a string compared exactly; `SecretProviderExtensions.GetAsync` takes a `TenantId`. The default provider is Prism Gateway's over configuration (`Prism:Gateway:Secrets` and `Prism:Gateway:Secrets:Tenants:<tenant>`), which `AddPrismGateway` registers, so a host registers one provider for both; Prism-Agents has no provider of its own. `SecretValue` is not disposable, and a string cannot be cleared: what bounds a value's life in a process is the core's secret cache and `MaxAge`. The masker is Prism Gateway's `SecretMasker`, which every `Reveal` feeds; putting it in front of every log provider and span exporter is WP-8.1's.

*Revised 2026-12-23 (WP-3.3):* `TenantSettings` holds, for now, `LimitCeiling`, `Tools`, `CaptureContent` and `Sandbox`; the other members join with the work packages that read them (model settings stay Prism Gateway's, GWY-5). The deployment's side of the tool policy is `Prism:Agents:Tools` (`Allowed`, `MaxRisk`), and `ToolPolicy.MaxRisk`'s default, `Destructive`, sets no limit of the tenant's own, so it is never wider. Instead of a change notification, each process reads the tenant's record on every admission and caches the effective settings of one version, which never changes, for `Prism:Agents:Tenancy:SettingsCacheExpiry` (30 seconds): a change is seen by the next run at once. A change is audited as `settings.change` after the store's write; one transaction for both waits for the PostgreSQL stores (WP-3.8).
# 09 — Tenancy, Security and Audit

Prism-Agents is multi-tenant by design (decision D5): every piece of data it keeps belongs to one tenant, and a run always knows whose it is. This document specifies the tenancy model, a tenant's settings and quotas, the layers that keep tenants apart, authorisation, secrets, the audit trail, and the threat model. It satisfies sections 7.10, 7.11, 8.4 and 9 of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. The tenancy model

| Requirement | Design |
|---|---|
| TEN-1: everything belongs to exactly one tenant | The table below |
| TEN-2: the tenant comes from a resolver that the host supplies | `ITenantResolver`. A run for which it returns nothing is refused with `tenant.unresolved` |
| TEN-2: a single-tenant host needs no tenancy code | `AddPrismAgents(o => o.Tenancy.SingleTenant())` registers a resolver that always answers `default`, and creates that tenant |

```csharp
namespace Prism.Agents.Tenancy;

public readonly record struct TenantId(string Value);              // at most 128 characters; letters, digits, hyphen, underscore, dot

public interface ITenantResolver
{
    ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct);
}
public sealed record TenantResolutionContext(ClaimsPrincipal? Caller, IServiceProvider Services);
```

| Built-in resolver | Resolves from |
|---|---|
| `SingleTenant()` | Nothing: always `default` |
| `FromClaim("tenant_id")` | The authenticated caller's claim. This is the suite contract: the tenant is bound to the principal |
| `From(delegate)` | The host's own rule |

A resolver that reads a request header which is not checked against the caller is accepted in the development environment only. `FromHeader` throws at start-up anywhere else.

*Revised 2026-12-23 (WP-3.3):* `TenantResolutionContext` also carries the request's `Headers` (filled from `RunRequest.Headers`), which only `FromHeader` reads; the start-up check refuses that resolver outside the development environment with a `ConfigurationError` on `Prism:Agents:Tenancy`. A call that resolves no tenant is audited as `tenant.unresolved` in the chain of the reserved tenant `TenantId.System` (`$system`, section 8.2), which `TenantId.Parse` refuses, so no resolver can answer it.

| What belongs to a tenant | Where the tenant is carried |
|---|---|
| Run, step, tool call, context item | `tenant_id` on every row of `prism_agents` ([02](02-domain-and-data-design.md), section 4) |
| Session, message | As above |
| Checkpoint, event, request, approval | The run host's records. Under Prism AI Workflow each carries the instance's tenant ([08](08-run-hosting-and-human-in-the-loop.md), section 3.10) |
| Memory item | The memory provider's scope, which the run gives it ([07](07-context-memory-and-knowledge.md), section 5) |
| File | `tenant_id` on the file and on each chunk |
| Usage record, audit record | `tenant_id`; an audit record is also in its tenant's own chain |
| Sandbox | Created for one tenant and one session, and never given to another ([10](10-sandbox-and-files.md), section 3) |

In the Prism AI suite a tenant is a Prism-RAG workspace, and the tenant id is the workspace id.

## 2. Settings and policy

Each tenant has its own settings, layered over the deployment's defaults (TEN-5).

```csharp
public sealed record TenantSettings
{
    public ModelPolicy Models { get; init; } = new();              // permitted connections and models; the tenant's own connections and credentials
    public ToolPolicy Tools { get; init; } = new();                // permitted tools and MCP servers; the highest permitted risk class; hosted tools
    public IReadOnlyDictionary<string, McpServerRegistration> McpServers { get; init; } = new Dictionary<string, McpServerRegistration>();
    public GuardrailPolicy Guardrails { get; init; } = new();      // deployment guardrails added to this tenant's agents
    public ApprovalOverrides Approvals { get; init; } = new();     // tighter approval rules, per agent and tool
    public RunLimits? LimitCeiling { get; init; }
    public RetentionSettings Retention { get; init; } = new();
    public bool CaptureContent { get; init; }                      // content in telemetry
    public SandboxPolicy Sandbox { get; init; } = new();           // minimum isolation level; named network destinations
    public PrismRagConnection? PrismRag { get; init; }
}
```

**A tenant setting cannot permit what the deployment forbids.** Each field has a rule that can only narrow.

| Kind of field | Effective value |
|---|---|
| An allow-list: models, tools, MCP servers, outbound hosts, network destinations of a sandbox | The intersection of the deployment's and the tenant's |
| A limit or a ceiling | The lower of the two |
| A switch that widens: content capture, hosted tools, approval on expiry | On only when both are on |
| A level: the minimum isolation of a sandbox | The higher of the two |
| A period: retention | The tenant's, within the bounds the deployment sets |
| A list that adds checks: guardrails | The union. A tenant can add a guardrail and cannot remove one |
| Approval rules | A tenant can tighten any rule. It can relax one only where neither the deployment nor the agent's author locked it ([08](08-run-hosting-and-human-in-the-loop.md), section 4.5; HIL-10) |

*Revised 2026-12-24 (STATUS.md, section 4):* `TenantSettings.AllowUriInput` (input parts by reference, design 04, section 9.2) is a switch that widens: on only when `Prism:Agents:Files:AllowUriInput` is on too, refused on write and clamped on read otherwise.

| Aspect | Design |
|---|---|
| Checked twice | A write that would widen a field is refused with `settings.exceeds_deployment`, naming the field. The rule is applied again on every read, because the deployment's configuration can change after a tenant's settings were written |
| Versions | Every change is a new row of `tenant_settings`. A run records the version it started under, so what a run was allowed to do can be reconstructed later |
| Taking effect (TEN-13) | A change applies to runs that start after it, without a restart. Each process caches a tenant's effective settings; a change sends a notification that evicts the entry, and the entry also expires after 30 seconds in case a notification is missed |
| Credentials | Settings hold references to secrets, never secrets (section 7) |
| Who may change them | A caller with `settings.write` for the tenant. Every change is an audit record that names the fields that changed, not their values |
| Approval overrides under Prism AI Workflow | A tenant's approval overrides are Prism AI Workflow gate policies, written through its node-configuration interface, so that an operator finds them where the workflow's own are ([08](08-run-hosting-and-human-in-the-loop.md), section 4.5). `ApprovalOverrides` in these settings serves the in-process host |

*Revised 2026-12-24 (notes of WP-2.6, WP-2.7 and WP-2.9; STATUS.md, section 4):* as built, a tenant's own MCP servers are `TenantSettings.Tools.McpServers` (`TenantMcpServer`: name, Streamable HTTP address, header secret references, default risk, allowed tools, pin; no stdio), inside `ToolPolicy` rather than beside it, so that the settings stay equal by value; the deployment's list is `Prism:Agents:Tools:McpServerHosts` (none by default), and a server at a host it does not list is refused on write (`settings.exceeds_deployment`) and left out on read. The hosts of `http_fetch` are `TenantSettings.Tools.HttpFetchHosts`: the deployment's list is the hosts the tool was added with, and the tool reaches a host only where both lists hold it, read from the settings version the run started under; a tenant's list cannot be checked on write, since the deployment's is the tool's. `TenantSettings.LifecycleDeliveries` is where the tenant's lifecycle events are delivered ([11](11-observability-hosting-and-operations.md), section 9).

## 3. Quotas

Each tenant has quotas: concurrent runs, and tokens and cost per period (TEN-6).

| Quota | Counted | Checked |
|---|---|---|
| Concurrent runs | Root runs that are pending or running. A parked run holds nothing and is not counted. A child run counts with its root | When a run is created, in the transaction that creates it |
| Tokens per day or month | `quota_usage`, increased in each step commit by the step's reported usage | When a run is created, and by the budget before each model call |
| Cost per day or month | As tokens, from the estimated cost. A call to a model without a price adds nothing, and such a tenant should have a token quota | As tokens |

| Aspect | Design |
|---|---|
| Atomic admission | The creating transaction takes a transaction-level advisory lock on the tenant, counts, and inserts. Two instances cannot both take the last slot. The lock is per tenant, so one tenant's starts never wait for another's |
| The refusal | `RunRefusedException` with the code `quota.exceeded`. It names the quota, the limit and the use, and says when to retry: at once for a concurrency quota, at the start of the next period otherwise |
| During a run | The budget refuses a model call when the tenant's period quota is used up. The run ends failed with `quota.exhausted`. A run that resumes after a park is not admitted again. A tenant can therefore be over its concurrency quota by as many runs as resume while it is at its limit, and while it is over, every new start is refused. The quota bounds admission, not resumption |
| Other tenants (NFR-SCL-3) | Unaffected: counters, locks and rows are the tenant's own. Where rate limiting is on, each tenant has its own bucket on each connection ([05](05-model-gateway.md), section 2) |
| A warning | At 80% of a period quota, once per period, a warning is written to the log with the tenant, the quota and the use, and `prism.agents.quota.warnings` is incremented. An operator alerts on the metric |
| Defaults | `Prism:Agents:Quotas:Default*`. A tenant's own row in `tenant_quotas` replaces a default |
| Prism AI Workflow | Has limits per process and per workflow, and none per tenant (FLW-8). Nothing is needed from it: the quota is applied before the instance is started |

*Revised 2026-12-23 (WP-3.4):* as built, the quota on concurrent runs is a counter, not a count under an advisory lock. On PostgreSQL, `prism_agents.create_run` takes a root run's slot with one conditional statement on `quota_usage` (`INSERT … ON CONFLICT … DO UPDATE SET used = used + 1 WHERE used < limit`), whose row lock serialises that tenant's admissions alone; a refused start looks again for a run that a concurrent start with the same identifier or key created. The trigger `runs_concurrent_count` moves the counter in the transaction of every change of a root run's status and of its deletion: a run that parks, is suspended, ends or is deleted releases its slot, and one that resumes takes it again without a check. The counter is kept for every tenant, with a limit or without, so that a limit set later finds it right. `QuotaReconciler` (`PostgreSqlStores.Quotas`; `ReconcileAsync`, `ReconcileAllAsync`) recounts it from the run records under the counter's row lock, for a counter that something outside the stores moved; a run lost in flight holds its slot until the start-up sweep of `host.lost` ends it (WP-3.6). In memory the count is taken under the store's lock. The limit is the tenant's own, else `Prism:Agents:Quotas:DefaultConcurrentRuns`; the warning is at `Prism:Agents:Quotas:WarningFraction` (0.8) of a limit on concurrent runs, once on the way up, on the meter `Prism.Agents`. For the quotas on tokens and cost, admission reads Prism Gateway's `IQuotaStore` where the host registers one and refuses a tenant already at a limit with `quota.exceeded` and the time its period starts again (midnight UTC, or the first of the month); it sees the tenant's own limits as that store gives them, not the gateway's deployment defaults, and a store that cannot be read leaves the decision to the gateway's own check at the first model call.

*Revised 2026-12-24 (WP-9.4, finding R-3; the owner's decision of 2026-12-24):* a tenant's own limit on concurrent runs is held to the deployment's ceiling, `Prism:Agents:Quotas:MaxConcurrentRuns`, else `DefaultConcurrentRuns`, by the narrowing rule of section 2: a tenant's setting can never exceed the deployment's. A tenant administrator keeps `settings.write` for changes within the ceiling. `UpdateQuotasAsync` refuses a limit above it with `settings.exceeds_deployment`, naming the ceiling and its setting, writes nothing, and appends a `quota.change` record with the outcome `denied` and the requested limit and ceiling to the tenant's chain. A limit stored above the ceiling (written before the ceiling was lowered, or by a path around the administration) is applied as the ceiling on admission. With neither a default nor a ceiling there is no ceiling. The options' check refuses a negative ceiling and a default above it. Prism-Agents keeps one quota kind; the quotas on tokens and cost are Prism Gateway's, under its own rules.

## 4. Layers of isolation

![Six layers of tenant isolation: the resolver, store interfaces that require a tenant, per-tenant resources in the process, the database session setting, row-level security, and database roles; with the isolation suite that attacks every layer](images/tenant-isolation-layers.svg)

*Figure 1. A request passes every layer. A defect in one is caught by the next.*

| # | Layer | Mechanism | Requirement |
|---|---|---|---|
| 1 | Resolution | No tenant, no run (section 1) | TEN-2 |
| 2 | Store interfaces | Every operation takes the tenant as a required argument. Only `IManagementReader` reads across tenants, and it needs a `ManagementScope` that the authorisation service alone can make | TEN-3, TEN-14 |
| 3 | Process | The table below | TEN-7 |
| 4 | Database session | The PostgreSQL stores name the tenant in every transaction, with a setting that is local to that transaction | TEN-4 |
| 5 | Row-level security | A policy on every tenant-owned table, the run host's tables included. A query without a tenant returns no rows | TEN-4 |
| 6 | Database roles | The runtime role owns nothing, cannot bypass a policy, and cannot change the schema | STO-6 |

Layers 4 to 6 are specified in [02](02-domain-and-data-design.md), section 7.

**What is never shared between tenants (TEN-7).**

| Resource | Keyed by | Lifetime |
|---|---|---|
| A provider client that holds a credential | Tenant, connection, model, credential version | Until its credential's maximum age |
| An MCP connection | Tenant, server, registration version, credential version | Five minutes idle, and never beyond the credential's maximum age |
| A Prism-RAG client | Tenant | As a provider client |
| A cache entry: settings, model descriptions, tool lists, gate policies | Tenant first, always. The cache type takes a `TenantId` in every member, so an entry cannot be read without one | Its own expiry |
| A sandbox | Tenant and session | The session's idle limit |

**The isolation suite (TEN-11).** `TCK-TENANCY` is part of the conformance suite of every store adapter and every durable run host (EXT-7). It creates two tenants with data of the same shape, and then, acting as the first:

| It attempts | It expects |
|---|---|
| To read, list, update and delete every kind of record of the second tenant, through every store interface, with the second tenant's real identifiers | Not found, or an empty page |
| The same with identifiers that are guessed, sequential or forged | The same |
| A store call in a transaction that names no tenant, and one that names the other tenant, where the adapter lets a test reach that far | No rows; a refused write |
| Raw SQL under the runtime role, against every table of both schemas | No row of the second tenant |
| Control of the second tenant's runs through the run host: read, answer, cancel, suspend, erase | Not found |
| To read the second tenant's files, checkpoints and audit records | Not found |

No response may contain data of the second tenant. The suite also asserts that every table with a `tenant_id` column has its four policies, so a new table cannot be added without them.

*Revised 2026-12-23 (WP-3.5):* `TCK-TENANCY` is built in two halves, in `Prism.Agents.Conformance.Isolation`. The store half, `StoreTenancyConformanceTests<TFixture>`, is the first two rows and the files and audit records of the last: it seeds two tenants through the stores (`TwoTenantSeed`) and calls every member of every store interface with the second tenant's identifiers, real, guessed and forged; the in-memory stores pass it as the PostgreSQL ones do. The database half, `TenancyConformance`, is the third and fourth rows against a schema: under the runtime role, with the first tenant's setting, with none, and with the scope `management`, on every table of the schema, and the catalogue's guards on each. The run host's rows are WP-4.12's, on `prism_workflow`. `IsolationLayerReport` names, for each layer above, the test classes that prove it.

*Revised 2026-12-24 (WP-4.12):* the database half takes the schema's rules with it (`TenancySchema`: whether the tenant leads every key, whether every row has a tenant, the scope across tenants and whether it writes) and leaves identity columns out of the rows it copies. On `prism_workflow` (`PrismWorkflowTenancyConformance`) it runs under Prism AI Workflow's application role and settings, with the system scope as the scope across tenants, which writes; the run host's rows of the table above (control of the second tenant's runs through the run host) are `TCK-RUNHOST`'s tenancy group.

*Revised 2026-12-24 (WP-9.4, finding R-25):* layer 6 now has three roles. Reads across tenants connect as `prism_agents_management`, the only role (besides the owner) for which the database honours the scope; the runtime role's setting of the scope is ignored, so a compromised runtime or injected SQL reads only the tenant its session names. [02](02-domain-and-data-design.md), section 7, has the role model and the policy.

## 5. A tenant's life

```csharp
public interface ITenantAdministration
{
    ValueTask<TenantRecord> CreateAsync(ClaimsPrincipal caller, TenantId tenant, NewTenant values, CancellationToken ct);
    ValueTask SuspendAsync(ClaimsPrincipal caller, TenantId tenant, string reason, CancellationToken ct);
    ValueTask ResumeAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);
    ValueTask<OperationId> DeleteAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct);
    ValueTask<OperationId> ExportAsync(ClaimsPrincipal caller, TenantId tenant, Stream destination, CancellationToken ct);
    ValueTask<OperationId> DeleteUserMemoryAsync(ClaimsPrincipal caller, TenantId tenant, string userId, CancellationToken ct);
    ValueTask<TenantSettingsVersion> UpdateSettingsAsync(ClaimsPrincipal caller, TenantId tenant, TenantSettings settings, int expectedVersion, CancellationToken ct);
    ValueTask UpdateQuotasAsync(ClaimsPrincipal caller, TenantId tenant, TenantQuotas quotas, CancellationToken ct);
}
```

| Operation (TEN-8) | Behaviour |
|---|---|
| Create | Adds the tenant with the deployment's default settings and quotas |
| Suspend | New runs are refused with `tenant.suspended`. Every run of the tenant that is not terminal is suspended through the run host, which takes effect at the run's next step. A run that starts a step while its tenant is suspended returns `Suspend` itself, so a run that an approval wakes during the suspension stops too |
| Resume | Lifts the refusal and resumes the suspended runs |
| Delete | Removes all of the tenant's data from every store, within `Prism:Agents:Tenancy:DeletionDeadline`, which is the period the operator sets, by an operation that survives a restart ([02](02-domain-and-data-design.md), section 10). The tenant's audit records are kept for their own retention period |
| Export (TEN-9) | One archive in a documented format: a manifest, a file of newline-delimited JSON per table, and the files |

| Other requirements | |
|---|---|
| TEN-10 | Every span, log record and audit record carries the tenant id. Metrics carry it only when the operator turns that on, because a metric per tenant multiplies the number of series ([11](11-observability-hosting-and-operations.md), section 3) |
| TEN-12 | A host can place a tenant's data in a database of its own, through `ITenantConnectionResolver` ([02](02-domain-and-data-design.md), section 7) |
| TEN-14 | An operation that spans tenants, such as listing the runs of all tenants, exists only on `IManagementReader`. It needs a permission of its own, and each use is an audit record in the system chain. The framework's own background services, which are the start sweep, the projection sweep, retention and the reaper, find their work across tenants in the system scope ([02](02-domain-and-data-design.md), section 7). No caller can reach that scope, and it returns nothing to anyone: each service does its work tenant by tenant, in that tenant's own scope, and a process writes one audit record when it starts such a service. A command of the command-line tool that reads across tenants, such as `runs versions`, is a use of the management scope by the operator who ran it, and is audited as one |

*Revised 2026-12-24 (WP-3.10):* `ITenantAdministration` has the life-cycle members: `SuspendAsync`, `ResumeAsync`, `RequestDeletionAsync` (an operation, as `DeleteAsync` above), `WithdrawDeletionAsync`, `GetOperationAsync`, `ExportAsync`, `DeleteRunAsync`, `DeleteSessionAsync`, `DeleteUserDataAsync`, `DeleteUserMemoryAsync` (taking a `UserId`), `ReadQuotasAsync`, `UpdateQuotasAsync` (a list of `QuotaLimit`) and `ListTenantsAsync`. A requested deletion marks the tenant `Deleting`, which starts and resumes no run, and records an operation whose `NotBefore` is the end of the grace period and `Deadline` the deadline; once due, the retention service's pass does it in parts recorded in the operation's progress (runs cancelled, the run host's `EraseTenantAsync`, every `IUserDataEraser`, Prism Gateway's ledger and settings, the files, the keys through `ITenantKeyEraser`, and last the rows, which mark the tenant `Deleted`), so that a restart goes on from the part not done; an open deletion past its deadline is overdue (`OperationRecord.IsOverdue`) and logged as an error on every pass. The record of a deleted tenant stays, without name or settings, with its operations and its audit chain. An export is a zip: `manifest.json`, a file of newline-delimited JSON per kind of record, the files under `files/`, and `audit.ndjson` in the format of WP-3.8's record. New codes `tenant.not_found` and `tenant.deleting` (design 01, section 8).

## 6. Identity and authorisation

**Who a run acts for (SEC-6).** A run always carries its tenant, and the end user's identity where there is one. `RunRequest.User` is a `RunPrincipal`: an identifier, a display name and the claims the host chooses to pass. Every tool receives it in its `ToolContext`, so that a tool can authorise the call against its own system. The model never sees it.

**Who may do what (SEC-10).** The host authenticates its callers. Prism-Agents authorises: each operation below needs a named permission, checked through an interface that the host implements.

```csharp
namespace Prism.Agents.Security;

public interface IPermissionAuthorizer
{
    ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct);
}
```

| Permission | Needed to |
|---|---|
| `runs.start` | Start a run through the server package. A host that calls `IAgentRunner` itself decides who may start a run |
| `runs.read` | Read a run's record and its events |
| `runs.read_content` | Read the content of a run: its output, messages, tool arguments and results, files, a reconstructed step |
| `runs.cancel`, `runs.answer`, `runs.suspend` | Cancel a run; answer a question a run asked; suspend and resume a run |
| `approvals.decide` | Decide an approval |
| `sessions.continue_any` | Continue a session that belongs to another user of the tenant |
| `settings.read`, `settings.write` | Read and change a tenant's settings and quotas |
| `policy.write` | Change approval overrides and guardrail policy |
| `data.delete` | Delete a run, a session or a user's memory |
| `tenants.manage`, `tenants.export` | Create, suspend, resume and delete a tenant; export one |
| `audit.read`, `audit.export`, `audit.verify` | Read, export and verify audit records |
| `runs.read_all_tenants` | Use `IManagementReader` |

| Rule | Detail |
|---|---|
| Without a grant the operation is refused | The default authorizer grants nothing. A host that registers none can run agents and can use none of the operations above |
| A refusal is recorded | `PermissionDeniedException`, code `auth.forbidden`, and an audit record `authorization.refused` with the caller, the permission and the target (SEC-7) |
| Not found before forbidden | A caller that asks for a run of another tenant is told that it does not exist, whatever its permissions |
| Development | `AuthorizeAllForDevelopment()` grants everything. It throws at start-up outside the development environment |
| Starting a run | Is the host's own code calling `IAgentRunner`. The host decides who may start a run before it calls. The server package checks `runs.start` for a caller over HTTP ([11](11-observability-hosting-and-operations.md), section 9) |

The services that a caller can reach — `IRunReader`, `IRunControl`, `ITenantAdministration` and `IAuditReader` — take the `ClaimsPrincipal` and check the permission themselves. `IAgentRunner`, `RunHandle` and `IRunHost` are not among them: the first two are the host's own code, acting for a caller it has already judged, and the third is a port that these services call ([04](04-agent-runtime.md), sections 4 and 11). A host cannot forget the check, because there is no overload without the caller.

*Revised 2026-12-23 (WP-1.13):* `IPermissionAuthorizer`, `ResourceRef` (`Run`, `Session`) and `Permissions` (every permission of the table, and `audit.verify`) are built, with the internal `AuthorizationGate` that `IRunReader` and `IRunControl` call: an authorizer that throws refuses, and a refusal is audited as `authorization.refused` with the permission in its details; when that record cannot be written the refusal stands and says so. The default authorizer, `DenyAllAuthorizer`, grants nothing. `AuthorizeAllForDevelopment()`, the matrix, `ITenantAdministration` behind the gate and the session rule are WP-3.6's.

*Revised 2026-12-24 (WP-3.6):* every member of `IRunReader`, `IRunControl`, `ITenantAdministration` and `IAuditReader` demands one permission through the gate, as the committed [authorisation matrix](../implementation/records/wp-3.6-authorization-matrix.md) lists them; `AuthorizationMatrixTests` reads it, and a public member with no row fails. `ITenantAdministration` takes the tenant it acts on and asks the authorizer in that tenant; `data.delete` names the run, the session or the user (`ResourceRef("user", …)`) after the run is found, so a run of another tenant is not found first. The gate gives the authorizer ten seconds and refuses after them, whether or not it heeds its cancellation. A read across tenants is `IRunReader.ListAcrossTenantsAsync` and `ITenantAdministration.ListTenantsAsync`: they ask for `runs.read_all_tenants` in the reserved tenant `$system`, so that no grant within a tenant reaches it, audit each use as `runs.read_all_tenants` in the system chain, and only then issue a `ManagementScope` and read through `IManagementReader`, with content stripped. The scope is made through `ManagementScopeIssuer`, which the core's internal `ManagementAccess` derives; it also opens the scope of the framework's background services (the start sweep, retention, tenant deletion), audited once per process with the actor kind `system`. `AuthorizeAllForDevelopment()` registers an authorizer that grants everything, and the start stops with a `ConfigurationError` on `IPermissionAuthorizer` outside the development environment. The start-up sweep that ends with `host.lost` the runs a stopped process left in flight runs for a named in-process instance only (`Prism:Agents:RunHost:InProcess:HostInstance`).

*Revised 2026-12-24 (WP-8.4):* the gate is public as `IPermissionGate` (`Prism.Agents.Security`; `IsGrantedAsync`, `DemandAsync`), registered by the engine over the same authorizer, time limit and audit of a refusal, for an adapter that serves callers itself: the server package demands `runs.start` through it, which no service of the library has an operation for. A host does not implement it.

*Revised 2026-12-24 (WP-9.4, R-22):* the members of `IAuditReader` that take a tenant refuse the reserved tenant `$system` with an argument error before any permission is asked, so that an authorizer that grants by role and ignores the tenant cannot hand the system chain to a tenant's administrator. An operator reads, exports and verifies that chain through `ReadSystemAsync`, `ExportSystemAsync` and `VerifySystemAsync`, which ask for `audit.read`, `audit.export` and `audit.verify` in the system scope and which a host maps to an operator's interface alone.

## 7. Secrets

Credentials come from the host's secret provider (SEC-4).

```csharp
public interface ISecretProvider
{
    ValueTask<SecretValue> GetAsync(SecretReference reference, TenantId? tenant, CancellationToken ct);
}

public sealed class SecretValue                                // does not print its value
{
    public string Reveal();
    public string? Version { get; }
    public override string ToString() => "***";
}
```

| Rule | Design |
|---|---|
| What is a secret | Model credentials, MCP headers, a tenant's Prism-RAG key, tool credentials, the token of a sandbox executor, a webhook's signing key |
| Where one is written down | Nowhere in Prism-Agents. Configuration and tenant settings hold a `SecretReference`; the value is fetched when it is needed |
| How long a value is kept | No longer than `Prism:Agents:Secrets:MaxAge`, five minutes by default. A rotated credential takes effect without a restart (SEC-12) |
| A tool's credential | A tool asks its `ToolContext` for a credential by kind. It is never an argument, so the model cannot see or choose it, and the tool's result is masked of it |
| Where a value never appears | The model's context, logs, traces, checkpoints, the journal, events, exports. Every value that `Reveal` has returned in a process is registered with a masker that sits in front of every log provider and span exporter. A test captures all output of a run and searches it for the fixture secrets |
| The default provider | Reads references from .NET configuration, which covers environment variables, mounted files and a key-vault configuration provider. A host with a vault registers its own |
| Prism-RAG as host | Registers an adapter over its own secret store |

## 8. The audit trail

![The audit chain: each record of a tenant carries the hash of the previous record of that tenant, content is referred to by hash, and verification reports the first broken link](images/audit-chain.svg)

*Figure 2. The audit chain.*

### 8.1 What is recorded (SEC-7)

| Action | Written by | Target |
|---|---|---|
| `tool.call` | The tool pipeline, with the call's result | The tool. Details: call id, risk class, outcome, attempt, hashes of the arguments and the result |
| `tool.denied` | Screening | The tool, with the code of the refusal |
| `approval.requested`, `approval.decision`, `approval.decision_refused`, `approval.escalated` | The run host (*`approval.escalated` added 2026-12-24 by WP-4.8*) | The approval. Details: the tool, the decider, the outcome |
| `guardrail.verdict` | The guardrail runner | The guardrail, with the stage and the verdict |
| `sandbox.execution` | The sandbox provider | The sandbox ([10](10-sandbox-and-files.md), section 13) |
| `knowledge.retrieve` | The Prism-RAG connection | The datasets ([07](07-context-memory-and-knowledge.md), section 6.9) |
| `outbound.blocked` | The outbound guard | The destination's host |
| `settings.change`, `policy.change`, `policy.unavailable`, `quota.change` | Tenant administration; `policy.unavailable` by the approval policy when a tenant's policy cannot be read (*added 2026-12-24 by WP-4.9*) | The tenant, with the names of the changed fields; the tool, for `policy.unavailable` |
| `tenant.create`, `tenant.suspend`, `tenant.resume`, `tenant.delete`, `tenant.export` | Tenant administration | The tenant |
| `data.delete` | The deletion operations | The run, the session or the user |
| `run.cancel`, `run.suspend`, `run.resume` | The run host | The run |
| `audit.export`, `audit.verify`, `runs.read_all_tenants` | The readers | The range, or the query |
| `run.reconstruct` | The run reader, for each step it reconstructs (*added 2026-12-24 by WP-8.3*; [11](11-observability-hosting-and-operations.md), section 6) | The run, with the step |
| `authorization.refused` | Every authorisation check | The operation that was refused |
| Prism AI Workflow's control and approval actions | `SuiteAuditStore`, the adapter for Prism AI Workflow's audit interface | The instance or the approval |

Each record has the tenant, the actor, the action, the target, the outcome, the time in UTC and the run identifier. This is the record shape of the suite contract, which adds the trace identifier and the hash.

### 8.2 The record and the chain (SEC-13, SEC-14)

```csharp
public sealed record AuditRecord
{
    public required TenantId Tenant { get; init; }
    public required long Sequence { get; init; }                // gap-free per tenant
    public required string Id { get; init; }
    public required DateTimeOffset At { get; init; }            // UTC, to the microsecond
    public required AuditActor Actor { get; init; }             // kind: user, agent, service or system; and an id
    public required string Action { get; init; }
    public required AuditTarget Target { get; init; }           // kind and id
    public required string Outcome { get; init; }               // success, failure or denied
    public RunId? Run { get; init; }
    public string? TraceId { get; init; }
    public required IReadOnlyDictionary<string, string> Details { get; init; }   // identifiers, counts and hashes
    public required string PreviousHash { get; init; }
    public required string Hash { get; init; }
}
```

| Aspect | Design |
|---|---|
| No content (SEC-13) | A record holds identifiers and outcomes. Message text, tool arguments and tool results are referred to by their SHA-256, the same hash that the journal stores beside the content. Deleting content therefore leaves the record intact, and the record still proves which content it was |
| The chain | One per tenant. A record's hash covers the previous record of the same tenant. Operations that belong to no tenant are in a chain of their own, under the reserved tenant `$system` |
| The hash | Lower-case hexadecimal SHA-256 of the UTF-8 of these fields joined by the character U+001F, in this order: previous hash, tenant, sequence, time as UTC ticks, actor kind, actor id, action, target kind, target id, outcome, run id, trace id, details. Details are JSON with their keys sorted by ordinal comparison. The first record's previous hash is the empty string, or the anchor's hash after a purge |
| Published | The rule is in the operator's guide, so that an export can be verified without the framework |
| Appending | One transaction: lock the tenant's row in `audit_heads`, compute the hash from the head, insert the record, move the head. The lock is the tenant's, so tenants never wait for one another |
| With what it records | A tool call's audit record is written in the transaction that records the call's result. A management change is written in the transaction that makes the change. Neither can exist without the other |
| When it cannot be written | The operation it belongs to fails. A tool result is not recorded without its audit record: the write is retried, and if it still fails the step fails as a host failure and is replayed |
| Tamper resistance | The runtime role can insert and read audit records, and cannot update or delete them. A trigger refuses an update or a delete from every role but the owner, which only the purge commands of the command-line tool use. A changed record breaks its own hash; a missing one breaks the next |
| Verification | `IAuditStore.VerifyAsync` walks a tenant's chain from its anchor, recomputes every hash and reports the first sequence at which a hash or a sequence number is wrong |
| Retention | Audit records have a retention period of their own. A purge drops whole months, under the owner role, and writes each tenant's anchor: the sequence and the hash of the last record removed. Verification starts from the anchor, so a purge does not look like tampering |

This is Prism-RAG's hash-chained log, extracted, with three changes. The chain is per tenant where Prism-RAG's is one chain per database; SEC-14 asks for that, and it lets a tenant's records be exported and verified alone. The hash also covers the run and the trace, which the suite's record shape adds. And a purge leaves an anchor: without one, verifying Prism-RAG's chain reports a break as soon as the oldest month is dropped.

### 8.3 Reading and exporting (SEC-15)

```csharp
public interface IAuditReader
{
    IAsyncEnumerable<AuditRecord> ReadAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct);
    ValueTask ExportAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, Stream destination, CancellationToken ct);
    ValueTask<AuditVerification> VerifyAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct);
}
```

An export is newline-delimited JSON: one record per line, oldest first, every field of section 8.2 under a documented name. Its first line is the anchor for the range, which is the previous hash of the first record. An export of any range therefore verifies by itself. Export, verification and reading across tenants are themselves audited.

*Revised 2026-12-24 (WP-3.8):* the reader, the export and the purge are built. Each action of section 8.1 is written through `IAuditWriter`, the port of the component that performs it; `tool.denied` is written before the response that holds it is recorded, and run control by `RunControl`, which knows the caller. An export ends with a line that counts its records and seals every byte before it with a SHA-256; it is not signed with a key. A purge (`prism_agents.purge_audit`) removes, for each tenant, every record up to the last one older than the first day of the cutoff's month, writes that record's sequence and hash as the anchor, and the tool then drops the months left empty. The rule and the export's format are published in [WP-3.8's record](../implementation/records/wp-3.8-audit-export-format.md) until the operator's guide exists. The record keeps the shape WP-3.2 built: the actor and target as flat fields, `PrevHash`, and the outcomes `succeeded`, `failed` and `denied`.

### 8.4 One trail for the suite

The suite architecture gives a deployment one audit trail, held by Prism-Agents. Prism AI Workflow writes into it through its own audit interface: `SuiteAuditStore` implements `Prism.Workflows.Core.IAuditStore`, finds the tenant of each entry from its instance, and appends a record. Prism-RAG writes its platform events through `IAuditStore`. `SuiteAuditStore` never throws to Prism AI Workflow: a record that cannot be written is queued and retried, because Prism AI Workflow writes its audit entry between storing a decision and waking the run ([08](08-run-hosting-and-human-in-the-loop.md), section 5, finding N7).

## 9. Redaction and encryption

```csharp
public interface IRedactor
{
    string Redact(string text, RedactionContext context);
}
public sealed record RedactionContext(RedactionPurpose Purpose, TenantId? Tenant);
public enum RedactionPurpose { Persistence, Telemetry, Logging, ModelCall }

public interface IKeyProvider
{
    ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct);        // for writing
    ValueTask<DataKey> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct); // for reading
}
```

| Requirement | Design |
|---|---|
| SEC-8: a redaction step before content is persisted or exported as telemetry | A registered `IRedactor` runs with the purpose `Persistence` before content is written to any store, and with `Telemetry` before content is put on a span or a log record. The pattern redactor extracted from Prism-RAG ships in the core, off until it is given patterns. [02](02-domain-and-data-design.md), section 9 states the one case that needs care: the arguments of a call that has not yet executed |
| NFR-SEC-4: encryption before storage | On when the host registers an `IKeyProvider`. Message content, tool arguments and results, context items, run output, session state and files are encrypted with AES-256-GCM under a data key per tenant, bound to the row they belong to. Keys can differ per tenant and rotate without downtime ([02](02-domain-and-data-design.md), section 9) |
| Model-bound redaction | The purpose `ModelCall` is used only by the gateway's optional redaction decorator. It is off by default: masking what a model is sent changes what an agent can do |

*Revised 2026-12-23 (WP-3.9):* `IRedactor`, `RedactionContext`, `RedactionPurpose`, `IKeyProvider` and `DataKey` are in `Prism.Agents.Security`, and `GetKeyAsync` returns null for a key the provider no longer holds. Prism Gateway's `IRedactor` has the purposes `ModelCall` and `Telemetry` only, so Prism-Agents has its own and registers, with `UseRedactor`, an adapter behind the gateway's (`GatewayRedactor`), unless the host gave the gateway a redactor of its own. The places each purpose is used are `RedactionPoints`: `Persistence` in every store through `ContentProtector` (design 02, section 9), refusing the write with `redaction.failed` when the redactor fails; `Telemetry` and `Logging` before content is put on a span or a log record (WP-8.1), withholding the content when it fails; `ModelCall` before a tool's result enters a model's history where an agent masks results (WP-2.4), and in the gateway. With no redactor nothing is redacted, and the host says so at start. A key provider is registered with `UseKeyProvider`; `DevelopmentKeyProvider` derives each tenant's key of each version from one master key with HKDF and is refused in production. Start-up refuses a redactor with no key provider under a durable run host, naming `Prism:Agents:Redaction:AllowLossyResume`. The pattern redactor extracted from Prism-RAG waits for WP-0.8. New codes: `redaction.failed`, `content.key_unavailable`, `content.corrupt` (design 01, section 8).

## 10. Failing closed

When a check cannot be evaluated, because of an error or a timeout, the operation is denied (SEC-9).

| Check | When it cannot be evaluated |
|---|---|
| The tenant resolver | The run is refused: `tenant.unresolved` |
| Tenant settings or status cannot be read | The run is refused: `tenant.unavailable`. A run in flight ends its step as a host failure and is retried |
| The permission authorizer | The operation is refused: `auth.forbidden` |
| A hook, the tool policy, a guardrail | The call or the run is denied ([06](06-tools-and-guardrails.md), section 3) |
| The approval rules, or a tenant's overrides of them | The call is denied, with `policy.unavailable`. The model is told, and may ask again in a later step |
| An approval that expires | It is rejected. Approval on expiry is never a default (HIL-5) |
| The sandbox's isolation level cannot be established | The code does not run ([10](10-sandbox-and-files.md), section 2) |
| The outbound guard cannot resolve a name | The connection is refused |
| The quota counters cannot be read | The run is refused, and the error says that a retry can succeed |

An optional component is the opposite case. A telemetry exporter, a usage sink or a lifecycle handler that fails does not fail a run (NFR-REL-2): none of them decides whether something is allowed.

## 11. Transport and supply chain

| Requirement | Design |
|---|---|
| NFR-SEC-1 | Every connection the framework opens uses TLS by default: to a model provider, an MCP server, Prism-RAG, a sandbox executor and PostgreSQL. A plain-text connection needs an explicit setting on that connection, and the start-up log names each one |
| NFR-SEC-3 | Packages and images are signed in the release pipeline, and each ships with a software bill of materials. A known vulnerability of high or critical severity in a dependency fails the release |
| NFR-SEC-5 | The repository has a `SECURITY.md` with a private channel for reports |
| NFR-LIC | [01](01-solution-structure-and-conventions.md), section 12 |

*Revised 2026-12-24 (WP-9.4, findings R-15 and R-16):* the TLS rule now holds on every PostgreSQL path. `PostgreSqlStores.Create` validates its settings as a host's start-up does, and the owner's entry points (`MigrationRunner.MigrateAsync` and `PendingAsync`, `PostgreSqlAuditMaintenance.PurgeAsync`, `PostgreSqlAgentVersionReport.ListAsync`) refuse a connection that does not ask for verified TLS unless their `allowInsecureTransport` argument is true; the command-line tool's `migrate`, `audit purge`, `agents list` and `runs versions` take `--allow-insecure-transport` for it. The PostgreSQL package reports each connection that `AllowInsecureTransport` lets go without TLS (SSL mode `Disable`, `Allow` or `Prefer`: the application role's, each tenant's database, and the management role's), without credentials, to the host's start-up check, which names each in its log. The executor and each MCP server have plain-http opt-ins of their own (design 06, sections 7 and 8; design 10).

## 12. Threat model

| # | Threat | Mitigations |
|---|---|---|
| T1 | A tenant reads another tenant's data through a crafted or guessed identifier | The six layers of section 4; not found for a foreign identifier; the isolation suite |
| T2 | Text that a model reads, in a document, a tool result or an MCP description, steers it to misuse a tool | Content is delimited as data and never placed in the instructions. An agent has only the tools it was given. Risk classes, approval for what cannot be undone, tool-call guardrails. Tools receive credentials by kind and never see another tenant's. The outbound guard limits where data can be sent |
| T3 | Model-written code attacks the host or another tenant | The sandbox is the only place such code runs. Minimum isolation level by policy, reported by the runtime. No network, no credentials, no host files. One tenant and one session per sandbox ([10](10-sandbox-and-files.md)) |
| T4 | Server-side request forgery through a tool argument, an MCP registration or a tenant's endpoint | The outbound guard: private and metadata addresses refused, the checked address is the one used, every redirect checked ([06](06-tools-and-guardrails.md), section 8) |
| T5 | A malicious or compromised MCP server changes what its tools say or do | The pin on a server's tool list. Annotations can only raise a risk class. Results are data. Stdio servers are the operator's alone |
| T6 | A credential leaks through the model's context, a log or a checkpoint | Section 7. Checkpoints hold a cursor and no content |
| T7 | Someone approves their own request, or approves what is not theirs to approve | Named assignees, separation from the requester, quorum, a tenant check at the boundary ([08](08-run-hosting-and-human-in-the-loop.md), section 4.3). A rule with no approver does not build |
| T8 | A restart, or an attacker who can cause one, makes a destructive call happen twice | The journal: a recorded result is never executed again. The call id is stable, so a tool can refuse a repeat (STA-4, STA-14) |
| T9 | A runaway or adversarial run exhausts money or capacity | Finite limits on every run, a budget over the whole tree, the repeated-call limit, tenant quotas, per-tenant locks and buckets |
| T10 | The audit history is altered or trimmed | An append-only table, a restricted role, a hash chain per tenant, verification, export to storage the operator controls |
| T11 | Content leaks into telemetry | Capture is off unless the deployment and the tenant both turn it on. Redaction runs before export. A test inspects what is exported |
| T12 | A checkpoint or a cursor is tampered with, to skip a check or repeat a step | The journal is the authority for progress. A cursor ahead of it is refused, and a payload's checksum is verified ([08](08-run-hosting-and-human-in-the-loop.md), section 3.4) |
| T13 | A tenant's settings widen its own rights | Settings can only narrow. A write that would widen is refused, and the rule is applied again on read (section 2) |
| T14 | A dependency or a release is compromised | Locked versions, a vulnerability gate, signed packages and images with a bill of materials, a sandbox image pinned by digest and scanned |
| T15 | A caller of the HTTP interface acts on another tenant's run or approval | The server package resolves the tenant from the credential and filters Prism AI Workflow's routes by it ([11](11-observability-hosting-and-operations.md), section 9) |
| T16 | Content that redaction would remove lies at rest while a tool call waits for approval, perhaps for days | Exact arguments of a recorded call are kept only where encryption is on, bound to their tenant and row, and the step commit replaces them with the redacted form. Without a key provider they are redacted at once ([02](02-domain-and-data-design.md), section 9; ADR-017) |

## 13. SOC 2 alignment

A library cannot hold a SOC 2 report. The aim of decision D7 is that an operator whose service is examined finds the technical controls in the framework. Security is the target. Availability and Confidentiality are supported where the table shows. Privacy is not a target. The table takes the mapping of the requirements, section 9, and adds where each control is designed and what evidence a release carries. It is a design aid and not an audit opinion.

| Criteria | Control | Designed in | Evidence in a release |
|---|---|---|---|
| CC6.1 to CC6.3, logical access | Tenant isolation, least privilege for agents and tools, authorised management operations and approvals | Sections 4 and 6; [06](06-tools-and-guardrails.md), section 3; [08](08-run-hosting-and-human-in-the-loop.md), section 4 | The isolation suite on every adapter; the authorisation matrix test; the approval tests |
| CC6.6 and CC6.7, boundaries and transmission | TLS, guarded outbound connections, secrets kept out of content and logs | Sections 7 and 11; [06](06-tools-and-guardrails.md), section 8; [10](10-sandbox-and-files.md), section 5 | The guard's vectors; the output-capture test for secrets; the start-up check for plain-text connections |
| CC6.8, unauthorised software | Model-written code runs only in a sandbox; releases are signed and scanned | [10](10-sandbox-and-files.md); section 11 | The sandbox conformance suite and the escape set; the signature, the bill of materials and the scan report |
| CC7.1 and CC7.2, detection and monitoring | Traces, metrics, health checks, an audit record of security events | [11](11-observability-hosting-and-operations.md), sections 2 to 4 and 7; section 8 | The telemetry-shape test; the audit scenario test |
| CC7.3 to CC7.5, incidents and recovery | Audit export, reconstruction of a run, resumption after failure, restore from backup | Section 8.3; [04](04-agent-runtime.md), section 11; [08](08-run-hosting-and-human-in-the-loop.md), section 3.8; [02](02-domain-and-data-design.md), section 10 | An export verified by an independent verifier; the crash and resume tests; the restore test |
| CC8.1, change management | Versioned agent definitions and schema migrations, audited changes of settings, versioned releases | [04](04-agent-runtime.md), section 2.1; [02](02-domain-and-data-design.md), section 8; section 2; [03](03-extension-points-and-conformance.md), section 7 | The version-conflict test; the upgrade test; the settings audit test |
| A1, availability | Quotas, fairness between tenants, graceful shutdown, no lost steps | Section 3; [08](08-run-hosting-and-human-in-the-loop.md), section 3.8 | The fairness load test; the shutdown test; the crash test |
| C1, confidentiality | Encryption, retention, deletion, content kept out of telemetry | Section 9; [02](02-domain-and-data-design.md), sections 9 and 10 | The encryption round-trip and rotation tests; the deletion-completeness test; the telemetry inspection test |
| PI1, processing integrity | Validated inputs and outputs, atomic writes, no repeated side effects | [06](06-tools-and-guardrails.md), section 4.1; [04](04-agent-runtime.md), sections 4, 5 and 9.1; [02](02-domain-and-data-design.md), section 6 | The validation tests; the step-commit tests; the replay tests |

The suite architecture keeps one control mapping for all three products, so that an operator has one document to give an auditor. This table is Prism-Agents' part of it.
