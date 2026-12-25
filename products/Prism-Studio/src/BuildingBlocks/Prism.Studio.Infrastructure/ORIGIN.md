# Origin: Prism.Studio.Infrastructure

Forked in part from Prism-RAG's `PrismRag.Infrastructure` (`products/Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.Infrastructure`) at
the monorepo's commit `401861c2`, on 2026-12-24 (Studio's work package T0.6; Prism-RAG's fixed-point tag does not exist yet). Prism-RAG keeps
its own; a fix in either is carried to the other by hand.

| Part | Origin | Changed on arrival |
|---|---|---|
| `Tenancy/WorkspaceScope.cs` (`WorkspaceScope`, `SystemScope`, `ISystemScopeAuditor`, `LoggingSystemScopeAuditor`) | `Tenancy/WorkspaceScope.cs` | The workspace is `Prism.Studio.WorkspaceId`, the suite's tenant slug; `WorkspaceContext` and its contract `IWorkspaceContext` (in Prism-RAG's Identity contracts) are left out until the Identity module arrives (T4.1) |
| `Jobs/Jobs.cs` (`IJobQueue`, `ILeaseStore`) | The job queue of `Jobs/*` and the leases of the PostgreSQL queue plugin | Contracts only, over tables of Studio's own (`jobs`, `leases`, L02, section 7); the implementations are in `Prism.Studio.Stores.PostgreSql`, on Npgsql, with no queue plugin |
| `Http/GuardedHttp.cs` (`OutboundHttpOptions`, `OutboundGuard`, `GuardedHttpClientFactory`, `CappedContent`), taken in T2.3 | `Http/GuardedHttp.cs` and the SSRF guard of `Resilience/ProviderResilience.cs` | The section is `Prism:Studio:Http:Outbound`; the guard is a class of its own with a check usable before a connection, its refusal is `OutboundBlockedException`; the factory holds one handler and needs no `IHttpClientFactory`; the provider resilience was not taken |
| `Security/PiiPatterns.cs` (`PiiPatterns`), taken in T2.5 | The patterns and checks of `Security/PatternRedaction.cs` | A masking function for the guardrail `pii.mask`, not an `IRedactor`; the kinds are those of L05, section 8 (`card`, `ip`, `national-id` gathering the US and UK numbers); the suite's token prefixes replace Prism-RAG's key prefix |
| `Messaging/Outbox.cs` (`OutboxMessage`, `IIntegrationEventHandler`, `IInbox`) | `Messaging/Outbox.cs`, `Inbox.cs` | Contracts only; the writer and the dispatcher are Npgsql code in `Prism.Studio.Stores.PostgreSql`, not a SaveChanges interceptor |

Not taken yet, each by the package that first needs it (STATUS, section 5): the EF Core persistence base (`Persistence/*`: `ModuleDbContext`,
the unit of work, the conventions, the outbox interceptor, the EF idempotency store) with the Identity module (T4.1); the API conventions,
endpoint modules, problem mapping, idempotency, request protection and web security (`Api/*`) with the server (T3.5); Prism-RAG's secret redaction (`Security/SecretRedaction.cs`), Studio's
being its own (the runtime's `ResolvedSecrets`); hosting, graceful shutdown, localisation and telemetry with the packages that use them.
Not taken at all: the parser host, the plugin host, text and token helpers, search and blob ports, the MySQL dialect.
