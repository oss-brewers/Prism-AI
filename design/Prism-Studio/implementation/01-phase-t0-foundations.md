# Phase T0 — Foundations

**Goal:** a solution that builds with its gates on, building blocks of its own, and a host in which Prism Gateway, Prism AI Workflow and Prism-Agents are composed and healthy. No feature of Studio exists at the end of this phase.

**Work packages:** 6 · **Engineer-weeks:** 5 · **Needs:** `GW`, `PW`, `AG`; `RAG-TAG` for T0.6

| WP | Title | Size | Depends on |
|---|---|---|---|
| T0.1 | The solution, the build files and the commands | S | — |
| T0.2 | The pipeline and its gates | S | T0.1 |
| T0.3 | The architecture rules | S | T0.1 |
| T0.4 | The host composes the components | M | T0.1; `GW`, `PW`, `AG` |
| T0.5 | The receiving projects | S | T0.1 |
| T0.6 | Building blocks: the kernel, the infrastructure and the store | L | T0.4; `RAG-TAG` |

**Exit:** the host starts in a container with PostgreSQL, applies every component's migrations, and answers `/health/ready`. Prism-RAG's plan can name the folders its carve-out moves code into.

---

### T0.1 — The solution, the build files and the commands

**Requirements:** STU-PLT-6, STU-PLT-7, STU-PLT-8 · **Design:** design 01 · **Depends on:** — · **Size:** S

| | |
|---|---|
| Starts from | New. `products/Prism-Gateway` and `products/Prism-Agents` as models for the build files |
| Code | `Prism.Studio.slnx`; `global.json` (.NET 11); `Directory.Build.props` (`net11.0`, nullable, analyzers in `All` mode, warnings as errors, deterministic builds, the Apache-2.0 licence expression, package identifiers `PrismAI.Studio.*`); `Directory.Packages.props` with central versions, the suite's one Agent Framework version and the `Microsoft.Extensions.AI` version Prism Gateway needs; `nuget.config` with three local feeds and the public one; lock files. `build.ps1` with the targets `restore`, `feeds`, `build`, `format`, `verify`, `test-unit`, and a listing of every target with the work package that brings it. `build/feeds.ps1`, which runs each component's `pack-local` into `build/feeds/`. An empty `Prism.Studio.Abstractions` and its test project, so that the solution has something to build |
| Tests | `tests/build/Build.Tests.ps1`: a missing target says which work package brings it; `verify` fails on a seeded formatting fault and on a seeded warning |
| Verify | `./build.ps1 feeds`; `restore`; `verify`; `test-unit` |
| Done when | A clean clone builds with one command, in locked mode |

### T0.2 — The pipeline and its gates

**Requirements:** STU-PLT-8 · **Design:** design 09, section 5.4 · **Depends on:** T0.1 · **Size:** S

| | |
|---|---|
| Starts from | `.github/workflows/prism-gateway.yml` as the model; Prism Gateway's gate scripts under its `build/scripts` |
| Code | `.github/workflows/prism-studio.yml` (document 00, section 8). `build/coverage-thresholds.json` and the targets `coverage`, `coverage-gate`, `mutation`; `scan` (vulnerable packages, licences against `build/licences.allow.json`, secrets), `notices`, `deps-check`. The target `status`, which runs `tools/prism-studio-plan.py --check`, found relative to the product folder |
| Tests | `tests/build/Gates.Tests.ps1`: each gate fails on a seeded violation: coverage under the threshold, a licence not on the list, a pre-release package, a stale matrix |
| Verify | A pull request shows a green run; `./build.ps1 status` |
| Done when | A change that lowers coverage, adds a dependency with another licence, or leaves the matrix stale cannot be merged |

### T0.3 — The architecture rules

**Requirements:** STU-PLT-1 · **Design:** design 01, section 3; design 09, section 5.2 · **Depends on:** T0.1 · **Size:** S

| | |
|---|---|
| Starts from | New. `tests/PrismRag.ArchitectureTests` in Prism-RAG as the model for how rules are written |
| Code | `tests/Prism.Studio.ArchitectureTests`: `ReferenceRuleTests` with the ten rules of design 01, each written against project and assembly names so that it holds as projects appear, and each vacuously true until its subject exists; `StudioRunsNothingTests`: no type in a Studio assembly implements `IChatClient`, `IEmbeddingGenerator`, a search index, an executor of a run loop or a sandbox provider, and no project references a model provider's package. The target `arch` |
| Tests | Each rule has a companion test that builds a small offending assembly in memory and expects the rule to fail on it |
| Verify | `./build.ps1 arch` |
| Done when | The rules are in the pipeline before any code they could forbid is written |

### T0.4 — The host composes the components

**Requirements:** STU-PLT-3, STU-PLT-6 · **Design:** L11, sections 1 and 2 · **Depends on:** T0.1; `GW`, `PW`, `AG` · **Size:** M

| | |
|---|---|
| Starts from | New. Prism-Agents' reference host (`hosts/Prism.Agents.Host`) and its `IPrismAgentsComposition`, as the model for composing Prism AI Workflow under Prism-Agents |
| Code | `hosts/Prism.Studio.Host`: `StudioHostOptions` with `HostRoles` (`Design`, `Apps`, `Runtime`, `Context`, `Scheduler`, `Channels`); `AddPrismStudioHost()` in the order of L11, section 2: foundations, then Prism Gateway with its PostgreSQL store, then Prism AI Workflow with its PostgreSQL stores and messaging, then Prism-Agents with its stores and `UsePrismWorkflowHost()`. Options validated at start-up, each failure naming its key. `/health/live` and `/health/ready`. `hosts/Prism.Studio.Migrator` with `migrate --all`, which calls each component's own migrator in the order gateway, workflow, agents, then Studio's (none yet). `deploy/dev/compose.yaml`: the host and PostgreSQL. The authorisers of the components are their own defaults for now, which deny |
| Tests | `HostCompositionTests`: with the role `runtime`, the three components' services resolve and their health checks pass; with `design` alone and planes set to `Http`, no component assembly is loaded · `HostOptionsTests`: each invalid configuration fails start-up with the key named · `MigratorTests`: `--all` brings an empty database to the schemas `prism_gateway`, `prism_workflow`, `prism_agents` |
| Verify | `test-unit`; a container start against PostgreSQL, checked by `tests/Prism.Studio.E2E.Tests/HostStartsTests` |
| Done when | One container starts the three components in one process, on one data source, and reports ready |

### T0.5 — The receiving projects

**Requirements:** STU-ORG-1 · **Design:** document 00, sections 2 and 6 · **Depends on:** T0.1 · **Size:** S

| | |
|---|---|
| Starts from | The list of what Prism-RAG's work packages C3.1 to C3.5 move |
| Code | Empty projects, in the solution, each with the property that excludes it from the default build until its receiving package turns it on: `src/Canvas/Prism.Studio.Canvas` and its tests; `src/Runtime/Prism.Studio.Nodes`; `src/Modules/Identity`, `Design`, `Apps`, `Channels`, `Catalogue`, `Operate` with their contracts projects; `src/Plugins/Channels.*`, `Tools.*`; `src/Web/` (the folder). A file `RECEIVING.md` in each, which names the Prism-RAG folder it receives, the Prism-RAG work package that moves it, and the work package here that adapts it. A note to Prism-RAG's plan that its prerequisite `STU-T0` holds |
| Tests | `ReceivingProjectsTests`: every folder that Prism-RAG's plan names as a destination exists and builds empty |
| Verify | `./build.ps1 verify` |
| Done when | Prism-RAG's carve-out has somewhere to move each folder to |

### T0.6 — Building blocks: the kernel, the infrastructure and the store

**Requirements:** STU-PLT-2, STU-SEC-1 · **Design:** L02, sections 1 and 2; L11, section 3 · **Depends on:** T0.4; `RAG-TAG` · **Size:** L

| | |
|---|---|
| Starts from | At Prism-RAG's fixed-point tag: `PrismRag.SharedKernel` (33 files); of `PrismRag.Infrastructure`: `Persistence/*` (conventions, `ModuleDbContext`, unit of work, schema version, database availability), `Tenancy/WorkspaceScope.cs`, `WorkspaceData.cs`, `Dispatching/*`, `Messaging/Outbox.cs`, `OutboxDispatcher.cs`, `Inbox.cs`, `Jobs/*`, `Api/*` (conventions, endpoint modules, problem mapping, idempotency, request protection, web security), `Hosting/*`, `Localization/*`, `Security/PatternRedaction.cs`, `SecretRedaction.cs`, `Http/GuardedHttp.cs`, `Telemetry/*`; and the PostgreSQL queue plugin's leased jobs and leases, with their tests |
| Code | A fork, by copy with the tag recorded in each project's `ORIGIN.md`: `Prism.Studio.Kernel` and `Prism.Studio.Infrastructure`, renamed. Not taken: the parser host, the plugin host, text and token helpers, search and blob ports. Changed on arrival: the tenant is `WorkspaceId(string)`; the row-level security helper and the connection interceptor use the settings of L02, section 2, and the role `prism_studio_app`; `SystemScope.Begin(reason)`; jobs and leases are tables of Studio's own (`jobs`, `leases`), not a plugin; the configuration root is `Prism:Studio:`; telemetry names are Studio's. `Prism.Studio.Stores.PostgreSql`: the data source shared with the components, the migration runner with embedded SQL files, `0001_infrastructure.sql` (the schema, the two functions, `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`, `jobs`, `leases`, `settings`). The migrator applies it after the components'. The target `test-component` |
| Tests | The forked projects' own tests, renamed · `TenancyInterceptorTests`: the settings are local to a transaction; a pooled connection never carries a tenant · `RowLevelSecurityTests`: with forced row-level security on a fixture table, a second workspace reads and writes nothing of the first; the system scope does, and is recorded · `LeaseTests`, `JobQueueTests`: fencing, expiry, fairness across workspaces · `OutboxTests`: a message is written if and only if its transaction commits |
| Verify | `test-unit`, `test-component`, `arch` |
| Done when | Studio has a kernel, an infrastructure and a schema of its own, with no reference to a Prism-RAG package. The fork's origin is recorded, so that a later fix in either product can be carried to the other by hand |
