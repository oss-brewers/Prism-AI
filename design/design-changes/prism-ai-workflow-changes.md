# Prism AI Workflow: Design Changes and Implementation Plan

| | |
|---|---|
| Status | Draft 0.2. A proposal to the owner, adopted into the [simplification plan](prism-suite-simplification-plan.md), draft 0.4, section 4. Implemented on 2026-12-23, on the assumptions of section 8, FL-6 (phase W7) included, on Prism Gateway 1.0.0-alpha.1 from the gateway's local feed; see `products/Prism-Workflow/CHANGELOG.md`, Unreleased. The removals of W7.3 are scheduled for 2.0.0. The builds target .NET 11 at the owner's instruction. Edge cases found since are in section 7 |
| Date | 2026-12-24; revised 2026-12-30 (section 1) |
| Parent | [Simplification plan](prism-suite-simplification-plan.md), section 4; [suite architecture](../architecture/prism-suite-architecture.md) |
| Companion | [Changes to Prism-RAG](prism-rag-changes.md) |
| Affects | The component in the folder `products/Prism-Workflow` |

## 1. Purpose

Prism AI Workflow is the durable host that the other components stand on. Prism-Agents runs every durable agent on it, Prism-RAG adopts it as its default workflow host, and Prism Gateway serves its model node. This document says what Prism AI Workflow has to change for that to work, how each change is designed, and in what work packages it is built.

*Revised 2026-12-30:* Prism-RAG does not adopt it. Before anything was released, the owner decided that Prism-RAG is the suite's context layer: it runs no workflow and has no workflow host, and Prism AI Studio's flows run on Prism AI Workflow in its place ([suite architecture](../architecture/prism-suite-architecture.md), section 12.2). The changes of this document stand as built. Nothing of the suite is released: `PrismAI.Workflow` 1.0.0 is built and not released, and Prism Flowline 1.1.1 is the latest published version of its predecessor.

It gathers three sources into one list:

| Source | What it contributes |
|---|---|
| The [simplification plan](prism-suite-simplification-plan.md), section 4 | The items FL-1 to FL-8. Their identifiers are kept |
| The requirements of Prism-Agents, [section 7.18](../Prism-Agents/product/requirements/system-requirements.md), and its [design 08](../Prism-Agents/design/08-run-hosting-and-human-in-the-loop.md), section 5 | The conditions FLW-1 to FLW-8, and the findings N1 to N18 from a reading of Prism AI Workflow's code |
| The requirements of [Prism Gateway](../Prism-Gateway/product/requirements/system-requirements.md) | The condition GW-ADP-3 on the model node, which changes FL-6 |

The items FL-9 to FL-13 are new in this document. The simplification plan took them in its draft 0.4.

**What this document rests on.** Prism AI Workflow's source was read on 2026-12-22, at the working copy of its version 1.0.0, which was not yet released. Nothing was built or run for this document. A statement about its code that could only be settled by running it is marked *read, not run*. The probe that Prism-Agents' plan specifies ([its work package 0.6](../Prism-Agents/implementation/01-phase-0-foundations.md)) runs sixteen questions against the real component, and its answers correct this document where they differ.

## 2. Where Prism AI Workflow stands

| Area | State on 2026-12-22 |
|---|---|
| Packages | `PrismAI.Workflow`, `.Testing`, `.Stores.SqlServer`, `.Cache.Redis`, `.Messaging.RabbitMQ`, all at 1.0.0 and unreleased. Namespaces `Prism.Workflows.*`. Telemetry source and meter `Prism.Workflows` |
| Framework | `Microsoft.Agents.AI.Workflows` 1.28.0. Its adapter for framework executors forwards five protected hooks by reflection |
| Stores | Twelve store interfaces with in-memory implementations. The SQL Server package covers nine: it has no store for audit records, for domain-event subscriptions or for the cache. It creates its schema with `EnsureCreated` and ships no migrations. There is no PostgreSQL store |
| Messaging | The control channel and the notification bus are in process by default. RabbitMQ carries a control signal between instances. The Redis adapter carries live events only, and drops transient ones (*read, not run*) |
| Tenancy | A tenant is carried on instances, approvals, requests, events and gate policies. It is not carried on audit entries, audit records, logs, checkpoints or blobs. No store filters a read by tenant. Over HTTP the header `X-Tenant-Id` wins over the `tenant_id` claim, most routes that take an identifier check no tenant, and the component adds no authentication |
| Approvals | A gate sits in front of a node. An executor can also raise an approval itself through `IApprovalCoordinator.RaiseAsync`, with assignees, quorum and expiry. A rejection at a gate dead-stops the instance |
| Deletion | The stores of instances, events, logs, approvals, requests, audit entries, audit records and checkpoints have no member that deletes. The retention service logs what it would purge and deletes nothing |
| Options | The section is `WorkflowHost`. Several options are bound and never read: `Checkpoint:Cadence`, `Retry:MaxAttempts`, `Approvals:DefaultExpiryHours`, `Approvals:PolicyCacheSeconds`, `Events:*`, `Sse:*`, `Egress:*` |
| Model node | `LlmExecutor` takes a function that returns an `IChatClient` for a model name, and an optional `IModelPricing` that is bound from `Prism:Llm:Pricing`. A drift middleware watches its results |
| A head start | Prism-RAG's host plugin for Prism AI Workflow already holds PostgreSQL implementations of seven of the twelve stores, with no dependency on Prism-RAG's platform, over a schema `prism_workflow` |

## 3. The changes

*Blocks* names the prerequisite of another plan that the change delivers: `PW-1.29`, `PW-PG` and `PW-ERASE` in the [Prism-Agents plan](../Prism-Agents/implementation/README.md), and `PW-NODE` in the [Prism Gateway plan](../Prism-Gateway/implementation/README.md).

| # | Change | Why | From | Blocks | Size |
|---|---|---|---|---|---|
| FL-1 | PostgreSQL implementations of all twelve stores and of the checkpoint store, in a package `PrismAI.Workflow.Stores.PostgreSql`, with versioned migrations. Event sequences are allocated in the store, and expired approvals are claimed under a row lock | The suite needs one database engine. Neither other component keeps stores of its own for the host | FLW-1; N5, N6 | `PW-PG` | Large |
| FL-2 | A messaging package `PrismAI.Workflow.Messaging.PostgreSql`: the control channel and the notification bus over `LISTEN` and `NOTIFY`, carrying transient events too | A deployment with several instances needs PostgreSQL and nothing else | FLW-3 | `PW-PG` | Medium |
| FL-3 | Build on Microsoft Agent Framework 1.29, join the suite's release train, and share its probe | One framework version in a process | FLW-2 | `PW-1.29` | Small, and repeated at every move |
| FL-4 | Approvals that are raised from inside a node behave as gates do: the initiator is recorded, escalation reassigns, a locked gate keeps its assignees and expiry, a raise is idempotent, a decision can never leave an instance parked, and a rejection can be returned to the node as an answer | One approval queue for agents and workflows, with no compensating code in the host package of Prism-Agents | FLW-4, FLW-5; N1, N2, N4, N7, N12, N13, N14, N17 | — (each has an interim measure in Prism-Agents) | Medium |
| FL-5 | Erasure on request: the records of one instance, and of one tenant, can be deleted from every store. The retention service deletes what it reports | One offboarding operation for the suite | FLW-6; N9 | `PW-ERASE` | Medium |
| FL-6 | The model node takes its client from Prism Gateway. Its own pricing and its drift features are frozen, and then removed | One place for model policy, usage and cost. The plan's FL-6 first named Prism-Agents as that place; it was revised to this after the owner's decision of 2026-12-22 that model access is Prism Gateway's, and the plan's draft 0.4 records it | GW-ADP-3 | `PW-NODE` | Small |
| FL-7 | Configuration keys under `Prism:Workflow:`, with today's keys kept as aliases for one major version. Every option is read, or removed | One key root across the suite, and no setting that silently does nothing | N10 | — | Small |
| FL-8 | The reference host keeps audit records in the configured database, not in a SQLite file | One database, one backup | — | — | Small |
| FL-9 | Tenant isolation is enforced: a tenant on every record, row-level security in the PostgreSQL stores, a tenant argument on the control and approval services, and a tenant check on every HTTP route. The claim wins over the header | The host is multi-tenant in its data and single-tenant in its enforcement. The suite's isolation suite must pass on its tables | FLW-7; N3 | `PW-PG` | Medium |
| FL-10 | `MapWorkflowApi` maps route groups separately, behind the host's authorisation | A host that embeds the component can expose approvals without exposing start, rerun, diagnostics and subscriptions | N18 | — | Small |
| FL-11 | The runner yields at a superstep boundary when asked to drain; the retry lifetime counts active time; a definition can declare a node that takes no gate | A run of an agent parks cleanly, survives a long wait for an approver, and cannot be broken by a tenant's gate policy | N8, N15, N16 | — | Small |
| FL-12 | A limit on concurrent instances for each tenant | Fair use of a shared host | FLW-8 | — (Prism-Agents enforces its own at admission) | Small |
| FL-13 | The store contracts of `PrismAI.Workflow.Testing` gain cases for erasure, for tenancy and for the sequence and claim rules, and every shipped store passes them | A contract that is tested stays true, for the SQL Server and in-memory stores as well | FLW-1, FLW-6, FLW-7 | — | Small |

**Does not change:** the workflow document format, the builder, the event broker, the gate model and the control plane. They are Prism AI Workflow's core, and nothing else in the suite duplicates them. The SQL Server, Redis and RabbitMQ packages stay as options.

## 4. Design of the changes

### 4.1 The PostgreSQL stores (FL-1)

| Topic | Design |
|---|---|
| Package | `PrismAI.Workflow.Stores.PostgreSql`, in the folder `products/Prism-Workflow`, beside the SQL Server package. It references the core and `Npgsql`, and no object-relational mapper |
| Starting point | The seven stores in Prism-RAG's host plugin are moved here with their tests, as the simplification plan's rule "move code; do not rewrite it" asks. The five that are missing are written: audit records, domain-event subscriptions, the cache, blobs where absent, and the checkpoint describer |
| Schema | `prism_workflow`, in the database the other components use. Tables: `instances`, `events`, `logs`, `approvals`, `approval_decisions`, `requests`, `gate_policies`, `audit`, `audit_records`, `audit_record_entries`, `subscriptions`, `blobs`, `checkpoints`, `cache`, `schema_info`. Real columns for what is queried, and `jsonb` for the rest |
| Migrations | Versioned SQL scripts, embedded in the package, applied by a migrator under an owner role. The application role cannot change the schema. A host refuses to start against a schema version it does not support. `EnsureCreated` is not offered |
| Event sequence (N5) | `AppendBatchAsync` assigns sequence numbers inside the store, in one statement that locks the instance's row. A caller no longer supplies them. Two writers can never take the same number |
| Claiming instances | `ClaimAsync` uses `FOR UPDATE SKIP LOCKED` over rows that are due and whose lease is null or expired, and writes the lease in the same statement |
| Claiming expired approvals (N6) | `ClaimExpiredAsync` marks what it returns, under a row lock with `SKIP LOCKED`, so that two sweepers never process one approval |
| Approvals | Queries by instance, by tenant and by assignee use indexes. Nothing is filtered in memory |
| Checkpoints | Stored as `bytea` with the parent's identifier; large payloads need no separate overflow store |
| Registration | `AddPostgreSqlStores(connectionString)` replaces all twelve stores and the checkpoint store. A host that registers it leaves nothing in memory |

### 4.2 Messaging over PostgreSQL (FL-2)

| Topic | Design |
|---|---|
| Package | `PrismAI.Workflow.Messaging.PostgreSql`, an `IMessagingAdapter` whose `IsDistributed` is true |
| The control channel | `IControlChannel` over `LISTEN` and `NOTIFY` on one channel, with the instance in the payload. A signal is also written to a small table, so that an instance which was not listening when it was sent finds it when it next claims the instance |
| The notification bus | Durable events are already in the event store: a notification carries the instance and the sequence, and a subscriber reads the event from the store. Transient events have no row, so their payload travels in the notification itself, split where it exceeds the size limit of a notification |
| Ordering | A subscriber that sees a gap in sequence reads the missing events from the store before it delivers the next |
| Connections | One dedicated listening connection for each process, re-established with backoff, and a catch-up read from the store after each reconnection |
| The domain-event broker | Over the subscription store and `NOTIFY`, with the same catch-up rule |

### 4.3 Agent Framework 1.29 and the release train (FL-3)

| Topic | Design |
|---|---|
| The version | `AgentFrameworkVersion` moves to the 1.29 patch that the suite pins. `Microsoft.Extensions.AI.Abstractions` moves to the suite's version with it |
| The reflection adapter | The adapter for framework executors forwards five protected hooks by reflection. At 1.29 each hook is checked for a public equivalent, and reflection is removed where one exists. What remains is covered by a probe case that fails the build when a hook is renamed |
| The probe | The suite's framework probe, which Prism-Agents holds, gains the cases that Prism AI Workflow relies on. One probe, run by all components at the pinned version |
| The train | A suite release names one .NET version and one framework version. A compatibility table in the suite's documentation says which release of each component goes with which |

### 4.4 Approvals raised from inside a node (FL-4)

| Finding | Change in Prism AI Workflow |
|---|---|
| N1: the initiator is never set, so segregation of duties refuses nobody | `StartInstanceRequest` gains `InitiatorId`, which is stored on the instance. `RaiseAsync` takes an optional initiator and otherwise copies the instance's. `IsAuthorized` then works as written |
| N2: escalation flips a flag | On `ExpiryAction.Escalate` the approval's assignees become the escalation assignees, its expiry is extended by the escalation window, an event and an audit record are written, and it can escalate once |
| N4: a locked gate does not keep its assignees or its expiry | `GatePolicyRules.Reconcile` treats assignees, quorum, expiry and the expiry action of a locked gate as a floor: a tenant can add approvers and shorten the expiry, and cannot remove an approver or lengthen it |
| N17: a replayed superstep raises a second approval | `RaiseAsync` takes an idempotency key. A second raise with the same instance and key returns the first approval |
| N13: a decision that lands between the runner's look for pending approvals and its park leaves the instance `AwaitingApproval` with nothing pending | The runner looks again after it has written the park, as it already does for a request, and `RespondAsync` wakes an instance that waits for an approval as well as one that waits for input |
| N14: a decision or an expiry clears the lease of an instance that a runner still holds | The wake is conditional on the instance being parked |
| N7: an audit store that throws leaves a decided approval with a parked instance | The decision is stored and the instance is woken first. The audit record is written after, and a failure of that write is retried and reported, never propagated |
| N12: after a decision the run parks once more as `AwaitingInput` before it resumes | An approval raised from inside a node resumes the node directly with its outcome. The request port is no longer on the path |
| FLW-5: a rejection at a gate dead-stops the instance | A gate gains `OnRejection`: `DeadStop`, which is today's behaviour and the default, or `ReturnToNode`, which delivers the rejection with its reason to the node as a value. An approval raised from inside a node always returns its outcome |

### 4.5 Erasure and retention (FL-5)

| Topic | Design |
|---|---|
| Store members | Each of `IInstanceStore`, `IEventStore`, `ILogStore`, `IApprovalStore`, `IExternalRequestStore`, `IAuditRecordStore`, `IDomainEventSubscriptionStore`, `IBlobStore` and the checkpoint store gains `DeleteForInstanceAsync(tenantId, instanceId)` and `DeleteForTenantAsync(tenantId)`. They are default interface members that throw `NotSupportedException`, so that a third party's store still compiles and says plainly what it lacks |
| The service | `IInstanceEraser`: `EraseInstanceAsync` and `EraseTenantAsync`. It refuses an instance that is running, cancels one that is parked, deletes from every store in a fixed order with the instance last, and returns what was removed. It can be run again after a failure |
| Audit | The audit trail is not erased with an instance: an erasure writes one audit record, and audit entries follow their own retention. Entries of the instance keep its identifier and lose nothing else, since they hold no payload |
| Retention (N9) | `RetentionService` deletes what it reports, in pages with a keyset cursor, so that it ends when 100 or more instances qualify. It is off by default until a deployment sets its periods |
| The route | `DELETE /instances/{id}` and a management operation for a tenant, each with its permission, in the route group of administration (FL-10) |

### 4.6 The model node on Prism Gateway (FL-6)

| Topic | Design |
|---|---|
| The client | `LlmExecutor` takes an `IModelGateway`, and asks it for a client for each call with the instance's tenant, the feature `workflow.node`, and the instance and the node as tags. A model name in a workflow document is read as a model reference `connection/model`, or resolved through a route of that name |
| Compatibility | A host that passes its own resolver function keeps working for one major version, with a warning at start-up. With neither a gateway nor a resolver registered, the node fails at start-up with an error that says to call `AddPrismGateway` |
| Cost | `llm.completed` takes its token counts and its cost from the `ModelCallUsage` that the gateway attaches to the response. `IModelPricing` and `Prism:Llm:Pricing` receive no new entry, are marked obsolete, and are removed one major version later |
| Drift | The drift middleware and its baseline store are frozen: no new feature, and off by default. A deployment that wants a model's behaviour governed uses an agent node of Prism-Agents |
| The dependency | The core package references `PrismAI.Gateway.Abstractions` only. A host adds the gateway's engine and its providers |
| The rule | An architecture test fails the build when a workflow package makes a model client other than through `IModelGateway` or the deprecated resolver |

### 4.7 Configuration and names (FL-7, FL-8)

| Topic | Design |
|---|---|
| The root | Options bind from `Prism:Workflow:`. The section `WorkflowHost` and the keys under `Prism:Llm:` are read as aliases for one major version, and each use logs one warning that names the new key |
| Unread options (N10) | `Checkpoint:Cadence`, `Retry:MaxAttempts` (as the default of a start request), `Approvals:DefaultExpiryHours` and `Approvals:PolicyCacheSeconds` are read. `Events:*`, `Sse:*` and `Egress:*` are read where their feature exists, and removed where it does not. A test fails when an option is bound and nothing reads it |
| Telemetry | The source and the meter keep the name `Prism.Workflows`. Spans and log scopes gain the suite's attributes `prism.tenant.id` and `prism.run.id`, where the run is the instance's correlation identifier |
| The reference host | Audit entries go to the configured store. The SQLite file and its package reference are removed |

### 4.8 Tenant isolation (FL-9, FL-10)

| Layer | Design |
|---|---|
| A tenant on every record | `AuditEntry`, `AuditRecordRoot`, `AuditRecordEntry`, `InstanceLogEntry`, checkpoints and blobs gain a tenant, copied from their instance |
| A tenant in every call | `IInstanceControl` and `IApprovalService.ApplyDecisionAsync` take the caller's tenant, and refuse an instance or an approval of another with the same answer as for one that does not exist. A refused decision is audited (N3). An approval with no assignee can be decided only by a caller who holds the approval permission for its tenant |
| The tenant scope | Store members are keyed by identifier and take no tenant. Changing every signature would break every store. A `TenantScope` in the abstractions carries the tenant of the current operation as an ambient value. The launcher, the runner, the control service, the approval service and the sweepers set it. The dispatcher's claim, which spans tenants by design, runs under a declared system scope |
| Row-level security | The PostgreSQL stores set the tenant of the scope as a transaction-local setting, and every table of `prism_workflow` has row-level security enabled and forced, with one policy for each command. A read with no scope returns nothing |
| The HTTP boundary | The tenant comes from the `tenant_id` claim. The header `X-Tenant-Id` is honoured only where no claim is present and the host has allowed it. Every route that takes an identifier checks the tenant. The component still adds no authentication: `MapWorkflowApi` takes the host's authorisation policy, and refuses to map without one unless the host says it is a development host |
| Route groups (N18) | `MapWorkflowApi` takes a set of groups: instances (read), control, approvals, node configuration, events, diagnostics, administration. A host maps the ones it wants |
| The proof | The suite's isolation suite, `TCK-TENANCY` of Prism-Agents, runs on the schema `prism_workflow`, and a tenancy contract in `PrismAI.Workflow.Testing` runs on every store |

*Added 2026-12-26 ([API surface report](prism-suite-api-surface.md), section 7.3; proposed, not part of FL-1 to FL-13).* **API description and reference.** The HTTP interface has no OpenAPI description. The report proposes one, generated from `MapWorkflowApi` by `Microsoft.AspNetCore.OpenApi`, served at `/openapi/{document}.json` (`v1` and `admin`), committed and compatibility-checked, with a [Scalar](https://github.com/scalar/scalar) reference at `/scalar` in the reference host (AW-1). It also proposes problem documents with a stable `code` (AW-2), cursor paging (AW-3), actions as `:verb` under the default prefix `/workflow/v1` (AW-4), and erasure at `/admin/tenants/{tenant}` (AW-5).

### 4.9 The runner (FL-11, FL-12)

| Finding | Change |
|---|---|
| N8: the drain lets a run take new supersteps until the grace period ends | A node can ask its run to yield, and the runner checkpoints and parks at the next superstep boundary. On drain the runner asks every run to yield |
| N15: the retry lifetime is 24 hours from creation, and time spent parked counts | The lifetime counts time in the running state only. A start request can set its own |
| N16: a tenant can configure a gate on every node | A definition can mark a node as taking no gate. A policy for such a node is refused when it is written |
| FLW-8: limits are per process and per workflow name | `MaxConcurrentInstancesPerTenant`, applied at claim time from a count in the store, so that it holds across instances |

## 5. Implementation plan

Work packages follow the format of the suite's other plans. Sizes are S (up to 3 days), M (up to 1 week), L (up to 2 weeks), for one engineer who knows the component. Tests are written first. A work package is done when its own conditions hold and Prism AI Workflow's own gates pass.

| Phase | Content | Work packages | Engineer-weeks | Delivers |
|---|---|---|---|---|
| W0 | Framework 1.29 and the contracts | 3 | 2.5 | `PW-1.29` |
| W1 | The PostgreSQL stores | 6 | 7.5 | `PW-PG`, in part |
| W2 | Messaging over PostgreSQL | 3 | 2.5 | `PW-PG`, in part |
| W3 | Tenant isolation | 4 | 3.5 | `PW-PG`, completed |
| W4 | Approvals | 6 | 4 | The removal of Prism-Agents' interim measures |
| W5 | Erasure and retention | 3 | 2 | `PW-ERASE` |
| W6 | The runner, options and names | 7 | 3.5 | — |
| W7 | The model node | 3 | 2 | `PW-NODE` |
| **Total** | | **35** | **27.5** | |

W0 comes first. W1, W2 and W4 can then run side by side. W3 needs W1. W5 needs W1 and W3. W6 is independent. W7 needs a released Prism Gateway, or its abstractions on the local feed.

### Phase W0 — Framework 1.29 and the contracts

#### W0.1 — Agent Framework 1.29

**Changes:** FL-3 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| `AgentFrameworkVersion` and the suite's `Microsoft.Extensions.AI` version in the build properties. The five reflected hooks of the framework-executor adapter replaced by public members where 1.29 has them | `PackageDependencyTests`: the new pins · `FrameworkExecutorAdapterTests`: every hook still forwarded · the whole existing suite, including the chaos tests, at 1.29 |

**Done when:** the component builds and passes its suites at 1.29, and the list of hooks that are still reflected is in the change log with the probe case that guards each.

#### W0.2 — The release train and the shared probe

**Changes:** FL-3 · **Depends on:** W0.1 · **Size:** S

| Code | Tests |
|---|---|
| Probe cases for what Prism AI Workflow relies on, contributed to the suite's probe: executor binding, checkpoint creation and resumption, the request and response ports, the protected hooks. A pipeline job that runs the probe at the suite's pinned version | `FrameworkProbeTests` (the suite's): the added cases · a nightly run at the lowest and the highest supported framework version |

**Done when:** a framework version that breaks a behaviour this component relies on fails the probe before it fails a suite.

#### W0.3 — The store contracts, extended

**Changes:** FL-13 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| In `PrismAI.Workflow.Testing`: an erasure contract for each store; `TenancyStoreContract`, which seeds two tenants and attempts reads and writes across them; new cases in `EventStoreContract` (sequences are assigned by the store; two concurrent appends never collide) and `ApprovalStoreContract` (two sweepers never claim one approval) | The contracts run on the in-memory stores first. Cases that the in-memory or SQL Server stores cannot yet pass are listed as known failures, each with the work package that fixes it |

**Done when:** the new contracts are published in the testing package, and every later work package of this plan names the contract cases it turns green.

### Phase W1 — The PostgreSQL stores

#### W1.1 — The schema, the migrations and the roles

**Changes:** FL-1 · **Depends on:** W0.3 · **Size:** L

| Code | Tests |
|---|---|
| The project `Prism.Workflows.Stores.PostgreSql`. Embedded SQL migrations for the schema `prism_workflow` of section 4.1. `WorkflowMigrator`: ordered, each script in a transaction, under an advisory lock, with checksums in `schema_info`. `SchemaGuard` at start-up. The roles `prism_workflow_owner` and `prism_workflow_app`. `AddPostgreSqlStores` | `MigrationTests`: an empty database reaches the current version; a second run changes nothing; two migrators at once apply each script once; a changed script is detected; PostgreSQL 15 to 18 · `SchemaGuardTests` · `DatabaseRoleTests`: the application role cannot change the schema |

**Done when:** a database is prepared from nothing by the migrator, beside another component's schema in the same database, with no extension.

#### W1.2 — Instances and events

**Changes:** FL-1; N5 · **Depends on:** W1.1 · **Size:** L

| Code | Tests |
|---|---|
| `PostgreSqlInstanceStore`: create, the unique rule on tenant and idempotency key, conditional transitions, `ClaimAsync` with `SKIP LOCKED`, lease renewal and release. `PostgreSqlEventStore`: sequences assigned in the store under the instance's row lock, range reads, the maximum sequence. Moved from Prism-RAG's host plugin, with its tests, before anything is changed | `InstanceStoreContract` (33 cases) and `EventStoreContract`, including the new sequence cases · `ClaimConcurrencyTests`: eight claimers never claim one instance twice · `EventSequenceConcurrencyTests`: a writer outside a run beside a runner in flight |

**Done when:** both contracts pass on PostgreSQL 15 to 18, and the moved stores passed their original tests before they were changed.

#### W1.3 — Approvals, requests and gate policies

**Changes:** FL-1; N6 · **Depends on:** W1.1 · **Size:** M

| Code | Tests |
|---|---|
| `PostgreSqlApprovalStore` with a table for decisions, indexed queries for pending approvals by tenant and assignee, and `ClaimExpiredAsync` that marks under a row lock. `PostgreSqlExternalRequestStore`. `PostgreSqlGatePolicyStore`, with the precedence instance, tenant, host | `ApprovalStoreContract` (16 cases and the sweeper case), `ExternalRequestStoreContract`, `GatePolicyStoreContract` · `ApprovalQueryPlanTests`: the pending-approval queries use their indexes |

**Done when:** the three contracts pass, and two expiry sweepers on one database process each expired approval once.

#### W1.4 — Logs, audit, blobs and checkpoints

**Changes:** FL-1 · **Depends on:** W1.1 · **Size:** M

| Code | Tests |
|---|---|
| `PostgreSqlLogStore`, `PostgreSqlAuditStore`, `PostgreSqlAuditRecordStore`, `PostgreSqlBlobStore`, and the checkpoint store with its describer, each with the tenant column of W3.1 reserved in the schema | `LogStoreContract`, `AuditStoreContract`, `AuditRecordStoreContract`, `BlobStoreContract`, `CheckpointStoreContract` · a checkpoint of 50 MB is written and read with bounded memory |

**Done when:** the five contracts pass.

#### W1.5 — Subscriptions and the cache

**Changes:** FL-1 · **Depends on:** W1.1 · **Size:** S

| Code | Tests |
|---|---|
| `PostgreSqlDomainEventSubscriptionStore`, with a claim of expired waits under a row lock. `PostgreSqlCacheStore`, with expiry | `DomainEventSubscriptionStoreContract`, `CacheStoreContract` |

**Done when:** with `AddPostgreSqlStores`, no store interface of the host is served from memory, which a test asserts by listing the registered implementations.

#### W1.6 — The contracts and the chaos tests on PostgreSQL

**Changes:** FL-1 · **Depends on:** W1.2 to W1.5 · **Size:** M

| Code | Tests |
|---|---|
| The pipeline job that runs every store contract on PostgreSQL 15 to 18. The component's chaos tests, pointed at the PostgreSQL stores | Every contract class on every supported server version · the chaos tests: a replica that dies is taken over from its last checkpoint; two replicas never execute one instance; a parked instance resumes on another replica |

**Done when:** the phase's criterion of the simplification plan holds for stores: Prism AI Workflow passes its store contracts and its chaos tests on PostgreSQL.

### Phase W2 — Messaging over PostgreSQL

#### W2.1 — The control channel

**Changes:** FL-2 · **Depends on:** W1.1 · **Size:** M

| Code | Tests |
|---|---|
| The project `Prism.Workflows.Messaging.PostgreSql`. `PostgreSqlControlChannel`: publish with `NOTIFY` and a row in a signals table; subscribe on a dedicated connection; a catch-up read at claim time and after a reconnection | `ControlChannelTests`: a cancel and a suspend published on one instance reach the runner on another · a signal sent while no one listens is found at the next claim · a dropped listening connection is re-established and nothing is lost |

**Done when:** a control signal crosses instances with PostgreSQL alone.

#### W2.2 — The notification bus, with transient events

**Changes:** FL-2 · **Depends on:** W2.1 · **Size:** M

| Code | Tests |
|---|---|
| `PostgreSqlNotificationBus`: a pointer for a durable event, the payload itself for a transient one, split above the size limit; gap detection and a read from the store; the domain-event broker over the subscription store | `NotificationBusTests`: a client connected to one instance receives the durable and the transient events of a run that another holds, in order · a payload above the limit arrives whole · a gap is filled from the store · a slow subscriber does not block a publisher |

**Done when:** the live event stream of an instance is complete on whichever instance a client is connected to.

#### W2.3 — Two instances on PostgreSQL alone

**Changes:** FL-2 · **Depends on:** W2.2, W1.6 · **Size:** S

| Code | Tests |
|---|---|
| A test host with two replicas, the PostgreSQL stores and the PostgreSQL messaging, and no Redis and no RabbitMQ | `PostgreSqlOnlyDeploymentTests`: start on one replica and observe on the other · cancel from the other · stop one replica and the other takes its instances · no process connects to anything but PostgreSQL |

**Done when:** Redis and RabbitMQ are optional in every deployment profile.

### Phase W3 — Tenant isolation

#### W3.1 — The tenant scope, and a tenant on every record

**Changes:** FL-9 · **Depends on:** W1.4 · **Size:** M

| Code | Tests |
|---|---|
| `TenantScope` in the abstractions, with a declared system scope. The launcher, the runner, the control service, the approval service and the sweepers set it. A tenant on audit entries, audit records, log entries, checkpoints and blobs, in the records and in every store | `TenantScopeTests`: the scope is set in each entry point and does not leak across asynchronous flows · `TenantOnRecordTests`: every record that a run writes carries its tenant, in every store |

**Done when:** no record is written without a tenant, and every store call happens inside a scope.

#### W3.2 — Row-level security and the tenancy contract

**Changes:** FL-9; FL-13 · **Depends on:** W3.1 · **Size:** M

| Code | Tests |
|---|---|
| A migration that enables and forces row-level security on every table of `prism_workflow`, with four policies each. The stores set the scope's tenant as a transaction-local setting. The claim and the sweepers run under the system scope | `TenancyStoreContract` on every store · the suite's `TCK-TENANCY` on the schema `prism_workflow`: with the application role, no query returns or changes another tenant's row, with or without a `WHERE` clause · a table without its policies fails the suite |

**Done when:** the condition FLW-7 of Prism-Agents holds, and with it `PW-PG`.

#### W3.3 — Tenant-checked services and routes

**Changes:** FL-9; N3 · **Depends on:** W3.1 · **Size:** M

| Code | Tests |
|---|---|
| A tenant argument on `IInstanceControl` and on `IApprovalService.ApplyDecisionAsync`. An audit record for a refused decision. An approval with no assignee needs the approval permission. Over HTTP: the claim before the header, a tenant check on every route that takes an identifier, and the host's authorisation policy as a required argument | `TenantBoundaryTests`: every control action and every decision on another tenant's instance is refused, and the answer does not differ from that for an unknown identifier · `HttpTenantTests`: every route, with a claim of one tenant and an identifier of another · a header cannot override a claim · mapping with no policy is refused outside development |

**Done when:** an authenticated caller of one tenant can read, control or decide nothing of another.

#### W3.4 — Route groups

**Changes:** FL-10; N18 · **Depends on:** W3.3 · **Size:** S

| Code | Tests |
|---|---|
| `MapWorkflowApi(groups, policy)`, with the groups of section 4.8. The overload with no arguments maps what it maps today, and is marked obsolete | `RouteGroupTests`: each group alone maps its routes and no other · a route outside the mapped groups is not found |

**Done when:** Prism-Agents' server package can map approvals and instance reads without its own allow-list of routes.

### Phase W4 — Approvals

#### W4.1 — The initiator and segregation of duties

**Changes:** FL-4; N1 · **Depends on:** W0.3 · **Size:** S

| Code | Tests |
|---|---|
| `StartInstanceRequest.InitiatorId`, stored on the instance. `RaiseAsync` records it on the approval | `SegregationOfDutiesTests`: the initiator is refused where the gate requires it · another approver is accepted · an instance with no initiator behaves as today |

**Done when:** `RequireSegregationOfDuties` refuses the person who started the instance.

#### W4.2 — Escalation

**Changes:** FL-4; N2 · **Depends on:** W4.1 · **Size:** S

| Code | Tests |
|---|---|
| On expiry with the action `Escalate`: new assignees, a new expiry, one event, one audit record, and no second escalation | `EscalationTests`: the escalation assignees can decide and the original ones still can · the window is extended once · a second expiry applies the gate's final action |

**Done when:** an escalated approval reaches the people it names.

#### W4.3 — The floor of a locked gate

**Changes:** FL-4; N4 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| `GatePolicyRules.Reconcile` keeps assignees, quorum, expiry and the expiry action of a locked gate as a floor | `LockedGateTests`: a tenant's policy can add an approver and shorten the expiry · it cannot remove an approver, lower the quorum or lengthen the expiry · the refusal names the field |

**Done when:** an author's locked gate cannot be weakened by a tenant.

#### W4.4 — An idempotent raise

**Changes:** FL-4; N17 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| An idempotency key on `RaiseAsync`, unique for an instance in every approval store | `IdempotentRaiseTests`: a second raise with the same key returns the first approval · a replayed superstep raises nothing new · two concurrent raises create one approval |

**Done when:** a superstep can be replayed without a duplicate approval.

#### W4.5 — Park and wake

**Changes:** FL-4; N7, N12, N13, N14 · **Depends on:** W4.4 · **Size:** M

| Code | Tests |
|---|---|
| The runner looks for decided approvals again after it has written the park. `RespondAsync` wakes an instance that waits for an approval. A wake is conditional on the instance being parked. The audit record of a decision is written after the wake, and its failure is retried and reported. An approval raised from inside a node resumes the node directly | `DecisionRaceTests`: a decision injected at each point between the runner's look and its park always resumes the instance · a decision while a runner holds the lease does not clear the lease · an audit store that throws leaves no instance parked · no instance is ever `AwaitingApproval` with nothing pending, shown by a fault-injection loop |

**Done when:** the sweep that Prism-Agents' host package runs for N13 finds nothing to repair, over a long fault-injection run.

#### W4.6 — A rejection as an answer

**Changes:** FL-4; FLW-5 · **Depends on:** W4.5 · **Size:** M

| Code | Tests |
|---|---|
| `ApprovalGate.OnRejection`, with `DeadStop` as the default and `ReturnToNode`. The node receives the outcome, the decider and the reason as a value. The workflow document format gains the field, with a default that keeps today's documents valid | `RejectionAnswerTests`: with `ReturnToNode` the node runs with the rejection and the instance continues · with the default the instance dead-stops as today · an approval raised from inside a node always returns its outcome · an existing document loads unchanged |

**Done when:** a workflow can act on a rejection without ending.

### Phase W5 — Erasure and retention

#### W5.1 — Erasure in the store interfaces

**Changes:** FL-5; FL-13 · **Depends on:** W1.6, W3.1 · **Size:** M

| Code | Tests |
|---|---|
| `DeleteForInstanceAsync` and `DeleteForTenantAsync` on the stores of section 4.5, implemented in the in-memory, SQL Server and PostgreSQL stores. `IInstanceEraser.EraseInstanceAsync`: refuses a running instance, cancels a parked one, deletes in a fixed order, returns what was removed, and can be run again | The erasure contract on every store · `InstanceEraserTests`: after erasure no store holds a row, a checkpoint or a blob of the instance · a failure half-way is completed by a second run · one audit record says what was erased |

**Done when:** the records of one instance can be deleted on request from every shipped store.

#### W5.2 — Retention that deletes

**Changes:** FL-5; N9 · **Depends on:** W5.1 · **Size:** S

| Code | Tests |
|---|---|
| `RetentionService` calls the eraser for instances past their period, in keyset pages, on one replica at a time. Audit entries follow a period of their own | `RetentionTests`: 250 qualifying instances are all removed and the loop ends · instances within their period are kept · two replicas do not purge the same instance twice |

**Done when:** retention removes what it reports, and the service can be left on.

#### W5.3 — Erasing a tenant

**Changes:** FL-5 · **Depends on:** W5.1 · **Size:** S

| Code | Tests |
|---|---|
| `IInstanceEraser.EraseTenantAsync`: every instance of the tenant, its gate policies, its subscriptions, its cache entries and its blobs. The management operation and the route, with a permission | `TenantErasureTests`: a scan of every table of `prism_workflow` finds nothing of the tenant · another tenant's records are untouched · the operation needs its permission and is audited |

**Done when:** the condition FLW-6 of Prism-Agents holds, and with it `PW-ERASE`.

### Phase W6 — The runner, options and names

#### W6.1 — Yielding at a superstep boundary

**Changes:** FL-11; N8 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| A yield request that a node, or the drain, can make. The runner checkpoints and parks at the next boundary | `DrainTests`: on drain every run parks at its next boundary and takes no further superstep · a parked run resumes on another replica · the grace period is not consumed by runs that could have stopped |

**Done when:** a shutdown loses no superstep and waits for none that could wait.

#### W6.2 — The retry lifetime

**Changes:** FL-11; N15 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| The lifetime counts time in the running state. `StartInstanceRequest.MaxLifetime` | `RetryLifetimeTests`: an instance that waited two days for an approval and then meets a retryable failure is retried · one that ran past its lifetime is failed · a start request's own lifetime applies |

**Done when:** a long wait for a person no longer turns the next transient failure into a final one.

#### W6.3 — A node that takes no gate

**Changes:** FL-11; N16 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| A marker on a node binding, in the builder and in the document format. The gate configuration service refuses a policy for such a node | `UngatedNodeTests`: a policy for a marked node is refused when written, with the node named · existing definitions are unchanged |

**Done when:** a definition can protect a node that must not be gated.

#### W6.4 — Options that are read, or removed

**Changes:** FL-7; N10 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| The options of section 4.7 wired to the code that should read them, or removed with a note in the change log | `OptionsAreReadTests`: for every bound option, a test changes it and observes the behaviour change · a reflection test fails for an option that nothing reads |

**Done when:** no option of the host is silently ignored.

#### W6.5 — The configuration root and the suite's names

**Changes:** FL-7 · **Depends on:** W6.4 · **Size:** S

| Code | Tests |
|---|---|
| Binding from `Prism:Workflow:`, with `WorkflowHost` and `Prism:Llm:` as aliases that warn once. The attributes `prism.tenant.id` and `prism.run.id` on spans and log scopes. "Prism AI Workflow" in the README and the wiki | `ConfigurationAliasTests`: the new key wins over the old · the old key still works and warns once · `TelemetryNamesTests`: the suite's attributes are present |

**Done when:** one key root serves the suite, and an existing configuration still starts.

#### W6.6 — The reference host's audit store

**Changes:** FL-8 · **Depends on:** W1.4 · **Size:** S

| Code | Tests |
|---|---|
| The service project writes audit entries to the configured store. The SQLite file and its package reference are removed | `ReferenceHostTests`: with PostgreSQL configured, the audit entries are in `prism_workflow` and no file is created |

**Done when:** one backup of one database holds everything the reference host wrote.

#### W6.7 — A limit for each tenant

**Changes:** FL-12; FLW-8 · **Depends on:** W1.2 · **Size:** S

| Code | Tests |
|---|---|
| `MaxConcurrentInstancesPerTenant`, applied in the claim from a count in the store | `TenantConcurrencyTests`: a tenant at its limit has its further instances wait, and another tenant's are claimed · the limit holds across two replicas |

**Done when:** one tenant cannot occupy the whole host.

### Phase W7 — The model node

#### W7.1 — The node on Prism Gateway

**Changes:** FL-6; GW-ADP-3 · **Depends on:** a released Prism Gateway, or its abstractions on the local feed · **Size:** M

| Code | Tests |
|---|---|
| `LlmExecutor` takes an `IModelGateway`, and builds a `ModelRequest` with the instance's tenant, the feature `workflow.node` and its tags. Model names are read as model references or route names. `llm.completed` takes tokens and cost from `ModelCallUsage`. The resolver-function constructor stays, and warns | `LlmExecutorGatewayTests`, with the gateway's scripted provider: the request carries tenant, feature and tags · the event carries the gateway's usage and cost · a quota refusal of the gateway fails the node with its code · with neither a gateway nor a resolver, start-up fails with the fix |

**Done when:** a workflow's model call is in the gateway's ledger with its instance as a tag, which is `PW-NODE`.

#### W7.2 — Pricing and drift, frozen

**Changes:** FL-6 · **Depends on:** W7.1 · **Size:** S

| Code | Tests |
|---|---|
| `IModelPricing` and `Prism:Llm:Pricing` marked obsolete, used only on the resolver path. The drift middleware off by default | `PricingFreezeTests`: on the gateway path the node's own pricing is not consulted · a configuration with pricing still starts, with a warning |

**Done when:** no new entry is needed in the node's price table for a new model.

#### W7.3 — The architecture rule, and the removal

**Changes:** FL-6; GW-ADP-3 · **Depends on:** W7.2 · **Size:** S

| Code | Tests |
|---|---|
| An architecture test over the workflow packages. One major version later: the resolver path, `IModelPricing`, the drift middleware and its baseline store are removed | `ModelClientRuleTests`: no type of the workflow packages makes an `IChatClient` except through `IModelGateway` or the obsolete resolver |

**Done when:** the rule is in the build, and the removal is scheduled in the change log with its version.

## 6. Compatibility

| Change | Breaks | How it is softened |
|---|---|---|
| Store interfaces gain erasure members | Nothing at compile time: they are default members that throw | A third party's store fails the new contract cases until it implements them |
| Event sequences assigned by the store | A third party's event store that expects sequences from the caller | The sequence on an appended envelope is ignored. The contract says so |
| A tenant argument on the control and approval services | Every caller of those services | The old overloads stay for one major version, marked obsolete, and work only under a tenant scope |
| The claim wins over the header | A deployment that relied on the header to choose a tenant for an authenticated caller | An option restores the old order for one major version, with a warning that names the risk |
| `MapWorkflowApi` needs a policy | A host that mapped the routes with no authorisation | The old overload stays, marked obsolete, and logs a warning at start-up |
| Configuration under `Prism:Workflow:` | Nothing: old keys are aliases | One warning for each old key in use |
| The model node on the gateway | Nothing in the first release: the resolver path stays | A warning; removal one major version later |
| `OnRejection`, ungated nodes, the initiator | Nothing: each defaults to today's behaviour | — |

The changes that soften with an obsolete overload make the release that carries them a minor release. Removing those overloads is the next major release.

## 7. Risks

| Risk | Sign that it is happening | Response |
|---|---|---|
| The reading was wrong where it was not run | The probe of Prism-Agents' work package 0.6 answers a question differently | Correct section 4 before the work package it affects starts. The probe's sixteen answers are an entry criterion of phase W4. *Revised 2026-12-24:* the probe ran on the implementation, and Prism-Agents' design 08 now depends on FL-4 |
| Edge cases found after the implementation | *Added 2026-12-24*, from Prism-Agents' [implementation status](../Prism-Agents/implementation/STATUS.md), section 2: a port request raised again by a replayed superstep gets a new identity (`PW-REQ-REPLAY`); a source that cannot serve a run's version during a rolling upgrade uses up the run's attempts (`PW-ELSEWHERE`); row-level security uses session settings of its own, where the suite proposes one pair (`PW-TENANCY`); a resumed port approval that never finished was seen about once in 4,000 runs under load (`PW-FL4`) | Each has an interim measure in Prism-Agents, marked in its code. They are to be fixed here, in a release after 1.0.0 or before it if the owner prefers |
| `LISTEN` and `NOTIFY` do not carry the load of transient events | Deltas arrive late under load, or a pooler in transaction mode drops the listening connection | Batch deltas in the publisher; require a direct connection for the listener, and say so in the operations guide; keep Redis as the option for large deployments |
| The tenant scope is an ambient value in a component whose neighbours forbid one | A call path is found that reaches a store with no scope | The stores refuse a call with no scope, so a missed path fails loudly in tests, not silently in production |
| The seven stores in Prism-RAG's plugin differ from what the contracts now ask | They fail the extended contracts | Expected: they are the starting point. Each failing case is fixed in the work package that owns its store |
| Framework 1.29 removes a hook that has no public equivalent | W0.1 cannot remove reflection for it | Keep the reflection for that hook, guarded by a probe case, and raise it with the framework's maintainers |

## 8. Decisions for the owner

| # | Decision | This document assumes |
|---|---|---|
| 1 | Do the PostgreSQL stores and the messaging adapter live with Prism AI Workflow? It was open question 1 of the simplification plan, which now records it as settled by this change, to be confirmed | Yes: two packages in the folder `products/Prism-Workflow`, started from the stores that Prism-RAG's plugin holds |
| 2 | Are the model node's own pricing and drift features frozen? It was open question 2 of the simplification plan, which now records it as settled by this change, to be confirmed | Yes, and the node takes its client from Prism Gateway |
| 3 | Is an ambient tenant scope acceptable in Prism AI Workflow, to avoid changing every store signature? | Yes. The alternative is a tenant argument on every store member, which is cleaner and breaks every store |
| 4 | Does the claim win over the header for the tenant of an HTTP request? | Yes, with an option that restores today's order for one major version |
| 5 | Is FL-4 on the path to Prism-Agents 1.0, or after it? | After it: every finding has an interim measure in Prism-Agents' host package. N13 is the exception to watch |
| 6 | Is the per-tenant limit of FL-12 wanted in Prism AI Workflow, given that Prism-Agents enforces its own at admission? | Yes, as a Should, for workflows that are not agents |
