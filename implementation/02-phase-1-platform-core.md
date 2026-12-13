# Phase 1 — Platform Core

**Goal.** A tenant-safe platform that every feature builds on: persistence with enforced workspace scope, reliable messaging and background work, storage and secrets, identity and authorization, and the API conventions.

**Milestone.** M1 — Tenant-safe platform. **Release.** R1 (part). **Effort.** ≈ 16 engineer-weeks.

**Entry criteria.** Phase 0 exit criteria met.

**Exit criteria.**

1. A user can bootstrap the platform, sign in, create an API key, invite a member and switch workspaces through the API and the web shell.
2. The isolation suite and the generated authorization matrix pass for every endpoint that exists.
3. A job enqueued in the same transaction as a state change is executed exactly-once in effect under worker kill tests.
4. `TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS`, `TCK-BLOB` and `TCK-SECRET` pass for the PostgreSQL, filesystem and data-protection plugins.
5. The migrator creates the schema on an empty database and a host refuses to start against a mismatched schema version.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 1.1 | Persistence foundation and migrator | L | 0.10 |
| 1.2 | Workspace scope and row-level security | L | 1.1 |
| 1.3 | Dispatcher, outbox and inbox | M | 1.1 |
| 1.4 | PostgreSQL queue, bus and leases; job worker framework | L | 1.3 |
| 1.5 | Filesystem blob store | S | 0.7 |
| 1.6 | Secret store on Data Protection | M | 1.1 |
| 1.7 | Users, local authentication and bootstrap | L | 1.2, 1.6 |
| 1.8 | Workspaces, members and invitations | M | 1.7 |
| 1.9 | API keys and embed tokens | M | 1.8 |
| 1.10 | Authorization service and matrix tests | L | 1.8, 1.9 |
| 1.11 | API conventions and Platform module | L | 1.3, 1.10 |
| 1.12 | Client library, CLI skeleton and web shell | L | 1.11 |

---

### WP-1.1 — Persistence foundation and migrator

**Requirements:** FR-ADM-011; ADR-015; design 02 §3, §7, §10 · **Depends on:** 0.10 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.SharedKernel` | `IHasDomainEvents` | Implemented by `AggregateRoot<TId>`, so that the unit of work finds the events of any aggregate whatever the type of its id |
| `PrismRag.Infrastructure/Persistence` | `PrismRagDbContext` (abstract base) | Snake-case naming, the `xmin` concurrency token, strongly typed id converters registered by convention, JSON documents with snake-case keys |
| | `ModuleDbContext<TModule>`, `IPersistenceModule`, `EntityConfigurationForAttribute` | One `DbContext` per module mapped to the same database, with a history table of its own (`__migrations_<module>`); configurations read from the module's assembly; a context that maps an entity of another assembly fails to build its model |
| | `ConcurrencyToken` | A shadow property `xmin` on every entity with a table, mapped to the system column; `ConcurrencyToken.Of` gives it out for entity tags |
| | `StronglyTypedIdConvention`, `StronglyTypedIdConverter<TId>` | Every strongly typed id of the shared kernel and of the module stored as `uuid`, nullable ones too |
| | `IVersionedDocument`, `JsonColumnExtensions.OwnsJson`, `JsonColumnConvention` | Typed owned objects in `jsonb` columns named in snake case, with snake-case keys and a `schema_version` |
| | `AuditingInterceptor`, `IAuditable`, `ICurrentActor`, `SystemActor` | Sets `created_at/by`, `updated_at/by` from `TimeProvider` and the current actor; never writes the created pair of an update |
| | `IUnitOfWork`, `UnitOfWork<TContext>`, `PersistenceErrors` | `SaveChangesAsync` returning a result, `HasChanges`, `DiscardChanges`; a stale update is `PreconditionFailed`. The domain events of a save go to the outbox through the interceptor of WP-1.3 |
| | `IRelationalDialect`, `PostgresDialect`, `SqlIdentifier` | Provider-specific SQL fragments (skip-locked, notify, advisory lock, workspace setting, row-level security statements, monthly partitions); table names checked before they reach SQL text |
| | `SchemaVersion`, `RelationalSchema`, `SchemaInfoRecord`, `ISchemaInfoReader` | `major.minor`; the version this build expects; `schema_info` read without a context |
| | `SchemaVersionGuard : IHostedLifecycleService` | Fails start-up, with the remedy in the message, against a database with no version, an older version, or a newer major version; a newer minor version is accepted |
| | `InfrastructureDbContext`, `DatabaseRoles`, `PersistenceOptions`, `AddPrismRagPersistence`, `AddModuleDbContext`, `UsePrismRagPostgres` | The context of `schema_info` and the extensions; the application role `prismrag_app`; registration from `ConnectionStrings:prismrag`, called by `AddPrismRagHost` for both hosts |
| `PrismRag.Infrastructure.Migrations.Postgres` | Initial migration (infrastructure) | Extensions (`vector`, `citext`, `ltree`, `pgcrypto`), `schema_info` (read-only for the application role), the application role without table ownership and its default privileges |
| | `MigrationBuilderExtensions` | `EnableWorkspaceRls(table)`, `CreateMonthlyPartitions(table, months)`, `CreateApplicationRole()`, `MakeReadOnlyForApplication(table)`; every statement terminated, so that plain and idempotent scripts run |
| | `InfrastructureDesignTimeFactory` | For `dotnet ef migrations add` |
| `PrismRag.Migrator` | `Program`, `MigrationRunner`, `MigrationTargets`, `ISeed`, `MigratorArguments` | Applies pending migrations for all module contexts in order, applies seed resources, takes from the application role any right on the history tables, writes `schema_info`; `--dry-run`, `--target <module>:<migration>`. The "ensure search collections" step arrives with WP-3.3 |
| `PrismRag.AppHost` | Migrator resource | Runs the migrator against the database; the API host and the worker wait for it to complete |

Until a module needs the database, a host without the connection string still starts, without the guard; the component tests of Phase 0 run hosts that way.

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Infrastructure.Tests` | `AuditingInterceptorTests` | Component | sets created fields on insert · sets updated fields on update · uses fake clock · does not change created fields on update · synchronous save stamps the same way |
| | `ConcurrencyTokenTests` | Component | stale update throws concurrency exception · mapped to `PreconditionFailed` error · each update changes the token |
| | `StronglyTypedIdConventionTests` | Unit | id properties get converters · nullable ids handled · converter round trip · the shared kernel's ids are found |
| | `JsonColumnTests` | Component | typed owned object round-trips through `jsonb` · `schema_version` persisted with snake-case keys · absent document is null |
| | `SchemaVersionGuardTests` | Component | matching version starts · newer minor starts · older database fails with "run migrator" · newer major fails with "upgrade host" · no table or no row fails with "run migrator" |
| | `UnitOfWorkTests` | Component | a pending change is saved and nothing is left pending · discarded changes are not saved |
| | `ConcurrencyTokenConventionTests`, `JsonColumnConventionTests`, `ModuleBoundaryTests`, `NamingTests`, `PostgresDialectTests`, `SchemaVersionTests`, `PersistenceRegistrationTests` | Unit | the model each convention produces; a context mapping another assembly's entity fails; history table names; snake case; identifiers; SQL fragments; version parsing and the run-against rule; registration with and without a connection string |
| `PrismRag.Migrator.Tests` | `MigrationRunnerTests` | Integration | empty database → all migrations applied and the version recorded · second run is a no-op · `--dry-run` changes nothing · seeds applied in order and idempotently · application role cannot alter tables, create tables, write `schema_info` or read the history tables · it can write a later table's rows · unknown target refused · two databases migrated at once |
| | `MigrationScriptTests` | Integration | idempotent SQL script generation succeeds and runs twice · plain script runs · down-migration of the last migration succeeds (kept for development only) · every context matches its migrations · migrations come from the migrations assembly |
| | `MigrationBuilderExtensionsTests` | Integration | row-level security admits the current workspace's rows only, and none when no workspace is set · monthly partitions created once · default privileges taken back · the application role created at the same moment by another database's uncommitted migration is waited for and found by the statements after it (D-R1-50) · non-identifiers refused |
| | `MigratorArgumentsTests` | Unit | command line, usage and errors |
| `PrismRag.E2E.Tests` | `SkeletonTests` (addition) | E2E | the migrator runs to completion, with exit code 0, before the hosts start |

**Coverage:** default thresholds for `PrismRag.Infrastructure`, `PrismRag.Infrastructure.Migrations.Postgres` and `PrismRag.Migrator` (the thresholds are set per assembly, so `Persistence` cannot have a group of its own) · **Verify:** `test-unit`, `test-component`, `test-integration -Project PrismRag.Migrator.Tests`, `test-e2e`

**Done when:** `dotnet run --project src/Hosts/PrismRag.Migrator` creates the schema under the AppHost; hosts wait for the migrator resource before starting.

---
### WP-1.2 — Workspace scope and row-level security

**Requirements:** NFR-SEC-001; ADR-022; design 02 §7 · **Depends on:** 1.1 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Identity.Contracts` | `IWorkspaceContext` | `WorkspaceId? Current`, `UserId? User`, `WorkspaceRole? Role`, `bool IsSystem` |
| | `IWorkspaceMembership`, `PrismRagClaimTypes`, `WorkspaceHeaders` | The membership lookup WP-1.8 implements; the claims a credential carries (`sub`, `prismrag:workspace`, `prismrag:workspace_role`); the header `X-Workspace-Id` (product document 05, section 1) |
| `PrismRag.Infrastructure/Tenancy` | `WorkspaceScope`, `WorkspaceContext` | Async-local ambient scope with `Begin(workspace, user, role)` returning a disposable; nesting rules (same workspace allowed, another throws, no implicit widening); scopes disposed in reverse order |
| | `SystemScope`, `ISystemScopeAuditor`, `LoggingSystemScopeAuditor` | Explicit, audited cross-workspace scope; `Begin(reason)`; the auditor writes to the log until the audit log of WP-1.11 exists |
| | `IWorkspaceOwned` | Marker with `WorkspaceId` |
| | `WorkspaceFilter` | Adds the named query filter `workspace` (`entity.WorkspaceId == context.WorkspaceFilterValue`) to every `IWorkspaceOwned` entity; `AcrossWorkspaces()`, the one way past it, only in a system scope; `IgnoreQueryFilters` banned |
| | `WorkspaceStampInterceptor` | Stamps `WorkspaceId` on insert; throws on save when an entity's workspace differs from the current scope, or when there is no scope |
| | `RlsConnectionInterceptor` | On every connection a host opens: `SET ROLE prismrag_app`, then the session's `prismrag.workspace_id` and `prismrag.scope` from the ambient scope |
| | `WorkspaceResolutionMiddleware`, `WorkspaceResolutionCodes`, `AddPrismRagTenancy` | Resolves the workspace from the credential or `X-Workspace-Id`; verifies membership through `IWorkspaceMembership`; opens the scope; problem documents for a bad header (400), no user (401), another workspace than the credential's (403) and no membership (404, so that a workspace is not revealed). From WP-1.8, a signed-in user who names no workspace acts in the personal one |
| `PrismRag.Infrastructure/Persistence` | `PostgresDialect` (policy, session statement) | Policy `workspace_isolation`: `workspace_id = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = 'system'` |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Infrastructure.Tests` | `WorkspaceScopeTests` | Unit | scope flows across awaits · nested same-workspace scope allowed · nested different workspace throws · disposed scope restores previous · disposal out of order throws · no scope → `Current` null · system scope crosses, narrows again inside, and is audited with its reason |
| | `WorkspaceFilterTests` | Component (no row-level security: the application layer alone) | query returns only current workspace rows · no scope returns nothing · `IgnoreQueryFilters` forbidden outside `SystemScope` (banned API + runtime check of `AcrossWorkspaces`) · insert stamps workspace · insert without a scope throws · saving a foreign-workspace entity throws · a system scope writes the workspace it names |
| | `RowLevelSecurityTests` | Integration (raw SQL: the database layer alone) | raw SQL without the session setting returns zero rows · raw SQL with workspace A cannot read or update B's rows · insert with mismatched workspace is rejected by policy · application role cannot disable the policy · the interceptor takes the role and the scope's workspace · `SystemScope` session can read across workspaces and is audited |
| | `WorkspaceResolutionMiddlewareTests` | Unit | every resolution path and refusal |
| `PrismRag.Migrator.Tests` | `RlsCoverageTests` | Integration | every table having a `workspace_id` column has row-level security enabled and the policy present after every module's migrations (queries the catalogue) · a seeded table without the policy is found |
| `PrismRag.ArchitectureTests` | `Endpoints_and_handlers__do_not_open_a_system_scope`, seeded violations | Unit | `SystemScope` is not used from endpoint or handler namespaces or types; an endpoint and a handler that do are found |

**Coverage:** default thresholds for `PrismRag.Infrastructure` (see WP-1.1) · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** an attempt to read another workspace's row fails at both the application and database layers independently (each test disables the other layer to prove independence).

---
### WP-1.3 — Dispatcher, outbox and inbox

**Requirements:** NFR-AVAIL-003; ADR-008; design 02 §8.1 · **Depends on:** 1.1 · **Size:** M

**Code** — `PrismRag.Infrastructure`

| Namespace | Type | Responsibility |
|---|---|---|
| `Dispatching` | `IRequest<TResult>`, `ICommand<TResult>`, `IQuery<TResult>`, `ICommandHandler<,>`, `IQueryHandler<,>`, `IDispatcher`, `Dispatcher` | Resolve exactly one handler per request (none or several is an error naming the request); run it inside the behaviours |
| | `TelemetryBehavior`, `ValidationBehavior`, `AuthorizationBehavior`, `UnitOfWorkBehavior`, `IPipelineBehavior<,>` | In that order, outermost first: one activity per request with its outcome; every `IRequestValidator<T>` with their failures together; every `IRequestAuthorizer<T>` (the permission hook WP-1.10 fills); for commands, save the one changed unit of work, discard on failure, and refuse a command that changed two modules |
| | `AddPrismRagDispatching`, `AddRequestHandlersFrom(assembly)` | Registration, called by `AddPrismRagHost`; a module registers its handlers, validators and authorizers |
| `PrismRag.Abstractions/Messaging` | `IIntegrationEventPayload` | A payload record declares its stable event type as `static abstract string EventType` |
| `Messaging` | `IIntegrationEventMapper`, `OutgoingEvent` | Domain event → zero or more integration event payloads (per module), each with its declared type |
| | `OutboxMessage`, `InboxMessage`, `PlatformTables` | The two tables; every module's context maps the outbox (excluded from its migrations) so that its saves write to it; the infrastructure context's migration creates both |
| | `OutboxInterceptor` | On `SaveChanges`: collect domain events, map, insert `outbox_messages` with workspace id, W3C trace context and the aggregate's ordering key, in the same transaction; notify `prismrag_outbox` after a save that wrote rows. Registered with persistence for every module context |
| | `OutboxDispatcher : BackgroundService`, `OutboxOptions` | Claim the oldest due row of each ordering key with skip-locked; publish to `IEventBus` / enqueue jobs; mark dispatched in the claiming transaction; backoff doubling from 1 s to 5 min; dead after 20 attempts; woken by `LISTEN` and by timer |
| | `InboxGuard` | `TryBeginAsync(context, consumer, messageId, now)` inserting into `inbox_messages` inside the effect's transaction; duplicate returns false |
| | `IIntegrationEventHandler<T>`, `EventSubscriptionHost`, `AddIntegrationEventHandler<TEvent, THandler, TContext>(consumer)` | Subscribes each consumer to the bus; per event a scope, the event's workspace scope and trace, one transaction for the inbox record and the handler's changes; a failure rolls back and is redelivered |
| | `IJobScheduler`, `JobScheduler` | `Schedule(context, job, options)` adds an outbox row to the change's save (so enqueue is transactional) |
| | `AddPrismRagMessaging` | Registers the dispatcher and the subscription host for a host with a database; a host without an event bus or job queue selected runs neither |
| `PrismRag.Infrastructure.Migrations.Postgres` | `Messaging` migration | `outbox_messages` and `inbox_messages`; the relational schema version becomes 1.1 |

**Tests** — `PrismRag.Infrastructure.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DispatcherTests` | Unit | dispatches to handler · missing handler fails clearly · two handlers fail · validation failures reported together and short-circuit · refusal short-circuits · behaviours run in documented order · command failure rolls back unit of work · a save failure is returned · two changed modules refused · queries never save |
| `OutboxInterceptorTests` | Component | events written in same transaction, in the order raised · events taken from the aggregate · rollback writes nothing · unmapped events write nothing · trace context captured · workspace id captured · jobs written with their options · the channel is notified · module contexts leave the outbox out of their migrations |
| `OutboxDispatcherTests` | Integration | publishes pending rows in order per aggregate · published with the row's id, type, time, workspace and trace · jobs enqueued · two dispatchers never double-publish (skip-locked) · failed publish retried with doubling backoff, capped · a failed row holds back its aggregate only · dead after the maximum attempts · kill after save and after publish → nothing lost, consumer de-duplicates · notify wakes dispatcher within 1 s · unreachable database retried until stopped |
| `InboxGuardTests` | Component | first delivery processes · duplicate skipped · effect and inbox row commit atomically · refused outside a transaction |
| `EventSubscriptionHostTests` | Component | handler runs in the event's workspace scope · same event twice acts once · trace is continued · handler failure leaves message for redelivery · repeated failure leaves no trace · other event types ignored · stopping ends the subscriptions |
| `MessagingRegistrationTests` | Unit | one handler per event type per consumer · dispatcher and consumers only with a database and the ports |
| `PrismRag.Migrator.Tests`: `RlsCoverageTests` (change) | Integration | the outbox is exempt: its `workspace_id` routes and does not isolate |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** a kill test (terminate the process between save and dispatch, and between dispatch and mark) shows no lost and no doubly-applied effect.

---

### WP-1.4 — PostgreSQL queue, bus and leases; job worker framework

**Requirements:** NFR-AVAIL-003, 009; NFR-SCALE-008; FR-ING-014; design 02 §8.2 · **Depends on:** 1.3 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `IJobQueue.ReleaseAsync`, `QueueCapabilities.UncountedRelease` | Gives a job back without counting the lease as an attempt, for a worker that is stopping; a queue without the capability gives the job back as `AbandonAsync` does (a default interface method) |
| `PrismRag.Plugins.Sdk` | `PluginSchema`, `PluginSchemaScript` | The tables a plugin keeps in the platform's database, as ordered SQL scripts the migrator applies |
| `PrismRag.Plugins.Queue.Postgres` | `QueuePostgresSchema` | Tables `jobs`, `job_dead_letters`, `job_fair_keys`, `leases`, `bus_subscriptions`, `bus_events`, `bus_deliveries`; the routing tables exempt from row-level security |
| | `PostgresJobQueue : IJobQueue` | Fair-share lease query (a key's leased jobs plus the job's place in its key, then the key served longest ago, then priority, then age) with skip-locked; completion deletes the row; `NOTIFY` on enqueue; `WaitForWorkAsync` via `LISTEN` with polling fallback, on one listening connection for each channel shared by every waiter of the process (`ChannelListener`, D-R1-56); times from `TimeProvider` |
| | `PostgresEventBus : IEventBus` | Durable subscriptions; publishing writes the event once and one delivery row per subscription; the handlers of a subscription compete by skip-locked; failed deliveries retried with doubling delay and set aside after a maximum |
| | `PostgresLeaseProvider : ILeaseProvider` | Table `leases`, one statement per grant; fencing tokens from one sequence; renew, release, expiry |
| | `LeaseReaper` | Returns expired job leases to ready; sets aside jobs whose lease ran out on their last allowed lease; removes delivered events after the retention |
| | `QueuePostgresOptions`, `QueueDatabaseHealthCheck`, `QueuePostgresPlugin : IPrismRagPlugin` | Settings (`ConnectionString` required); a health check; manifest and registrations (`queue.postgres`, provider key `postgres` for the three ports) |
| `PrismRag.Migrator` | `MigrationTarget.ForPlugin` | Applies a plugin's schema scripts with a history table of their own (`__migrations_queue_postgres`), each once, under an advisory lock |
| `PrismRag.Infrastructure/Jobs` | `IJobPayload<TSelf>`, `IJobHandler<TPayload>` | `Task<JobOutcome> HandleAsync(TPayload, JobContext, CancellationToken)`; the payload is a typed read of the envelope; outcomes: Completed, Retry(reason, delay), Fail(reason), Cancelled |
| | `JobWorker` (`BackgroundService`) | Per-queue loop: wait for work, lease up to free slots, run handlers in workspace scope with restored trace context, renew leases at a third of their term, map outcomes to complete / abandon / dead-letter, release running jobs on shutdown |
| | `JobRetryPolicy` | Exponential backoff with jitter, max attempts per job type |
| | `JobRegistry`, `AddJobHandler`, `AddPrismRagJobs` | Maps job type names to handlers; registers the worker for the queues under `PrismRag:Jobs:Queues` |
| | `JobMetrics` | Queue depth, age and dead-letter gauges, duration histogram, outcome counter (meter `PrismRag.Jobs`) |
| `PrismRag.Infrastructure/Messaging` | `JobScheduler` (change) | Puts the trace context of the change in the job's routing values |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Plugins.Queue.Postgres.Tests` | `PostgresJobQueueConformance` | Conformance | derives `JobQueueConformanceTests` (with the new release case) |
| | `PostgresLeaseProviderConformance`, `PostgresEventBusConformance` | Conformance | derive their kits |
| | `FairShareLeaseTests` | Integration | 100 jobs for workspace A and 5 for B: B's jobs are leased within the first 10, leased one at a time or ten at once · keys take turns when workers finish at once · priority respected within a key · starvation bound holds with 10 keys |
| | `LeaseReaperTests` | Integration | expired lease returns job · attempt incremented · exceeding max leases dead-letters · held lease left alone · delivered events removed after retention · runs until stopped |
| | `WorkerKillTests` | Integration | job scheduled with a state change reaches the queue only if the change commits · worker killed before the effect → job re-leased after expiry and completed once in effect · killed after the effect → the rerun does not count again (handler is idempotent counter with inbox guard) · killed twice → once in effect |
| | `ListeningTests` | Integration | twenty waiters on a channel hold one connection, and each is woken by its own payload · the listening connection ended by the server is opened again and its waiters are woken after · a database out of reach fails a waiter's start with the reason (D-R1-56) |
| | `QueuePostgresPluginTests`, `QueueDatabaseHealthCheckTests` | Unit, Integration | manifest; the host serves the three ports from the plugin; a missing connection string names the setting; health |
| `PrismRag.Infrastructure.Tests` | `JobWorkerTests` | Component (in-memory queue, fake time) | runs handler in job's workspace scope and trace · renews lease while running · Completed or Cancelled → complete · Retry → abandon with delay · Fail → dead-letter with reason · handler exception → retry per policy, dead-letter on the last attempt · unknown job type → dead-letter · lease lost → handler cancelled, nothing reported · cancellation on shutdown releases without consuming an attempt · concurrency limit respected · statistics read for the metrics |
| | `JobRetryPolicyTests`, `JobRegistrationTests` | Unit | delays grow exponentially within jitter bounds · capped at maximum · per-type settings · one handler per job type · worker only for configured queues with a queue selected · scheduled job carries the trace |
| `PrismRag.Migrator.Tests` | `MigrationRunnerTests` (additions), `RlsCoverageTests` (change) | Integration | plugin schema created once and recorded · application role uses its tables but not its history · a plugin schema cannot be targeted · the queue's routing tables are exempt from row-level security |

**Coverage:** plugin ≥ 80 % line; job framework core thresholds · **Verify:** `test-conformance -Project PrismRag.Plugins.Queue.Postgres.Tests`, `test-integration`
**Done when:** exit criterion 3 of this phase holds; queue depth and age are visible as metrics in the dashboard.

---

### WP-1.5 — Filesystem blob store

**Requirements:** FR-FILE-002; NFR-PERF-012 · **Depends on:** 0.7 · **Size:** S

**Code** — `PrismRag.Plugins.Storage.FileSystem`

| Type | Responsibility |
|---|---|
| `FileSystemBlobStore : IBlobStore` | Root directory; key → path with escaping (safe and distinct on case-insensitive file systems, Windows device names and trailing dots escaped, long segments shortened with a hash) and traversal protection; atomic write (temporary file then rename); streaming read with range; the blob's key, media type, length, SHA-256 and metadata in a trailer after its content, so that they are replaced in the same rename as the content; list by prefix; copy. On Windows, which cannot replace an open file, a write over a blob being read is tried again for about two seconds and then reported as transient |
| `FileSystemBlobOptions` | `Root` (required, must exist or be creatable), `FsyncOnWrite` (default on) |
| `StorageFileSystemPlugin` | Manifest and registration (`storage.filesystem`, provider key `filesystem`) |
| `PrismRag.SharedKernel`: `ContentHash.FromBytes` | A hash computed while content was streamed, from its 32 bytes |

**Tests** — `PrismRag.Plugins.Storage.FileSystem.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `FileSystemBlobStoreConformance` | Conformance | derives `BlobStoreConformanceTests` |
| `FileSystemBlobStoreTests` | Unit | key with `..` rejected · every path under the root, with no separator, reserved name or trailing dot · names that differ in case stay distinct · long segments round-trip · concurrent writers of the same key leave one complete file · interrupted or cancelled write leaves no partial file and keeps the blob it was replacing · metadata and hash kept and copied · damaged file reported · temporary files ignored by listing · a reader keeps what it opened while the blob is replaced · options validation · the host serves the plugin |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance -Project PrismRag.Plugins.Storage.FileSystem.Tests`

**Done when:** the kit's 256 MiB streaming case passes with process memory growth under 64 MiB.

---

### WP-1.6 — Secret store on Data Protection

**Requirements:** FR-MOD-004; NFR-SEC-004; ADR-014 · **Depends on:** 1.1 · **Size:** M

**Code** — `PrismRag.Plugins.Secrets.DataProtection`

| Type | Responsibility |
|---|---|
| `DataProtectionSecretStore : ISecretStore` | Table `secrets`; purpose string = `PrismRag.Secret|{workspace}|{scope kind}`; store, reveal (emits a metric and a debug-level log without the value), delete, rotate (add a key, retire the older ones so that it takes over at once, re-protect all rows with it; a retired key still reads what it wrote) |
| `DataProtectionSetup`, `DatabaseXmlRepository`, `AesGcmXmlEncryptor` | The plugin's own Data Protection instance, so that the host's is neither replaced nor shared; key ring persisted to `data_protection_keys`; key-encryption from a certificate or an environment-supplied 256-bit key (option-selected); fails start-up in production when no key-encryption is configured. Key-vault key-encryption arrives with the key-vault plugins. Since D-R1-01 (release 1.0) `DatabaseXmlRepository` and `AesGcmXmlEncryptor` are in `PrismRag.Infrastructure.Security` with `DatabaseKeyRing`, which the hosts' own key ring uses too (WP-9.10) |
| `SecretsSchema` | The plugin's tables as SQL scripts for the migrator; `secrets` is exempt from row-level security, because a secret encrypted for one workspace does not decrypt as another's |
| `SecretsDataProtectionPlugin` | Manifest and registration (`secrets.dataprotection`, provider key `dataprotection`) |
| `PrismRag.Infrastructure/Security` — `SecretRedactor`, `RedactingLoggerFactory`, `RedactingSecretStore` | A logger factory in front of every provider masks properties named like secrets and every value the secret store revealed, in properties, messages and exception text; the selected secret store reports every value it stores or reveals. Values are remembered for the process, for an hour after their last reveal |
| `PrismRag.Migrator` | The plugin's schema among the targets |

**Tests** — `PrismRag.Plugins.Secrets.DataProtection.Tests`, `PrismRag.Infrastructure.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DataProtectionSecretStoreConformance` | Conformance | derives `SecretStoreConformanceTests` |
| `DataProtectionSecretStoreTests` | Integration | ciphertext for workspace A cannot be revealed with workspace B's purpose, nor after its row is moved to B · rotation re-protects with a new key, and the retired key still reads what it wrote · key ring stored encrypted; another host with the same key reads the secrets and one with another key cannot · certificate key-encryption · wrong settings named · production mode without key-encryption fails start-up · reveals counted and logged without the value · the log-capture test: a host's logs hold no fixture secret value |
| `SecretRedactorTests` | Unit | property named `apiKey`, `password`, `token`, `secret` and the like is masked · registered secret value is masked wherever it appears in a message, a property or an exception · non-secret values untouched · short values not registered · values forgotten after an hour · the host's logger factory redacts and the selected store registers what it reveals |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance`, `test-integration`

**Done when:** a database dump of `secrets` contains no plaintext; logs from the test run contain no fixture secret value (asserted by a log-capture test).

---

### WP-1.7 — Users, local authentication and bootstrap

**Requirements:** FR-ID-001, 002, 004, 006, 041; NFR-SEC-002, 015 · **Depends on:** 1.2, 1.6 · **Size:** L

**Code** — module `Identity`

| Layer | Type | Responsibility |
|---|---|---|
| Domain | `User` (aggregate) | Email (normalised), display name, status, platform-admin flag, preferences (locale, time zone, theme), avatar; failed sign-ins and lockout; `Disable`, `Enable`, `ChangeProfile`; raises `UserCreated` |
| | `UserToken`, `UserSession`, `UserLogin` | Emailed tokens kept as hashes, single use, expiring; server-side sessions keyed by the hash of the cookie's key, sliding and absolute; external identities (the table, for FR-ID-003) |
| | `IPasswordHasher` adapter (`Argon2PasswordHasher`, with `Argon2Cost`) | Argon2id through `BouncyCastle.Cryptography`, at OWASP's minimum (19 MiB, two passes, one lane), a 16-byte random salt, stored as a PHC string; `Verify` returns success, failed or rehash-needed: a hash of a lower cost, or a PBKDF2 hash of the Identity framework hasher (the platform's hasher before release 1.0, D-R1-08), verifies and needs a rehash; a malformed or tampered hash fails without throwing. Built with WP-1.7 as `FrameworkPasswordHasher` (PBKDF2-HMAC-SHA512, 210,000 iterations), replaced in release 1.0 (WP-9.10) |
| Application | `RegisterUserCommand` + handler | Registration mode check (closed, open, invitation-only); creates the user; a taken address is answered as a new one and its owner is emailed; the personal workspace follows from the `UserRegistered` integration event (WP-1.8) |
| | `SignInCommand` + handler | Lockout policy; uniform failure (also for an unknown, locked or disabled account, and with a hash verified either way); rehash on success |
| | `ChangePasswordCommand`, `RequestPasswordResetCommand`, `ResetPasswordCommand`, `ConfirmEmailCommand` | Single-use expiring tokens (hashed at rest); a reset ends every session |
| | `BootstrapCommand` + handler | Allowed only while no user exists and with the bootstrap code; creates the first platform administrator |
| | `GetProfileQuery`, `UpdateProfileCommand` | Profile and preferences |
| Infrastructure | `IdentityDbContext`, configurations, the `Initial` migration | Tables `users`, `user_logins`, `user_tokens`, `user_sessions` |
| | `SessionStore` (the cookie's `ITicketStore`) | Server-side session records; cookie ticket store; revocation on sign-out and reset |
| | `BootstrapCode` | Generates (or takes from configuration) and logs the one-time code at start-up when no user exists |
| | `IEmailSender` + `SmtpEmailSender` | Email for reset and confirmation; without SMTP settings nothing is sent |
| | `IdentityEventMapper` | `UserCreated` → `UserRegistered` (`identity.user_registered`) through the outbox |
| Endpoints | `/api/v1/auth/sign-in`, `/sign-out`, `/register`, `/password/reset-request`, `/password/reset`, `/email/confirm`, `/bootstrap`, `/antiforgery`; `/api/v1/me` (GET, PATCH), `/api/v1/me/password` | Cookie issuance with HTTP-only, secure, same-site (since release 1.0 also the `__Host-` prefix where plain HTTP is not allowed, WP-9.10); anti-forgery token endpoint and validation of every state-changing request; HTTPS required outside development; `IdentityModule.AddIdentityModule` and `MapIdentityEndpoints`, called by the API host |
| `PrismRag.Infrastructure/Api` | `ProblemMapping` (moved from the API host) | So that module endpoints map results to problems as the host does; the rest of the API conventions follow with WP-1.11 |

**Tests** — `PrismRag.Identity.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `UserTests`, `PasswordHasherTests` | Unit | email normalised and validated · disable prevents sign-in · lockout after the limit and for its duration · preferences validated (locale, time zone, theme) · session slides but never past its absolute end · a new hash is Argon2id of the current cost with a random salt · the reference vector of Argon2id verifies · a PBKDF2 hash verifies and asks for a rehash · an Argon2id hash of a lower cost asks for a rehash · a wrong password fails · a tampered or malformed hash fails without throwing · password policy |
| `RegisterUserHandlerTests` | Component | open mode creates the user and publishes `UserRegistered` for its personal workspace · closed and invitation-only modes reject · duplicate email accepted alike without revealing existence, owner emailed · weak password rejected with field error |
| `SignInHandlerTests` | Component | correct credentials sign in · wrong password uniform error · unknown email same error and the same hashing work · lockout after N failures, lifted after the duration · disabled user rejected · rehash-needed upgrades a PBKDF2 hash, or an Argon2id hash of a lower cost, to a current Argon2id one |
| `PasswordResetTests` | Component | token works once · expired token rejected · reset invalidates sessions · request for unknown email returns success without sending · email confirmation once · password change needs the current one · profile read and changed |
| `BootstrapHandlerTests` | Component | succeeds on empty database with valid code, once · rejected when a user exists · rejected with wrong code, which stays usable · code made and logged only while no user exists; the administrator's personal workspace follows from the event |
| `AuthEndpointsTests` | Component | sign-in sets cookie flags (the `__Host-` prefix, path `/`, no domain) and opens `/me` · wrong password is a 401 with the uniform code · state-changing request without anti-forgery token rejected · sign-out revokes the session, so a copied cookie opens nothing · `/me` requires authentication · profile and password through `/me` · anonymous flows answer as designed · plain HTTP rejected outside development |
| `SessionServiceTests` | Component | sliding and absolute expiry (fake time) · revoked session rejected, its record kept, the key never stored |
**Coverage:** core thresholds for Identity domain and application · **Verify:** `test-unit`, `test-component -Project PrismRag.Identity.Tests`

**Done when:** a fresh deployment has no usable account until bootstrap; passwords exist only as hashes; all auth endpoints appear in the generated API description (committed as `openapi/v1.json` with WP-1.11).

---

### WP-1.8 — Workspaces, members and invitations

**Requirements:** FR-ID-010…013 · **Depends on:** 1.7 · **Size:** M

**Code** — module `Identity`

| Layer | Type | Responsibility |
|---|---|---|
| Domain | `Workspace` (aggregate) → `Membership`, `Invitation` | Invariants: exactly one owner, who is neither removed nor demoted except by a transfer; a personal workspace is never transferred and is deleted only while its owner has another workspace; role changes; invitation lifecycle (pending → accepted / declined / revoked, and expired once past its time), a new invitation of an address replacing its pending one; deletion ends every membership and pending invitation. Raises `WorkspaceOpened`, `WorkspaceClosed`, `MemberAdded`, `MemberDropped`, `MemberRoleSet` |
| Application | `CreateWorkspaceCommand`, `RenameWorkspaceCommand`, `DeleteWorkspaceCommand`, `TransferOwnershipCommand` | Owners and admins rename; only the owner deletes and transfers. Deletion shuts the workspace at once and publishes `WorkspaceDeletionRequested`; the deletion job of WP-9.1 then removes its index records, blobs and rows by `workspace_id` (design document 02, section 11) and records the completion in the audit log |
| | `InviteMemberCommand`, `AcceptInvitationCommand`, `DeclineInvitationCommand`, `RevokeInvitationCommand`, `RemoveMemberCommand`, `LeaveWorkspaceCommand`, `ChangeMemberRoleCommand` | Owners and admins invite (default role editor), revoke, remove and change roles; only the account of the invited address accepts or declines; without email the inviter is given the link. Events `MemberJoined`, `MemberRemoved`, `MemberRoleChanged`, `WorkspaceCreated`, each in the workspace it concerns |
| | `ListMyWorkspacesQuery`, `GetWorkspaceQuery`, `ListMembersQuery`, `ListInvitationsQuery` | A non-member is answered 404, a member whose role does not allow the action 403 |
| | `RegisterUserCommand` (change) | In invitation-only mode, registration needs the token of a pending invitation of the address |
| | `PersonalWorkspaceProvisioner : IIntegrationEventHandler<UserRegistered>` | Gives every new user, the bootstrap administrator included, a personal workspace with the user as owner (FR-ID-010); WP-1.7 publishes the event in the save that creates the user; a repeat changes nothing |
| | `IMembershipLookup` (contract) | Role of a user in a workspace and the user's personal workspace, cached for 60 s; a change of membership evicts the user's entries on every host (`MembershipChangeInterceptor` notifies `prismrag_membership` in the save's transaction, `MembershipChangeListener` evicts) |
| `PrismRag.Infrastructure` | `WorkspaceResolutionMiddleware` (change), `IModuleInterceptor<TContext>`, `OutgoingEvent.Workspace` | Without a header, a signed-in user acts in the personal workspace; a header naming a workspace the user is not a member of is answered 404. A module adds an interceptor of its own to its context. A mapped event can name its workspace |
| Infrastructure | `WorkspacesAndInvitations` migration | Tables `workspaces`, `workspace_members`, `invitations`; the relational schema becomes 1.3. `workspace_members` and `invitations` decide who enters a workspace, so they are read before any workspace scope exists and are exempt from row-level security |
| Endpoints | `/api/v1/workspaces` (GET, POST), `/{id}` (GET, PATCH, DELETE), `/{id}/transfer`, `/{id}/members` (GET), `/{id}/members/{userId}` (PATCH, DELETE: an owner or admin removing themselves leaves), `/{id}/leave` (POST, any member; WP-1.10), `/{id}/invitations` (GET, POST), `/{id}/invitations/{invitationId}` (DELETE), `/api/v1/invitations/{token}/accept`, `/api/v1/invitations/{token}/decline` | Signed-in users; HTTPS outside development and anti-forgery as for `/api/v1/me` |

**Tests** — `PrismRag.Identity.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `WorkspaceTests` | Unit | new workspace has owner · cannot remove owner · transfer changes owner and demotes previous to admin, never of a personal workspace · duplicate member rejected · invitation transitions (each legal and illegal) · expired invitation cannot be accepted · another address cannot accept · deletion of a personal workspace only beside another, ending every membership |
| `PersonalWorkspaceTests` | Component | registration and bootstrap give one personal workspace, owned · a repeated event creates none |
| `InvitationFlowTests` | Component | invite sends email with token, kept as its hash · without email the inviter gets the link · pending invitation grants no access · accept adds member with invited role · decline · revoke · expired · invite existing member rejected · only owner/admin can invite, a non-member learns nothing · invitation-only registration admits the invited address |
| `MembershipChangeTests` | Component | remove member revokes access on next request (cache evicted on this host and, through the notification, on another) · cache entries expire after 60 s · leave workspace · role change takes effect · last owner cannot leave · transfer · delete shuts members out and asks the modules to remove its data · events carry their workspace |
| `WorkspaceResolutionTests` | Component | header selects workspace for session callers, and switching back · non-member header → 404 · a credential bound to a workspace uses it and a header naming another is refused (403) · missing header falls back to personal workspace · a removed member is refused on the next request |
| `WorkspaceEndpointsTests` | Component | every route through the API: create, read, rename, delete; invite, list, accept, decline, revoke; members, role change, transfer, leave, remove; 403 for an editor, 404 for a malformed id, 401 for an anonymous caller |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** membership changes take effect within one request after the change event; workspace switching works end to end through the API.

---

### WP-1.9 — API keys and embed tokens

**Requirements:** FR-ID-030, 031; NFR-SEC-005 · **Depends on:** 1.8 · **Size:** M

**Code** — module `Identity`

| Layer | Type | Responsibility |
|---|---|---|
| Domain | `ApiKey` | Workspace, owner, name, prefix, hash, scopes, optional resource scope (`kind:id`), expiry, revocation, last-used; `IsUsable(now)`; the last use is written at most once a minute |
| | `ApiKeySecret` (value object) | Format `prismrag_<8-char prefix>_<43-char secret>`; generation from a cryptographic RNG (prefix of letters and digits); parse; SHA-256 of the secret, compared in constant time |
| | `EmbedToken` | Resource kind (`assistant`, `agent`, `search_app`) and id, allowed origins, expiry, revocation; only the token's hash is kept |
| | `Scopes` | Constants (`datasets:read`, `datasets:write`, `chat:use`, `agents:run`, `admin`) and implication rules (`*:write` implies `*:read`) |
| Application | `CreateApiKeyCommand` (returns secret once), `RevokeApiKeyCommand`, `ListApiKeysQuery` | A member's own keys in the workspace the request acts in; a user sees and revokes only their own |
| | `IssueEmbedTokenCommand`, `RevokeEmbedTokenCommand`, `ValidateEmbedTokenQuery` | Editors and above issue and revoke; validation checks the seal, the row's hash and workspace, revocation, expiry and the request's `Origin` |
| Infrastructure | `ApiKeyAuthenticationHandler`, `ApiKeyAuthenticator` | Bearer scheme: parse → lookup by prefix → constant-time hash compare → revocation and expiry → the owner still a member → principal with workspace, user, the owner's role, scopes and resource scope; updates last-used at most once per minute |
| | `EmbedTokenAuthenticationHandler`, `DataProtectionEmbedTokenCodec` | Accepts only on `/api/v1/public/*`; the token (`pet_…`) is sealed by the host's Data Protection; the principal has the workspace and the one resource, and no user |
| | `CredentialSchemes` | The default scheme forwards each request: public paths to embed tokens, a bearer key of the platform's form to API keys, the rest to the session cookie. A refusal answers 401 with its code. Requests with a key or a token skip anti-forgery, which guards cookies |
| | `ApiKeysAndEmbedTokens` migration | Tables `api_keys` and `embed_tokens`; the relational schema becomes 1.4. A credential is found by its prefix or id before any workspace scope exists, so both are exempt from row-level security, as `workspace_members` is |
| Endpoints | `/api/v1/api-keys` (GET, POST), `/api/v1/api-keys/{id}` (DELETE) | From a signed-in session only (`auth.session_required` with a key); embed-token endpoints are added with the resources that use them |

**Tests** — `PrismRag.Identity.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ApiKeySecretTests` | Unit | generated format valid · parse round-trip · malformed rejected · prefixes unique across 100,000 generations (statistical) · comparison is constant-time (an inspection of the code: the comparison is the framework's fixed-time one) |
| `ApiKeyTests` | Unit | expired not usable · revoked not usable · scope implication · an embed token admits only its origins |
| `ApiKeyAuthenticationTests` | Component | valid key authenticates with workspace, role and scopes · wrong secret with valid prefix → 401 · malformed or unknown → 401 · revoked → 401 with code `auth.key_revoked` · expired → 401 · a former member's key opens nothing · last-used throttled · no anti-forgery token needed, and no other workspace can be named |
| `ApiKeyEndpointsTests` | Component | create returns secret once; list never returns it · database holds only hash · user can manage only own keys · keys are managed from a session, not with a key · field errors · a non-member's workspace refused · resource scope carried |
| `EmbedTokenTests` | Component | token valid for its resource on public path · rejected on management path · rejected for another resource · origin not in list rejected · expired and revoked rejected · tampered seal rejected · database holds only hash · issue checks its input and needs an editor |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** no usable credential can be read from `api_keys` or `embed_tokens`: the component tests read each table's rows as text and find no secret, and the security suite's "stolen database" test (WP-9.10) runs the same check on a dump.

---

### WP-1.10 — Authorization service and matrix tests

**Requirements:** FR-ID-012, 020…023; NFR-SEC-003; design 07 §3 · **Depends on:** 1.8, 1.9 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Identity.Contracts` | `Permission` (`Read`, `Create`, `Edit`, `Delete`, `ManageIntegrations`, `ManageMembers`, `ViewUsage`, `ManageWorkspace`), `ResourceRef` (workspace, kind, id, owner, sharing scope; `ForWorkspace`), `IShareable` (owner and `SharingScope` of the shared kernel), `PermissionDecision`, `IPermissionService` | Contract of design 07 §3.1: `DecideAsync` (with the key scope the route names), `CanAsync`, `EnsureAsync` (a `Result`), `FilterReadable` |
| `PrismRag.Identity` | `PermissionService` | Evaluation: principal active → membership of the resource's workspace (the key's own, for a key) → key scope and resource scope → role matrix × sharing scope × ownership; returns allow, deny-forbidden or deny-as-not-found. A route that names no key scope admits keys with `admin` only |
| | `RoleMatrix` | Table-driven rules from the product role matrix; the role applies to a resource's owner too |
| | `PermissionService.FilterReadable` | Expression: owner or (scope = Workspace) |
| | Workspace endpoints (change) | Each declares its permission; `POST /workspaces/{id}/leave` for any member |
| `PrismRag.Infrastructure/Api` | `.RequirePermission(permission, scope, resourceKind)`, `.RequireSignedIn(reason)`, `.AllowAnonymousBecause(reason)` | Endpoint metadata (`PermissionEndpoint`, `SignedInEndpoint`, `AnonymousEndpoint`) declaring what each route requires |
| | `PermissionEndpointFilter`, `IResourceRefResolver`, `WorkspaceResourceResolver` | Resolves the `ResourceRef` through the resolver of the route's resource kind (the workspace by default: `{workspaceId}`, or the one the request acts in), calls `DecideAsync`, maps to 403 or 404 |
| | `EndpointSecurityMetadata` | Every route under `/api`, `/openai` and `/mcp` with its requirement, used by tests and documentation; `Undeclared` lists the routes that declare none |
| `PrismRag.Security.Tests` | `SecurityHost`, `AuthorizationMatrixTests` | The API host as production builds it, on PostgreSQL; test cases generated from its routes per role, non-member, anonymous, wrong-scope key and foreign-workspace id |
| | `IsolationSuite`, `IIsolationSeeder` | "Workspace A calls with B's ids" across all routes that name a workspace; a seeder per workspace-owned entity, which the suite requires |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Identity.Tests` | `RoleMatrixTests` | Unit | one data-driven case per cell of the role matrix (action × role × scope × ownership) |
| | `PermissionServiceTests` | Unit | inactive principal denied · non-member denied as not-found · key without scope denied · key resource scope restricts · a key of another workspace finds nothing · private resource invisible to non-owner · workspace-scoped resource readable by viewer, not editable · editor edits but cannot delete others' shared resource · owner/admin deletes and changes sharing · `FilterReadable` returns own private and all workspace-scoped, not others' private |
| `PrismRag.Infrastructure.Tests` | `EndpointSecurityTests` | Unit | the filter runs the handler only when allowed, answers 403 or 404 otherwise, asks about the route's workspace · a malformed workspace is a 404 · the resolver falls back to the acting workspace · a missing resolver fails loudly · a route without security metadata is found |
| `PrismRag.Api.Tests` | `SkeletonHostTests.EndpointMetadata__every_api_route_of_the_host__declares_what_it_requires` | Component | every mapped route of the host declares a permission, a signed-in requirement or anonymity with a reason |
| `PrismRag.Security.Tests` | `AuthorizationMatrixTests` | Security | generated: every route × principal kind returns the status the metadata predicts · signed-in routes refuse anonymous callers · anonymous routes admit them · a route without security metadata fails the suite |
| | `IsolationSuiteTests` | Security | generated: every route that names a workspace, called from A with B's ids, returns 404/403 and no B data in the body · every workspace-owned entity has a seeder, and one without is found |

**Coverage:** core thresholds; `RoleMatrix` 100 % branch · **Verify:** `test-unit`, `test-component`, `test-security`

**Done when:** adding an endpoint without security metadata, or a workspace-owned resource without an isolation seeder, fails the build.

---

### WP-1.11 — API conventions and Platform module

**Requirements:** FR-API-001…006; FR-ID-040; FR-ADM-003, 008; design 07 §1, §6 · **Depends on:** 1.3, 1.10 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Infrastructure/Api` | `IEndpointModule`, `EndpointModuleExtensions` (`AddEndpointModule`, `MapPrismRagEndpoints`, `MapApiGroup`) | Each module registers its routes; the API host maps every registered module; groups under `/api/v1` with the module's tag |
| | `RequestProtection.Protected()` | HTTPS outside development and the anti-forgery token on state-changing cookie requests, for every module's groups (moved from the Identity module) |
| | `ValidationEndpointFilter<T>`, `.WithValidation<TBuilder, T>()` | Runs the body's FluentValidation validator; 400 problem with per-field errors. Unknown JSON properties are refused by the host's serializer settings |
| | `ProblemMapping` (`ToProblem`, `ToHttpResult`), `ErrorCodeCatalog`, `ApiErrorCodes` | `Result<T>` → typed results; `Error` → RFC 9457 with `code`, `errors`, `traceId`; every stable code of the product, for the description: `ErrorCodeCatalog.Of(host)` reads the host's product assemblies, those it references and the plugins compiled into it, loading them, so that the list does not depend on which assemblies happen to be loaded (D-R1-31) |
| | `IdempotencyEndpointFilter`, `IIdempotencyStore`, `PostgresIdempotencyStore`, `.WithIdempotency()` | `Idempotency-Key` on a POST: the request's arguments hashed and its answer kept for 24 h in `idempotency_records`; same key + different request → 422; a repeat while the first runs → 409; a failed request gives its key back |
| | `EntityTags`, `IfMatchEndpointFilter`, `.RequireIfMatch()` | Entity tag from the concurrency token; a missing `If-Match` → 428, a stale one → 412 (by the handler, which knows the current token) |
| | `PageRequest`, `Page<T>`, `Cursors` | Binding of `limit` (capped at 200), `cursor`, `sort`, `filter[…]`, `includeTotal`; envelope with `nextCursor`; keyset paging on a time-ordered id |
| | `RateLimitingMiddleware`, `ApiSettings`, `EndpointClass`, `.InClass()` | A fixed window of a minute per route class (authentication per client address, management per credential, public embed per token and address), the limit read from the runtime settings so that a change applies at once; 429 with `Retry-After` |
| | `RequestLimitsMiddleware` | Per-class body size limits; 413 before the body is read |
| | `EventStreams`, `ServerSentEvent` | Server-sent events with heartbeat and `Last-Event-ID` (used from Phase 4) |
| | `AuditEndpointFilter`, `.Audited(action, targetKind, targetRouteValue)` | Writes an audit record for every call of a route marked auditable, with the outcome from the answer's status |
| | `PlatformAdminEndpoint`, `.RequirePlatformAdmin(reason)` | The security declaration of a platform-administration route |
| `PrismRag.Api` | `PrismRagOpenApiTransformer` | Security schemes, the problem schema and the list of error codes in `x-error-codes` |
| Module `Platform` | `SettingKey<T>`, `ISettings` (contract), `SettingsService`, `SettingsChangeListener` | Typed runtime settings with scope (platform, workspace), cache and a change notification (`prismrag_settings`) that every host listens to |
| | `AuditRecord`, `IAuditLog` (contract), `AuditLogWriter`, `AuditLogReader` | Append-only with hash chain under an advisory lock; partitioned table with a default partition; filter, export and verification |
| | `IOperationTracker` (contract), `OperationTracker` | Long-running operation resource and progress updates, in the workspace it was started in |
| | `PlatformEndpointModule` | `/api/v1/operations/{id}`, `/api/v1/admin/settings` (list, set), `/api/v1/admin/audit` (list, export, verify), `/api/v1/system/info` moved here |
| `PrismRag.Infrastructure.Migrations.Postgres` | Platform `Initial` and infrastructure `Idempotency` migrations | `platform_settings`, `workspace_settings`, `operations`, `audit_events`; `idempotency_records`; the relational schema becomes 1.5 |
| `openapi/v1.json`, `@prismrag/client` | The committed description and the client's generated types | `./build.ps1 openapi-check` generates the description from the host and fails on a breaking change; `-Update` writes both |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Infrastructure.Tests` | `ProblemDetailsMapperTests` | Unit | each error kind → status, code, title · validation errors grouped · the product's codes catalogued |
| | `IdempotencyFilterTests` | Component | repeat with same key and body returns stored response without re-executing · same key different body → 422 · no key executes normally · a failed request gives its key back · concurrent duplicates execute once |
| | `ETagTests` | Component | GET returns entity tag · matching `If-Match` updates · stale → 412 · missing where required → 428 |
| | `CursorPaginationTests` | Component | pages cover all items without overlap under concurrent inserts · invalid cursor → 400 · limit capped at 200 · sort and filter binding |
| | `RateLimitingTests` | Component | exceeding limit → 429 with `Retry-After` · partitions independent · limits change at run time through settings · authentication limited per address · body over the limit → 413 |
| | `ValidationFilterTests`, `EventStreamTests` | Component | invalid body → 400 with fields · unknown JSON property rejected · events, heartbeats and `Last-Event-ID` |
| `PrismRag.Platform.Tests` | `SettingsTests` | Component | get default · set and get · workspace scope overrides platform · change event invalidates cache on another instance (two hosts in-process) · invalid value rejected by validator |
| | `AuditLogTests` | Component | append writes hash chain · tampering detected by verification · filter and export · append-only (update/delete rejected by trigger) |
| | `OperationTrackerTests` | Component | create → progress → complete · failure records problem · visible only in its workspace |
| `PrismRag.Api.Tests` | `OpenApiDocumentTests` | Component | document generates · contains security schemes and problem schema · every error code constant of the host and its compiled-in plugins is listed, a plugin's whether or not an earlier test loaded its assembly · snapshot equals `openapi/v1.json` |
| `PrismRag.Security.Tests` | `AuditTrailTests`; `AuthorizationMatrixTests` (change) | Security | sign-in, key creation, membership change and settings change each produce one audit record · platform-administration routes admit administrators only |

**Coverage:** core thresholds for Platform; default for API infrastructure · **Verify:** `test-unit`, `test-component`, `test-security`, `openapi-check`

**Done when:** `openapi/v1.json` is committed and the breaking-change check runs in CI; sign-in, key creation, membership change and settings change each produce one audit record.

---

### WP-1.12 — Client libraries, CLI skeleton and web shell

**Requirements:** FR-API-030, 031 (part); FR-ID-041; FR-ADM-013 (English) · **Depends on:** 1.11 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Client` (.NET) | Generated client (`Generated/`) | Produced by Kiota from `openapi/v1.json` by `./build.ps1 openapi-check -Update`, which regenerates it whenever the description changes, and committed; `openapi-check` regenerates it from the committed description and fails on any difference. Its public surface is guarded by the description's breaking-change check, so the public-API baseline covers only the hand-written types |
| | `PrismRagClient`, `PrismRagClientOptions`, `Problems` | Factory with API-key or cookie authentication (the client keeps the cookies itself, over any transport, and fetches the anti-forgery token again when the session changes), the workspace header (switchable after signing in), Kiota's retry handler; `V1` as the entry to the management API; a failure surfaces as the generated `Problem` exception, which `Describe()` puts in one line with its code, field messages and trace id |
| | `ServerSentEventReader`, `StreamExtensions` | `IAsyncEnumerable<ServerEvent>` with reconnect using `Last-Event-ID` |
| `@prismrag/client` (TypeScript) | `schema.d.ts` | Generated by `openapi-typescript` from `openapi/v1.json`; `check` script fails CI on drift |
| | `createPrismRagClient(options)` | `openapi-fetch` client with base URL, credentials mode (cookie) or API key, workspace header, anti-forgery header on state-changing requests, and a middleware that turns problem-details responses into a typed `ApiError` (`status`, `code`, `errors`, `traceId`) |
| | `streamEvents(request, options)` | Async iterator over typed server-sent events built on `fetch` and `eventsource-parser`; reconnects with `Last-Event-ID`; aborts through `AbortSignal` |
| `PrismRag.Cli` | `Program`, command tree | `auth login|logout|status`, `workspace list|use`, `key list|create|revoke`, `admin bootstrap|migrate|status|config explain`; profiles in `profiles.json` in the user configuration directory (`PRISMRAG_CONFIG_DIR` overrides it), with the API key or the session cookies, readable by its owner only; the profile signed in last is the current one; `--output table|json`, results on standard output and guidance on standard error; `admin migrate` starts the migrator, `admin config explain` layers the configuration files and environment of a host in a folder, masking secrets |
| `prismrag-web/src/app` | App shell | `main.tsx`, providers (query client, Fluent theme, localisation, session), router with lazy feature routes and guard loaders, layout and navigation, error boundary, toaster, theme switch |
| `prismrag-web/src/api` | API hooks | `useSession`, query-key factory, `useApiQuery` / `useApiMutation` wrappers that map `ApiError` to form errors and toasts; hooks for workspaces, members, invitations and API keys |
| `prismrag-web/src/components` | First shared components | `SchemaForm` (the flat subset: string, number, boolean, enum and secret fields, rendered with Fluent controls; the JSON-Schema form library takes over in WP-2.9), `ConfirmDialog`, `DataGrid`, `EmptyState`, `ErrorState`, `CopyField` |
| `prismrag-web/src/features/auth`, `…/settings` | Pages | Sign in, register, bootstrap, forgot/reset password, accept invitation; profile, members and invitations, API keys, workspace switcher |
| `prismrag-web/src/i18n` | Localisation setup | `i18next` initialisation, English resources per feature, pseudo-locale for tests |
| `prismrag-web/src/test` | Web test kit | `renderWithProviders`, Mock Service Worker server and typed handlers, scripted event-stream helper, accessibility assertion helper |
| `PrismRag.Api` | Static web assets | Serves the built React client from `wwwroot/` with long-lived caching for hashed assets; fallback routing to `index.html` for client routes, never for `/api`, `/openai`, `/mcp` or `/openapi`; content security policy headers with a per-response style nonce, which the entry page passes to the client's style renderer in a meta tag |
| `PrismRag.Testing.ApiHost` (tests) | `ApiTestHost` | The API host as production builds it, with the in-memory plugin and a migrated database of its own, on a test server or on a port of the machine; used by the client, CLI and browser tests |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Client.Tests` | `ServerSentEventReaderTests` | Unit | parses id/event/data · multi-line data · comment heartbeat ignored · reconnect sends `Last-Event-ID` · cancellation stops reading |
| | `ClientAuthTests` | Component | API-key header sent · workspace header sent · 401 surfaces as typed exception with problem details · a session signs in with the anti-forgery token and resumes from its cookies · a validation failure carries the messages by field |
| `PrismRag.Cli.Tests` | `CommandTreeTests` | Unit | every command parses its options · `--output json` emits valid JSON · missing profile gives guidance |
| | `CliEndToEndTests` | Component | `admin bootstrap` → `auth login` → `key create` → `key list` against the API host on a test server (`ApiTestHost`) · a key signs a second profile in, and stops when revoked · workspaces, status and sign-out |
| `@prismrag/client` (Vitest) | `ClientTests` | Unit | workspace header attached · anti-forgery header on POST, PUT, PATCH and DELETE only · problem details mapped to `ApiError` with field errors · network failure surfaces as a typed error |
| | `StreamEventsTests` | Unit | parses id/event/data · multi-line data · heartbeat comments ignored · reconnect sends `Last-Event-ID` · abort stops reading · malformed event skipped with a warning |
| | `SchemaDriftTests` | Unit | `check` fails when `schema.d.ts` differs from the committed description (run against a modified copy) |
| `prismrag-web` (Vitest) | `SignInPageTests`, `ApiKeysPageTests`, `MembersPageTests`, `WorkspaceSwitcherTests` | Unit (Vitest) | renders states (idle, busy, error) · validation messages · success navigates · secret shown once with copy · confirm dialog before revoke · no accessibility violations |
| | `SchemaFormTests` | Unit | renders string, number, boolean, enum, secret fields · required validation · emits model · secret field is write-only |
| | `RouterGuardTests` | Unit | unauthenticated user redirected to sign-in · admin route hidden without the platform-admin flag · feature route hidden when its flag is off |
| | `WebUsesPublicApiTests` | Unit | the repository's lint configuration rejects fixture source in a feature folder that calls `fetch` (directly, through `window` or `globalThis`) or `XMLHttpRequest`, or imports another feature (by alias or relative path), and accepts one that uses the client hooks |
| | `StyleNonceTests` | Unit | every style element carries the entry page's nonce · none when the page did not come from the API host |
| `PrismRag.Api.Tests` | `StaticClientTests` | Component | client route falls back to `index.html` · API route never falls back · hashed assets get immutable caching, `index.html` does not · content security policy header present with a nonce |
| `PrismRag.UI.E2E` | `ShellJourneyTests` | UI | bootstrap → sign in → create key → switch workspace → invite member, against the API host on a port serving the production build · accessibility audit (WCAG 2.2 AA) on each page · no style refused by the content security policy · an address without a session goes to sign-in and back |

**Coverage:** web group thresholds; .NET client default · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 1 of this phase is demonstrable in a browser and from the CLI; both generated clients build from the committed description in CI, and the drift check fails on a seeded difference.
