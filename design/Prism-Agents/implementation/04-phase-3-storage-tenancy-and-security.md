# Phase 3 — Storage, tenancy and security

**Goal.** Durable storage on PostgreSQL with tenant isolation in layers, and the security services that every later phase relies on: authorisation, secrets, the audit chain, redaction and encryption of content, and the life of a tenant from creation to deletion.

**Milestone.** M3 — Tenant-safe at rest.

**Effort.** 16.5 engineer-weeks in 11 work packages.

**Entry criteria.** Phase 1 work packages 1.3, 1.6 and 1.13 are complete. Work package 0.8 has delivered the extraction record for the audit chain.

**Exit criteria.**

1. `TCK-STORE` passes on PostgreSQL 15, 16, 17 and 18, and still passes in memory.
2. `TCK-TENANCY` passes on the schema `prism_agents`: with the application role, no query returns or changes another tenant's row, with or without a correct `WHERE` clause.
3. The audit chain of a tenant is verified by `prism-agents audit verify` and by a verifier that shares no code with the writer, and a changed record is detected.
4. A deleted tenant leaves no row, file or key in any table of `prism_agents`, proved by `DeletionCompletenessTests`.
5. A step on the PostgreSQL stores stays within the time budget of [design 02](../design/02-domain-and-data-design.md), section 12.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 3.1 | The PostgreSQL schema, migrations and roles | L | 1.3 |
| 3.2 | The PostgreSQL stores | XL | 3.1 |
| 3.3 | Tenants: resolution, settings and the narrowing rule | M | 1.6 |
| 3.4 | Quotas and admission under contention | M | 3.2, 3.3 |
| 3.5 | The tenant isolation suite | M | 3.2 |
| 3.6 | Authorisation and permissions | M | 1.13 |
| 3.7 | Secrets | S | 0.3 |
| 3.8 | The audit trail | L | 3.2, 0.8 |
| 3.9 | Redaction and encryption of content | L | 3.2 |
| 3.10 | A tenant's life: retention, deletion and export | L | 3.2, 3.8, PW-ERASE |
| 3.11 | The command-line tool: migrate, audit, retention, configuration | M | 3.1, 3.8 |

---

### WP-3.1 — The PostgreSQL schema, migrations and roles

**Requirements:** STO-4, STO-6, TEN-4; design 02 §4, §7, §8 · **Depends on:** WP-1.3 · **Size:** L

**Code** — `src/Prism.Agents.Stores.PostgreSql` (`Prism.Agents.Stores.PostgreSql`)

| Item | Responsibility |
|---|---|
| `Migrations/0001_*.sql` … | Embedded SQL scripts, numbered and immutable once released (ADR-008). The first set creates the schema `prism_agents` and the tables of design 02 §4: `tenants`, `tenant_settings`, `tenant_quotas`, `quota_usage`, `agent_versions`, `sessions`, `session_messages`, `runs`, `run_steps`, `run_tool_calls`, `run_context_items`, `audit_records`, `audit_heads`, `files`, `file_chunks`, `operations`, `schema_info` |
| Row-level security | Every table with a `tenant_id` has row-level security enabled and forced, with four policies (select, insert, update, delete) that compare `tenant_id` with the session setting the stores set per transaction. Rule 5 of the plan: the policies are in the same migration as the table |
| Roles | `prism_agents_owner` owns the schema and runs migrations. `prism_agents_app` has data privileges only, cannot bypass row-level security, and cannot change the schema |
| `MigrationRunner` | Applies pending scripts in order inside a transaction each, under an advisory lock, and records each in `schema_info` with its checksum. A script whose checksum differs from the recorded one stops the run |
| `SchemaGuard` | At start-up: refuses to run on a schema older than the code needs or newer than it understands, and on a connection whose role can bypass row-level security |
| `PostgreSqlStoreOptions` | Connection string or data source, schema name, command timeout, the supported server versions (15 to 18); validated at start-up |

No table for usage records exists here: the ledger is in Prism Gateway's schema `prism_gateway`.

**Tests** — `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.Stores.PostgreSql.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `MigrationTests` | Integration | an empty database reaches the current version · running twice changes nothing · two runners at once apply each script once · a changed script is detected · each supported PostgreSQL version |
| `SchemaGuardTests` | Integration | an old schema refuses start-up and names the command to run · a newer schema refuses · a matching schema starts |
| `DatabaseRoleTests` | Integration | the application role cannot create, alter or drop · it cannot disable row-level security · start-up refuses a superuser or a role with `BYPASSRLS` |
| `SchemaTenantColumnTests` | Integration | every table except the listed global ones has a `tenant_id` that is not null and leads its primary key (adds the SQL half to WP-1.3) |
| `RowLevelSecurityTests` | Integration | every table with a `tenant_id` has row-level security forced and four policies · with no tenant set, a query returns nothing and an insert fails |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-conformance -Integration`

**Done when:** a database is created from nothing by one command; the application role cannot weaken isolation; the catalogue query that lists tables without forced row-level security returns none.

*Revised 2026-12-23 (WP-3.1; STATUS.md, section 4):* as built. The scripts are named as design 02, section 8 names them (`Migrations/V0001__baseline.sql`). `MigrationRunner` is a static class over an owner's connection string (no driver type in its signature): it creates the two roles when they are missing, then runs each pending script as `prism_agents_owner` (`SET LOCAL ROLE`), so that the role owns every object, in a transaction that also records the script's checksum in `schema_history` (a table beside `schema_info`) and moves `schema_info`; then it keeps the monthly partitions of `audit_records` 24 months ahead. The one command is `MigrationRunner.MigrateAsync`, which `prism-agents migrate` (WP-3.11) calls. The writes of design 02, section 6 are functions of the schema, run with the caller's rights, so that each is one round trip. `tenants` is keyed by `tenant_id`, so one policy shape fits every table; `tenant_quotas` and `quota_usage` have no period, since tokens and cost are Prism Gateway's (D14); `agent_versions.definition` is `json`, which keeps the text its hash was made from; `files` has no foreign key to `runs` or `sessions`, because a file may be written before its run, and the run and session stores delete a run's files. `SchemaGuard` also refuses a login that is a member of `prism_agents_owner`, checks the server's major version against `MinServerVersion` and `MaxServerVersion`, and runs in the host's first phase of start, before the engine's own check writes the default tenant. `PostgreSqlStoreOptions` has no schema name: `prism_agents` is part of the policies, the roles and the suite's contract. The integration tests are in `tests/Prism.Agents.IntegrationTests`; `tests/Prism.Agents.Stores.PostgreSql.Tests` holds the unit tests (`OptionsValidationTests`, `MigrationScriptTests`, `SchemaVersionTests` and the store's internals).

---

### WP-3.2 — The PostgreSQL stores

**Requirements:** STO-2, STO-5, AGT-13, TEN-12, NFR-PERF-4; design 02 §3, §6, §7, §12 · **Depends on:** WP-3.1 · **Size:** XL

**Code** — `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `TenantSession` | Opens a connection from the tenant's data source, begins a transaction, sets the tenant for row-level security with a transaction-local setting, and hands out commands. The only way a store reaches the database |
| `ITenantConnectionResolver`, `DefaultTenantConnectionResolver` | Maps a tenant to an `NpgsqlDataSource`: one shared database by default, a database per tenant where configured (TEN-12). Data sources are cached and disposed with the host |
| `PostgreSqlRunStore`, `PostgreSqlStepJournal`, `PostgreSqlSessionStore`, `PostgreSqlTenantStore` | The stores of WP-1.3 on SQL. Hand-written SQL with parameters, no object-relational mapper. `WHERE tenant_id = …` is always written, with row-level security as the second layer |
| The step commit | One statement: `UPDATE runs … WHERE next_step = @expected` with the step's rows in the same transaction; zero rows updated is read as `AlreadyCommitted` or `Superseded` by reading the step (design 02 §6) |
| `PostgreSqlManagementReader` | `IManagementReader` for `ManagementScope` and `SystemScope`: cross-tenant reads under a separate, audited path, never through the application's default session |
| `UsePostgreSqlStores` | The composition extension; replaces the in-memory stores |
| Time budget instrumentation | A counter of round trips and a histogram of store time per step, for the budget of design 02 §12 |

**Tests** — `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.Benchmarks`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-STORE` on PostgreSQL (`PostgreSqlRunStoreConformance` and the others) | Conformance | the whole suite of WP-1.3, on each supported server version |
| `StepCommitTests` | Integration | two connections commit the same step: exactly one wins · the loser reads `Superseded` · a commit repeated after a lost acknowledgement is `AlreadyCommitted` (adds to WP-1.3) |
| `RunReaderTests` | Integration | listing and paging on a table of many runs use the intended indexes (asserted from the plan) · filters of WP-1.13 on SQL |
| `TenantDatabaseResolverTests` | Integration | two tenants on two databases: each run's rows are in its own · a tenant with no mapping is refused · a data source is reused, not recreated per call |
| `ReferenceDeploymentStepBenchmark` | Perf | the store time and the number of round trips of one step, against the budget of design 02 §12 |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-conformance -Integration`, `bench`

**Done when:** exit criteria 1 and 5 hold; no store method takes a connection from anywhere but `TenantSession`; every query of a store appears in a reviewed list with its index.

*Revised 2026-12-23 (WP-3.2; STATUS.md, section 4):* as built. The composition extension is `AddPostgreSqlStores`, the name designs 03 and 08 use. `ITenantConnectionResolver` returns a `DbDataSource`, not an `NpgsqlDataSource`, because no public signature may use a driver's type (PLT-2, `FrameworkAbstractionRuleTests`); the stores need it to be Npgsql's, and `RequireTenantDatabase` refuses a tenant with no database of its own. The stores are internal and reached through `PostgreSqlStores` and the interfaces, so that no other public type accepts a `ManagementScope` (TEN-14). Beyond the four stores of the table, the package has the audit store (one chain per tenant with the hash of design 09, section 8.2; anchors, export and the independent verifier are WP-3.8's), the file store (chunks of 256 KiB as rows; the limits are WP-6.4's) and the agent-version store, so that `TCK-STORE` passes whole. The step commit is the function `prism_agents.commit_step`, which locks the run's row and tells `AlreadyCommitted` from `Superseded` by the step's writer, in one round trip. The time budget's instruments count round trips and store time per operation (`prism.agents.store.round_trips`, `prism.agents.store.duration`, meter `Prism.Agents.Stores.PostgreSql`, one per set of stores), from which a step's total is the sum. `RunReaderTests` asks the server for its plan of the stores' own list statements, and so is in `tests/Prism.Agents.Stores.PostgreSql.Tests`, the project that sees them; the filters of WP-1.13 wait for it. `ReferenceDeploymentStepBenchmark` is a perf test in `tests/Prism.Agents.IntegrationTests` (there is no `Prism.Agents.Benchmarks` yet), whose budget is judged only where `PRISM_AGENTS_REFERENCE_DEPLOYMENT=1` (WP-9.1). The reviewed list is [records/wp-3.2-store-queries.md](records/wp-3.2-store-queries.md).

---

### WP-3.3 — Tenants: resolution, settings and the narrowing rule

**Requirements:** TEN-1, TEN-2, TEN-5, TEN-13, GWY-5; design 09 §1, §2 · **Depends on:** WP-1.6 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Tenancy`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `TenantResolutionContext`, `ITenantResolver` | Resolution from a request: `SingleTenant()`, `FromHeader`, and the host's own. The resolved tenant is fixed for the run and travels as an argument |
| `TenantSettings` | A tenant's settings: limits, allowed tools and MCP servers, sandbox policy, approval overrides, retention, the Prism-RAG connection. Model credentials and permitted models are not here: they are Prism Gateway's tenant settings (GWY-5) |
| `SettingsNarrowing` | A tenant's setting may narrow the deployment's and never widen it. A wider value is refused when written, with `settings.exceeds_deployment`, and is clamped and reported when it is found at read |
| `TenantSettingsProvider` | Reads settings with a short cache keyed by `settings_version`; a change is seen within the reload interval with no restart (TEN-13) |
| `ITenantAdministration` (first members) | Create a tenant, read and write its settings. The life-cycle members are WP-3.10 |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TenantResolutionTests` | Component | each resolver · an unresolved tenant refuses the operation and is audited as `tenant.unresolved` · a tenant cannot be changed within a run (adds to WP-1.6) |
| `TenantSettingsTests` | Component | read and write · a write records who and when · each setting takes effect in the component that reads it |
| `SettingsNarrowingTests` | Unit | for each setting: narrower is accepted, equal is accepted, wider is refused · a stored value that became wider than a lowered deployment value is clamped and reported |
| `TenantSettingsReloadTests` | Component | a changed setting applies to the next run without a restart · a run in flight keeps the settings it started with |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** no tenant setting can exceed the deployment's; a settings change needs no restart; every component that reads a setting names the tenant.

*Revised 2026-12-23 (STATUS.md, section 4):* `TenantSettings` holds the members that have a reader and a narrowing rule now: `LimitCeiling`, `Tools` (`ToolPolicy`, narrowed to the new deployment section `Prism:Agents:Tools`, whose default `MaxRisk` of `Destructive` sets no limit of the tenant's own), `CaptureContent` (against `Prism:Agents:Telemetry:CaptureContent`) and `Sandbox` (`SandboxPolicy`, WP-6.1); MCP servers, guardrails, approval overrides, retention, hosted tools and the Prism-RAG connection join with WP-2.7, WP-2.8, WP-4.9, WP-3.10, WP-6.10 and WP-5.5. `SettingsNarrowing` and `TenantSettingsProvider` are internal; the provider reads the tenant's record on every call (so status and current version are never stale) and caches one version's effective settings for `Prism:Agents:Tenancy:SettingsCacheExpiry` (30 s), so no change notification is needed. `ITenantAdministration` has `CreateAsync`, `ReadSettingsAsync` and `UpdateSettingsAsync`, each with the caller; its permission check is WP-3.6's. `FromHeader` reads `TenantResolutionContext.Headers`, filled from the new `RunRequest.Headers`. An unresolved call is audited in the chain of the reserved tenant `TenantId.System` (`$system`, design 09 §8.2), which no resolver can answer.

---

### WP-3.4 — Quotas and admission under contention

**Requirements:** TEN-6, FLW-8, GWY-6, NFR-SCL-3; design 09 §3 · **Depends on:** WP-3.2, WP-3.3 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Tenancy`), `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `ConcurrentRunQuota` | The one quota Prism-Agents owns: the number of a tenant's runs in flight. Taken at admission and released when the run ends, in `tenant_quotas` and `quota_usage`, with a single conditional statement so that two starts cannot both take the last slot |
| `QuotaReconciler` | Releases slots of runs that ended without releasing (a crash between the two writes), from the run records |
| Gateway quotas | Quotas for tokens and cost are Prism Gateway's (GWY-6). A `QuotaExceededException` from the gateway ends the run with `QuotaExhausted`; at admission, a tenant already over its quota is refused before a run exists |
| Fair admission | When the host limits concurrency (FLW-8), admission does not let one tenant's queue starve another's: per-tenant limits are applied before the global one |
| Defaults | `Prism:Agents:Quotas:Default*`; a warning metric at the configured fraction of a quota |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.Benchmarks`

| Test class | Tier | Cases |
|---|---|---|
| `TenantQuotaTests` | Integration | the quota admits up to its limit and refuses the next with `quota.exceeded` · a finished run frees a slot · one hundred concurrent starts at a limit of ten admit exactly ten · a crashed run's slot is reclaimed · a gateway quota failure ends the run with `QuotaExhausted` and is audited |
| `TenantFairnessLoadTests` | Perf | one tenant at saturation does not raise another tenant's admission latency beyond the budget of NFR-SCL-3 |

**Coverage:** core thresholds; mutation score at least 70% for the quota code · **Verify:** `test-integration`, `bench`

**Done when:** the concurrent-run quota holds under contention on PostgreSQL; no code of Prism-Agents counts tokens or cost against a quota.

*Revised 2026-12-23 (WP-3.4; STATUS.md, section 4):* `ConcurrentRunQuota` is internal to `Prism.Agents.Tenancy` and applies the limit at admission; the slot is taken by `prism_agents.create_run` and released, on a park as on an end, by the trigger `runs_concurrent_count` in the transaction that changes the run, not by `commit_step` and `ProjectAsync` themselves; `QuotaReconciler` is in the PostgreSQL package (`PostgreSqlStores.Quotas`), since the in-memory store counts under its lock and cannot drift. The settings are `Prism:Agents:Quotas:DefaultConcurrentRuns` and `WarningFraction`. Fair admission needs no code: no run host of this release has a global limit, and the per-tenant quota is applied at admission, before any host. A gateway quota that runs out ends the run with `QuotaExhausted` (WP-1.4's mapping); its audit record joins with WP-3.8. `TenantFairnessLoadTests` is in `tests/Prism.Agents.IntegrationTests` with the other perf tests, its budget judged only on the reference deployment.

---

### WP-3.5 — The tenant isolation suite

**Requirements:** TEN-11, TEN-3, TEN-7, MEM-7; design 09 §4 · **Depends on:** WP-3.2 · **Size:** M

**Code** — `src/Prism.Agents.Conformance` (`Prism.Agents.Conformance.Tenancy`)

| Type | Responsibility |
|---|---|
| `TenancyConformance` (`TCK-TENANCY`) | The suite of design 09 §4, parameterised by a schema and a description of its tables, so that WP-4.12 can run it on `prism_workflow` |
| `TwoTenantFixture` on PostgreSQL | Seeds two tenants with a row in every table |
| `CrossTenantProbe` | For every table and every store method: reads, updates and deletes with tenant A's session and tenant B's identifiers, and with raw SQL that omits the `WHERE` clause |
| `IsolationLayerReport` | States, for each of the six layers of design 09 §4, the test that proves it |

**Tests** — `tests/Prism.Agents.SecurityTests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-TENANCY` on `prism_agents` | Conformance, Security | every table: no cross-tenant read, update or delete through a store · none through raw SQL under the application role · an insert for another tenant fails · a new table without policies fails the suite · sessions and memory of one tenant are invisible to another (MEM-7) |
| `TenantArgumentRuleTests` | Unit | adds the PostgreSQL stores to the rule of WP-0.4 |
| `TenantResourceIsolationTests` | Integration | connections, cached settings and cached clients are keyed by tenant (adds to WP-2.7) |

**Coverage:** n/a for the suite · **Verify:** `test-security`, `test-conformance -Integration`

**Done when:** exit criterion 2 holds; the suite fails when a table is added without its policies, which is proved by a self-test.

*Revised 2026-12-23 (WP-3.5; STATUS.md, section 4):* as built, in the namespace `Prism.Agents.Conformance.Isolation`: `Tenancy` would hide `Prism.Agents.Tenancy` from the kit's code that names it relatively. `TCK-TENANCY` has two halves. `TenancyConformance` is the database half, over any `DbConnection` (so the kit names no driver) and a `TenancySchema` (the schema and its global tables), for WP-4.12 to run on `prism_workflow`; with `SchemaInspector`. `StoreTenancyConformanceTests<TFixture>` is the cross-tenant probe through every member of every store interface, over the same `IStoreFixture` as `TCK-STORE`, so the in-memory stores pass it too; with `TwoTenantSeed`. `IsolationLayerReport` names, for each layer, test classes that `IsolationLayerReportTests` finds. The tests are in `tests/Prism.Agents.IntegrationTests` with the traits `Conformance` and `Security` (`PostgreSqlTenancyConformance`, `TenancyConformanceSelfTests`, `PostgreSqlStoreTenancyConformance`) rather than in a `tests/Prism.Agents.SecurityTests` of their own, which `build.ps1 test-security` reads by trait. The rule of WP-0.4 for the PostgreSQL stores is `PostgreSqlStoreRuleTests` beside `TenantArgumentRuleTests`. `TenantResourceIsolationTests` proves the connections; cached settings (WP-3.3), clients (WP-2.7, WP-5.5) and sandboxes (WP-6.3) join it. MEM-7's memory waits for the memory providers of WP-5.4.

---

### WP-3.6 — Authorisation and permissions

**Requirements:** SEC-10, SEC-6, TEN-14; design 09 §6 · **Depends on:** WP-1.13 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Security`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `IPermissionAuthorizer` | The host's decision: may this caller do this, on this resource, in this tenant. No default allows: `AuthorizeAllForDevelopment()` must be chosen and is refused in production |
| `Permissions` | The catalogue of design 09 §6 as constants: `runs.start`, `runs.read`, `runs.read_content`, `runs.read_all_tenants`, `runs.cancel`, `runs.suspend`, `runs.answer`, `approvals.decide`, `sessions.continue_any`, `settings.read`, `settings.write`, `policy.write`, `tenants.manage`, `tenants.export`, `audit.read`, `audit.export` |
| `AuthorizationGate` | Called by `IAgentRunner`, `IRunReader`, `IRunControl`, `IAuditReader` and `ITenantAdministration` before they act. A refusal throws `PermissionDeniedException` and is audited as `authorization.refused`. An authoriser that throws refuses |
| Cross-tenant rule | A permission that spans tenants (`runs.read_all_tenants`) is granted only to a caller in the system scope and is used only through `IManagementReader` |
| Session rule | Continuing a session needs to be its user, or `sessions.continue_any` |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AuthorizationMatrixTests` | Component | for every public operation and every permission: allowed with it, refused without it · the matrix is a committed table that the test reads, so an operation with no row fails · a refusal reveals nothing about the resource |
| `ManagementScopeTests` | Component | cross-tenant reads need the system scope · they are audited · they are not reachable from the run path (adds to WP-0.4) |
| `RunPrincipalTests` | Component | a tool's permission is checked against the run's user, not the caller of the API (adds to WP-2.1) |
| `FailClosedTests` | Component | an authoriser that throws or times out refuses (adds to the class) |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** every public operation has a row in the authorisation matrix; nothing is allowed when no authoriser is configured.

*Revised 2026-12-23 (WP-1.13):* `IPermissionAuthorizer`, `Permissions`, `ResourceRef`, the internal `AuthorizationGate` and the default `DenyAllAuthorizer` exist, built with WP-1.13 for `IRunReader` and `IRunControl` (STATUS.md, section 3, the record of WP-1.12, WP-1.13 and WP-3.4). This work package adds `AuthorizeAllForDevelopment()`, the matrix, the gate in `ITenantAdministration` and the audit reader, the cross-tenant and session rules, and the start-up sweep of `host.lost`.

*Revised 2026-12-24 (WP-3.6; STATUS.md, section 4):* as built. The gate is not called by `IAgentRunner`, which is the host's own code (design 09, section 6); the runner's one permission is the session rule, which WP-5.1 built. The matrix is [WP-3.6's record](records/wp-3.6-authorization-matrix.md), which `AuthorizationMatrixTests` reads. The cross-tenant reads are `IRunReader.ListAcrossTenantsAsync` and `ITenantAdministration.ListTenantsAsync`, behind `runs.read_all_tenants` asked in the system scope; `ManagementScope` is made through `ManagementScopeIssuer`. The tests are in `tests/Prism.Agents.Tests/Authorization` (`AuthorizationMatrixTests`, `ManagementScopeTests`, `FailClosedTests`' part) and `ToolCalls/RunPrincipalTests`; the start-up sweep is `HostLostSweep` (`HostLostSweepTests`).

---

### WP-3.7 — Secrets

**Requirements:** SEC-4, SEC-12; design 09 §7 · **Depends on:** WP-0.3 · **Size:** S

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Security`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `ISecretProvider` | Resolves a `SecretReference` for a tenant. The same interface that Prism Gateway uses, so that a host registers one provider for both |
| `SecretReference` | A name, never a value; what configuration, tenant settings and registrations hold |
| `SecretValue` | Holds a secret in memory: `Reveal` is the only way to read it, `ToString` and serialisation yield a mask, and it is cleared on disposal |
| `SecretCache` | Keeps a resolved secret no longer than `Prism:Agents:Secrets:MaxAge`, keyed by tenant and reference |
| `ConfigurationSecretProvider` | A development provider over configuration; refused in production |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `SecretValueTests` | Unit | `ToString`, JSON and logging yield the mask · `Reveal` returns the value · disposal clears it |
| `SecretRotationTests` | Component | a new value is seen after the maximum age · one tenant's secret is not returned for another (adds to WP-2.7) |
| `SecretCaptureTests` | Security | a known secret, used by a tool, an MCP server and the knowledge connection, is searched for in every log line, event, journal row, audit record, trace attribute and error of a run: no occurrence (adds to WP-2.7) |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-security`

**Done when:** no type of the runtime holds a secret as a string beyond the call that needs it; the capture test covers every sink.

*Revised 2026-12-23 (STATUS.md, section 4):* `ISecretProvider`, `SecretReference` and `SecretValue` are Prism Gateway's own types (`Prism.Gateway.Hosting`), not copies, and `SecretProviderExtensions.GetAsync` takes a `TenantId`. Prism Gateway's `SecretValue` is not disposable and holds a string, which cannot be cleared; a value's life in Prism-Agents is bounded by the internal `SecretCache` and `Prism:Agents:Secrets:MaxAge`. There is no `ConfigurationSecretProvider` of Prism-Agents: the default is Prism Gateway's provider over .NET configuration, which `AddPrismGateway` registers in the same container (design 09 §7 names configuration as the default, valid in production), so a host registers one provider for both. The suite for the interface is Prism Gateway's `SecretProviderConformance`, run through the cache (`SecretCacheConformanceTests`). `SecretCaptureTests` and `tests/Prism.Agents.SecurityTests` move to WP-2.7, whose tool, MCP and knowledge sinks the test searches; none of them exists before it.

---

### WP-3.8 — The audit trail

**Requirements:** SEC-7, SEC-13, SEC-14, SEC-15; design 09 §8 · **Depends on:** WP-3.2, WP-0.8 · **Size:** L

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Audit`), `src/Prism.Agents`, `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `AuditRecord` | Tenant, sequence, time, action, actor kind and identifier, target kind and identifier, outcome, reason, the trace identifier, references to content (never the content), `prev_hash`, hash |
| `AuditWriter` | Appends a record for each action of design 09 §8.1: tool calls and denials, approvals requested, decided and refused, guardrail verdicts, authorisation refusals, settings, policy and quota changes, run control, outbound blocks, knowledge retrieval, sandbox executions, tenant life-cycle, audit reads and exports. An action whose audit write fails does not proceed where the design marks it so |
| The chain | One chain per tenant (ADR-010): each record's hash covers its canonical form and the previous hash; `audit_heads` holds the last sequence and hash and is updated in the same transaction, which serialises a tenant's appends. Anchors are written at intervals |
| `PostgreSqlAuditStore`, `IAuditStore.VerifyAsync` | Append, read by range and filter, verify a range against the chain and the anchors |
| `IAuditReader`, `AuditExporter` | Reading needs `audit.read`. Export writes a signed, self-describing file: records, the chain's parameters and the anchors, which a verifier needs nothing else to check |
| Content references | A record refers to a run, a step, a call or a file by identifier. Deleting the content leaves the record verifiable (SEC-13) |

Extraction: starts from Prism-RAG's hash chain and verifier (the extraction record of WP-0.8). The single chain becomes one chain per tenant.

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `AuditCoverageTests` | Component | each action of §8.1 produces one record with the fields the design lists · the list of actions is a committed table that the test reads |
| `AuditChainTests` | Integration | records chain in order · concurrent appends of one tenant keep one unbroken chain · two tenants' chains are independent · verification of a range passes |
| `AuditTamperTests` | Security | a changed field, a deleted record, an inserted record and a reordered pair are each detected, and the first bad sequence is named |
| `AuditContentReferenceTests` | Component | no record holds message text, arguments or results · a record's reference resolves while the content exists |
| `AuditExportTests` | Integration | an export of a range verifies · it needs the permission · the export itself is audited |
| `IndependentVerifierTests` | Integration | a verifier written apart from the writer, from the documented format only, verifies an export and detects each tampering |

**Coverage:** core thresholds; mutation score at least 70% for the chain · **Verify:** `test-component`, `test-integration`, `test-security`

**Done when:** exit criterion 3 holds; the format of the chain and of an export is documented well enough that the independent verifier was written from the document alone.

*Revised 2026-12-24 (WP-3.8; STATUS.md, section 4):* the record, the draft, the range and `IAuditStore` stay in `Prism.Agents.Storage` as WP-3.2 built them; the new types are in `Prism.Agents.Audit`: `IAuditWriter` (the port each component that performs an action of §8.1 calls; a record not written after three attempts fails the action with `store.unavailable`), `IAuditReader`, `AuditHash` (the rule, which both stores and the exporter apply), `AuditActions`, `AuditOutcomes` and `AuditActorKinds` in the abstractions, and `AuditExport` (the export and its verifier) in the core. `tool.denied` is written before T1, and `run.cancel`, `run.suspend`, `run.resume` by `RunControl`. The export is sealed by the SHA-256 of its lines, not signed with a key; anchors are written by a purge (`prism_agents.purge_audit`, `V0004__audit_purge.sql`; `PostgreSqlAuditMaintenance`), and an export's first line is its range's anchor. `AuditRange` filters a read by action and run. `AuditTamperTests` is in `tests/Prism.Agents.IntegrationTests` with the trait `Security`, and the format is published in [WP-3.8's record](records/wp-3.8-audit-export-format.md) until the operator's guide exists (WP-8.10).

---

### WP-3.9 — Redaction and encryption of content

**Requirements:** SEC-8, NFR-SEC-4; design 02 §9; design 09 §9 · **Depends on:** WP-3.2 · **Size:** L

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Security`), `src/Prism.Agents`, `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `IRedactor`, `RedactionContext`, `RedactionPurpose` | Redacts text for a purpose: `Persistence`, `Telemetry`, `ModelCall`. A host registers its own; the default redacts nothing and says so at start-up |
| `RedactionPoints` | The places redaction is applied: before the journal and the session store write content, before telemetry captures it, and before a tool result enters a model call |
| The resume rule | Content needed to resume a run (pending tool arguments) is kept exact until the call has run (ADR-017). Lossy redaction of such content is refused unless `Prism:Agents:Redaction:AllowLossyResume` is set |
| `IKeyProvider` | `GetCurrentKeyAsync` and `GetKeyAsync` per tenant. A development provider exists and is refused in production |
| `ContentEncryptor` | Authenticated encryption of content columns (messages, arguments, results, file chunks) with a per-tenant key; each value stores its key identifier, so that old values stay readable after rotation |
| `ContentRekeyService` | Re-encrypts a tenant's content under the current key in batches, resumable; driven by `prism-agents content rekey` |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `RedactionTests` | Component | each purpose is applied at its points and nowhere else · persisted content is the redacted form · pending arguments stay exact until the call ran · lossy redaction of resume content is refused without the option · a redactor that throws fails closed |
| `ContentEncryptionTests` | Integration | content columns hold ciphertext · a value decrypts only with its tenant's key · a changed ciphertext is detected · metadata columns stay queryable |
| `KeyRotationTests` | Integration | values written before a rotation are still read · new values use the new key · rekey converts all values and can be interrupted and resumed · a missing key fails the read with a clear error |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** a database dump shows no content in clear when a key provider is configured; rotation and rekey work without stopping the runtime.

*Revised 2026-12-23 (WP-3.9; STATUS.md, section 4):* `IRedactor`, `RedactionContext`, `RedactionPurpose` (with `Logging`, as design 09 has it), `IKeyProvider` and `DataKey` are in `Prism.Agents.Security`; the encryptor is `ContentProtector` in the abstractions, because the PostgreSQL package references only them, with the envelope `ContentEnvelope` and the associated data `ContentBinding`; `RedactionPoints` and `DevelopmentKeyProvider` are in the core, `ContentRekeyService` in the PostgreSQL package, where the content columns are. The resume rule covers the model's response as well as the calls' arguments (design 02, section 9). `RedactionTests` is in `tests/Prism.Agents.Tests` and `ContentEncryptionTests`, `KeyRotationTests` with `PostgreSqlRedactionTests` (beyond the plan) in `tests/Prism.Agents.IntegrationTests`; `TCK-STORE` also runs on encrypted PostgreSQL stores. The dump is shown by a scan of every column of the schema as the owner. The stepper's half of the lossy resume and the command `prism-agents content rekey` are not part of this work package's code (they are WP-1.5's runtime and WP-3.11's).

---

### WP-3.10 — A tenant's life: retention, deletion and export

**Requirements:** MEM-6, TEN-8, TEN-9, NFR-SEC-2, GWY-9; design 02 §10; design 09 §5 · **Depends on:** WP-3.2, WP-3.8, PW-ERASE · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Lifecycle`), `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `ITenantAdministration` (life-cycle members) | `SuspendAsync`, `ResumeAsync`, `RequestDeletionAsync`, `ExportAsync`, `DeleteUserDataAsync`, `DeleteSessionAsync`, `DeleteUserMemoryAsync` |
| Suspension | A suspended tenant starts no run; its runs in flight stop at the next step boundary |
| `RetentionService` | Deletes content past its retention (`Prism:Agents:Retention`, narrowed per tenant) in batches: sessions, runs with their steps, calls and context items, files. Audit records follow their own, longer retention |
| `TenantDeletion` | After the grace period `Prism:Agents:Tenancy:DeletionGrace`, and before `Prism:Agents:Tenancy:DeletionDeadline`: erases the tenant's rows in every table, its files, its keys, the host's instances through `IRunHost.EraseTenantAsync`, and asks Prism Gateway to delete what it holds for the tenant. Recorded as an operation in `operations`, resumable, and reported complete only when every part has confirmed |
| `IUserDataEraser` | The extension point through which each component that holds a user's data erases it: the stores, the host (`IRunHost.EraseAsync`), the knowledge connection, and Prism Gateway's ledger tags (GWY-9) |
| `TenantExporter` | Writes a tenant's data as a documented archive: sessions, runs, steps, files, settings and audit records |

`PW-ERASE` is needed for the parts of deletion that reach Prism AI Workflow's stores. Until it arrives, those parts are tested against the in-process host, and the cases against the Prism AI Workflow host are written and skipped with the reason.

**Tests** — `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `TenantLifecycleTests` | Integration | create, suspend, resume, request deletion, delete · a suspended tenant starts nothing · deletion within the grace period can be withdrawn · past the deadline it is reported as overdue |
| `DeletionCompletenessTests` | Security | after deleting a user, a session and a tenant: a scan of every table of `prism_agents`, the file store and the host's stores finds no row and no content that names them · the audit records remain and verify · the gateway was asked to forget the tags |
| `RetentionTests` | Integration | content past retention is deleted and content within it is kept · a tenant's shorter retention applies · the purge can be interrupted and resumed · audit retention is separate (NFR-SEC-2) |
| `TenantExportTests` | Integration | the archive holds every kind of data · it needs the permission and is audited · it contains nothing of another tenant |

**Coverage:** core thresholds · **Verify:** `test-integration`, `test-security`

**Done when:** exit criterion 4 holds on the in-process host; the cases that need `PW-ERASE` are listed in `STATUS.md` as waiting for it, and version 1.0 is not released with them skipped.

*Revised 2026-12-24 (WP-3.10; STATUS.md, section 4):* as built. `RequestDeletionAsync` and `WithdrawDeletionAsync` take the place of `DeleteAsync`; `DeleteUserDataAsync` and `DeleteUserMemoryAsync` take a `UserId`; `DeleteRunAsync`, `GetOperationAsync`, `ReadQuotasAsync`, `UpdateQuotasAsync` and `ListTenantsAsync` join them. The stores' part is `ITenantDataStore` (in memory and on PostgreSQL, with `TCK-STORE`'s `TenantDataStoreConformanceTests`); `TenantDeletion`, `TenantExporter` and `DataEraser` are internal to the core, in `Prism.Agents.Lifecycle` with the public `RetentionService`. Prism AI Workflow's instance tables are reached through `IRunHost.EraseTenantAsync` and `EraseAsync`, which the durable host implements (WP-4.12); this work package calls them and tests the in-process host. Keys are destroyed through a new extension point, `ITenantKeyEraser`. `TenantLifecycleTests`, `RetentionTests`, `TenantExportTests` and `DeletionCompletenessTests` are component tests on the in-memory stores in `tests/Prism.Agents.Tests/Tenants`; the PostgreSQL half is `PostgreSqlTenantDataStoreConformance`, the tenant case of `DeletionCompletenessTests` (`FileStoreTests.cs`) and `CliDatabaseTests`' retention case, in `tests/Prism.Agents.IntegrationTests`.

---

### WP-3.11 — The command-line tool: migrate, audit, retention, configuration

**Requirements:** STO-6, SEC-15, EXT-3; design 11 §10 · **Depends on:** WP-3.1, WP-3.8 · **Size:** M

**Code** — `src/Prism.Agents.Cli` (`prism-agents`, a .NET tool)

| Command | Responsibility |
|---|---|
| `prism-agents migrate [--dry-run] [--to <version>]` | Runs `MigrationRunner` with the owner's connection; `--dry-run` prints the pending scripts |
| `prism-agents audit verify`, `audit export`, `audit purge` | Verifies a tenant's chain or an exported file; exports a range; purges records past audit retention, leaving the chain verifiable from an anchor |
| `prism-agents retention purge` | Runs `RetentionService` once |
| `prism-agents content rekey` | Runs `ContentRekeyService` for a tenant |
| `prism-agents config explain` | Loads a configuration, validates it with the validators of the runtime, and prints each effective value with its source and each error with its fix |
| `CliHost` | Shared option parsing, exit codes (0 success, 1 failure, 2 invalid usage), output as text or JSON, and no secret in any output |

**Tests** — `tests/Prism.Agents.Cli.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `CliTests` | Component | each command parses its options · an unknown option exits with 2 · help lists every command · JSON output is valid · no secret is printed by `config explain` |
| `CliDatabaseTests` | Integration | `migrate` on an empty database · `--dry-run` changes nothing · `audit verify` passes on a good chain and fails with the sequence on a bad one · `retention purge` deletes what `RetentionTests` expects |
| `OptionsValidationTests` | Unit | `config explain` reports the same errors as start-up (adds to WP-0.3) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** an operator can create a database, verify an audit chain and explain a configuration with the tool alone; the remaining commands arrive in WP-8.5.

*Revised 2026-12-24 (WP-3.11; STATUS.md, section 4):* `retention purge` and `content rekey` are commands that fail with "not available yet" until `RetentionService` (WP-3.10) and a way for the tool to load the host's key provider (WP-8.5) exist; the case of `CliDatabaseTests` for `retention purge` waits for WP-3.10. `--to` takes a script number (`MigrationRunner.MigrateAsync(…, upTo, …)`); a connection is `--connection` or `PRISM_AGENTS_CONNECTION`. `config explain` runs the engine's start-up check through `PrismAgentsConfigurationCheck.Check`, so it reports what a start stops on. The tool's public entry is `PrismAgentsCli.RunAsync`, and its database is behind `ICliDatabase`.
