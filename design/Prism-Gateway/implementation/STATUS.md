# Implementation Status

**Date:** 2026-12-30 · Built on .NET 11, with version 1.0.0 in the source since 2026-12-29 (1.0.0-alpha.1 before); nothing is released. Of 62 work packages, 45 are done, 13 in review, 2 in progress and 2 not started. *Revised 2026-12-30:* the prerequisite `RAG-1.0` and what waited on it are brought into line with the owner's decision, taken before any release, that Prism-RAG is the suite's context layer (sections 2, 3 and 4); no work package changed its state.

**Where things are.** The code is in the folder `products/Prism-Gateway` of the Prism-AI monorepo, which is also published on its own as the repository `oss-brewers/Prism-ModelGateway`: `src/` (with the operator console in `src/Prism.Gateway.WebUI`), `tests/`, `samples/`, `build/`, `deploy/` and the user documentation in `docs/`. This plan, the requirements, the architecture, the design and their scripts are in `design/Prism-Gateway` of the monorepo (moved there by the owner on 2026-12-23, first to `docs/Prism-Gateway`, then to `design/Prism-Gateway` with the requirements under `product/requirements`). **Paths** in code type in this plan are relative to `Prism-Gateway`, except those that begin with `product/` (the requirements, in `product/requirements/`), `architecture/`, `design/`, `implementation/` or `tools/`, which are relative to `design/Prism-Gateway`. `.github/workflows/` is at the monorepo's root.

This file says where every work package of the [plan](README.md) stands. A work package is *Not started*, *In progress*, *In review* or *Done*. Whoever takes one sets its row. A deviation from the plan or from the design is logged in section 4, and the plan or the design is corrected in the same change.

## 1. Summary

| Phase | Work packages | Engineer-weeks | Not started | In progress | In review | Done |
|---|---|---|---|---|---|---|
| 0 Foundations and proofs | 7 | 5.5 | 1 | 0 | 1 | 5 |
| 1 Asking for a model | 13 | 14 | 0 | 0 | 0 | 13 |
| 2 Providers | 7 | 8 | 0 | 0 | 4 | 3 |
| 3 Usage, cost and quotas | 7 | 10.5 | 0 | 0 | 0 | 7 |
| 4 Tenancy and storage | 6 | 9.5 | 0 | 0 | 1 | 5 |
| 5 Security and management | 5 | 5.5 | 0 | 0 | 0 | 5 |
| 6 Observability, hosting and tooling | 9 | 10.5 | 0 | 0 | 2 | 7 |
| 7 Adoption and release | 8 | 9 | 1 | 2 | 5 | 0 |
| **Total** | **62** | **72.5** | **2** | **2** | **13** | **45** |

## 2. What must arrive from outside

| Name | What it is | State on 2026-12-23 |
|---|---|---|
| `RAG-1.0` | Prism-RAG 1.0 released: the code that is extracted, and the two kits frozen at that commit | Built, in review; not released. *Updated 2026-12-30:* withdrawn as a release to wait for. Before anything was released, the owner decided that Prism-RAG is the suite's context layer, so no Prism-RAG 1.0 is released as the platform that held the model gateway; that platform is kept under the tag `prism-rag-platform-fixed-point` (`3c02b3e1`), not released. **For the extraction (WP-0.7, WP-7.6):** the code to extract and the commit to freeze the two kits at are the tag's. The Models module and `TCK-MODEL-CHAT` and `TCK-MODEL-EMBED` are in the tag, and Prism-RAG's current code has none of them, so nothing outside is waited for. **For the adoption (WP-7.2):** Prism-RAG has moved to the gateway in its code, before any release (its work packages C2.1 to C2.3, done) |
| `AG-P1` | Prism-Agents has reached phase 1 of its own plan, so that there is a consumer to build and test | Specified, not built. *Updated 2026-12-30:* reached. Prism-Agents is built on the gateway's packages from its local feed (of the 13 work packages of its phase 1, 12 are done and 1 is in review); not released |
| `PW-NODE` | A release of Prism AI Workflow whose model node can take its client from a service | Built, not released: the model node takes `IModelGateway` (Prism AI Workflow's FL-6, on 1.0.0-alpha.1 from this folder's `build/local-feed`). *Updated 2026-12-30:* on 1.0.0 from the same feed since 2026-12-29; still not released |

## 3. Work packages

### Phase 0 — Foundations and proofs

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 0.1 | Repository, solution and build files | S | — | Done |
| 0.2 | The pipeline and its gates | M | 0.1 | In review |
| 0.3 | Abstractions: requests, errors, options and composition | M | 0.1 | Done |
| 0.4 | Architecture rules | S | 0.3 | Done |
| 0.5 | The probe of Microsoft.Extensions.AI | S | 0.1 | Done |
| 0.6 | The testing package, first slice | M | 0.3 | Done |
| 0.7 | Extraction spikes | M | 0.1, RAG-1.0 | Not started — *Updated 2026-12-30:* it no longer waits for a release of Prism-RAG, which is not made of that code. Its source and the two kits are fixed under the tag `prism-rag-platform-fixed-point` (section 2), so it waits on nothing outside. Before: waits for RAG-1.0 |

### Phase 1 — Asking for a model

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 1.1 | The provider interface, connections and their sources | M | 0.3 | Done |
| 1.2 | The catalogue and descriptors | M | 1.1 | Done |
| 1.3 | Routes, defaults and resolution | M | 1.2 | Done |
| 1.4 | The client cache and the transport | L | 1.3 | Done |
| 1.5 | The chat pipeline: order, context and streaming | L | 1.4, 0.7 | Done |
| 1.6 | Parameters | S | 1.5 | Done |
| 1.7 | Capability checks | S | 1.5 | Done |
| 1.8 | Retry and timeouts | L | 1.5 | Done |
| 1.9 | Fallback and the deadline | M | 1.8 | Done |
| 1.10 | Rate limiting and lanes | M | 1.5 | Done |
| 1.11 | The embedding pipeline | M | 1.8, 1.10 | Done |
| 1.12 | Reranking | S | 1.8 | Done |
| 1.13 | Token counting | S | 1.2 | Done |

### Phase 2 — Providers

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 2.1 | The conformance package and the chat suite | L | 1.5, 1.8 | Done |
| 2.2 | The embedding and reranking suites | M | 2.1, 1.11, 1.12 | In review |
| 2.3 | The Anthropic provider | M | 2.1, 0.7 | In review |
| 2.4 | The OpenAI provider and compatible endpoints | L | 2.2, 0.7 | In review |
| 2.5 | The Ollama provider | M | 2.2, 0.7 | In review |
| 2.6 | The connection check | S | 2.3 | Done |
| 2.7 | A third party's provider | S | 2.1 | Done |

### Phase 3 — Usage, cost and quotas

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 3.1 | The usage record and metering | L | 1.5, 1.9, 1.11 | Done |
| 3.2 | Prices and cost | M | 3.1 | Done |
| 3.3 | The recorder | L | 3.1 | Done |
| 3.4 | Store interfaces and the in-memory stores | L | 3.3 | Done |
| 3.5 | Reading usage, and sinks | M | 3.4 | Done |
| 3.6 | Quotas and warnings | L | 3.4 | Done |
| 3.7 | With no store | S | 3.5, 3.6 | Done |

### Phase 4 — Tenancy and storage

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 4.1 | Tenants and their settings | L | 3.4 | Done |
| 4.2 | The PostgreSQL schema, migrations and roles | L | 3.4 | Done |
| 4.3 | The PostgreSQL stores | XL | 4.2 | In review |
| 4.4 | The tenant isolation suite | M | 4.3, 4.1 | Done |
| 4.5 | Retention, forgetting, deletion and export | M | 4.3 | Done |
| 4.6 | Rolling upgrade | S | 4.3 | Done |

### Phase 5 — Security and management

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 5.1 | Secrets and the endpoint guard | M | 1.4, 4.1 | Done |
| 5.2 | Redaction and content capture | M | 1.5, 4.1 | Done |
| 5.3 | Management operations and authorisation | L | 3.5, 4.5, 2.6 | Done |
| 5.4 | Audit | S | 5.3 | Done |
| 5.5 | Failing closed, and what leaves the deployment | M | 5.1, 5.3 | Done |

### Phase 6 — Observability, hosting and tooling

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 6.1 | Traces, metrics and logs | L | 3.1, 1.9, 1.10 | Done |
| 6.2 | Health checks | S | 4.3, 2.6 | Done |
| 6.3 | The command-line tool | M | 5.3, 4.2 | Done |
| 6.4 | The server package: model routes | L | 3.6, 5.2 | Done |
| 6.5 | The server package: management routes and the reference host | M | 6.4, 5.3 | Done |
| 6.6 | Record and replay | S | 0.6 | Done |
| 6.7 | Samples and the quick start | S | 2.3, 3.5 | Done |
| 6.8 | Documentation | L | all of the above | In review |
| 6.9 | The operator console | M | 6.5 | In review |

### Phase 7 — Adoption and release

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 7.1 | Prism-Agents on the gateway | M | 3.1, 0.6, AG-P1 | In review |
| 7.2 | Prism-RAG's adapter and its source of connections | L | 5.3, RAG-1.0 | In review — *Updated 2026-12-30:* built in Prism-RAG before any release, in one step and without a source of connections (the open items below) |
| 7.3 | Prism AI Workflow's model node | S | 3.1, PW-NODE | In review — built in Prism AI Workflow, not released |
| 7.4 | Performance on the reference deployment | L | 4.3, 6.4 | In review |
| 7.5 | The conformance, version and platform matrices | M | 2.5, 4.4 | In progress |
| 7.6 | Parity and the extraction record | S | 0.7, 2.5, 6.1 | Not started — waits for WP-0.7 |
| 7.7 | The security review | M | 5.5, 4.4 | In progress — the review needs an independent reviewer |
| 7.8 | Release engineering and the release check | M | 0.2, all | In review |

## 4. Deviations

Each entry: the date, the work package, what the plan or the design said, what was done instead and why. The design and plan documents were corrected on 2026-12-23 for the entries down to the one on `/v1/models` (each corrected document opens with a "Revised 2026-12-23" line). The entries after it, from the roll-up sums on, were carried into the design and plan documents the same day, on the same "Revised 2026-12-23" lines.

| Date | WP | The plan or design said | Done instead, and why |
|---|---|---|---|
| 2026-12-23 | 0.1 | `AnalysisLevel` latest-all | latest-recommended, with reasoned suppressions in `.editorconfig`. Latest-all floods the build with style rules that the design does not ask for |
| 2026-12-23 | 0.1 | One public type per file | Closely related types share a file (the error model, the store contracts, the options) |
| 2026-12-23 | 0.1 | Microsoft.Extensions.* 10.0.x (architecture §9) | 11.0.0: Microsoft.Extensions.AI 11.0.1 requires the 11.0 line. System.Text.Json pinned to 11.0.1, because 11.0.0 has two high advisories (GHSA-jhxf-6qff-p2jg, GHSA-mr7c-36pq-2g89). Microsoft.Bcl.Cryptography pinned to 11.0.1 for the same advisory. Microsoft.AspNetCore.TestHost and JwtBearer are 10.0.15, since no 11.0 exists |
| 2026-12-23 | 0.1 | SDK 10.0.400 | `global.json` pins 10.0.400 with `rollForward: latestPatch`; the machine has 10.0.405 |
| 2026-12-23 | 0.1 | `net10.0` and SDK 10.0.400 | `net11.0` and SDK 11.0.100 (`rollForward: latestPatch`), the owner's rule that every component of the suite targets .NET 11. The image builds on `mcr.microsoft.com/dotnet/sdk:11.0.100` and runs on `aspnet:11.0`. Packages moved: Microsoft.Extensions.* and System.* 11.0.0 → 11.0.1; Microsoft.AspNetCore.TestHost, Microsoft.AspNetCore.OpenApi (test only) and Microsoft.AspNetCore.Authentication.JwtBearer 10.0.15 → 11.0.1; Microsoft.Extensions.AI, .Abstractions and .OpenAI 11.0.1 → 11.1.0 (the probe observes the same on 11.1.0: `tests/Prism.Gateway.Probe/results/11.1.0/summary.txt`); Microsoft.Extensions.TimeProvider.Testing 11.0.1 → 11.1.0. On `net11.0` the abstractions of dependency injection, hosting, logging and options are in the shared framework, so `Prism.Gateway.Abstractions` and `Prism.Gateway` no longer reference those packages (NU1510). The new rule CA2026 replaced `JsonDocument.Parse(...).RootElement` with `JsonElement.Parse`. ASP.NET Core 11 writes OpenAPI 3.2 by default: the committed `docs/reference/openapi.json` is kept on 3.1 (now 3.1.2, its tags sorted), which the console's type generator reads. The probe also has a record for 11.0.0, the lowest version the nightly matrix builds |
| 2026-12-23 | 0.3 | Options validated by one validator per section, failures returned | One validator over every section. At start-up it throws `GatewayConfigurationException` with every error, so whichever service reads the options first reports them. A reload at run time is logged and never fails a call (design 01 §6), and the price table keeps the table in effect (design 04 §4) |
| 2026-12-23 | 0.3 | `ModelException.ProviderRequestId` and `Detail` init-only | Settable, so that the provider error map can stamp them on an exception it has made |
| 2026-12-23 | 0.4 | NetArchTest | Reflection and source inspection; NetArchTest is not needed for these rules |
| 2026-12-23 | 0.5 | Probe P3: the last update carries the response id and the message id of the update before | In Microsoft.Extensions.AI 11.0.1, an update with a message id puts its `AdditionalProperties` on the message. The gateway's usage update therefore carries the response id and no message id, so `GetGatewayUsage()` works on the assembled response. Recorded in `tests/Prism.Gateway.Probe/results/11.0.1/summary.txt`. Design 02 §3 needs this correction |
| 2026-12-23 | 1.5 | The span `prism.gateway.call` is made by `UsageMeteringChatClient` | Made by `QuotaChatClient`, the outermost per-request decorator, so that a call refused by a quota also has its call span (design 07 §2 asks for that) |
| 2026-12-23 | 1.8 | Retry retries whatever is `Retryable` | Retry retries only `ModelThrottledException`, `ModelTimeoutException` and `ModelUnavailableException`, as design 02 §5.1 lists. A gateway check (`gateway.unavailable`) or a quota says `Retryable` to the consumer, not to the retry decorator |
| 2026-12-23 | 2.1 | `ProviderErrorMap` and `ErrorMappingChatClientBase` in the conformance package | In the abstractions (`Prism.Gateway.Providers`): provider packages may reference only the abstractions and their SDK (document 00 §3.1). `FailedResponseObserver` was added there too, for SDKs that hide response headers (Anthropic, OllamaSharp) |
| 2026-12-23 | 2.1 | `ConformanceEndpoint` on WireMock.Net | An `HttpMessageHandler` given to the provider as its transport. It speaks the three wire protocols, sees every request, needs no socket, and proves that the transport is used |
| 2026-12-23 | 2.1 | The check of a cut-off stream in each provider package | In `ErrorMappingChatClientBase`, which every package derives. The suite found that the OpenAI SDK completes a truncated stream silently |
| 2026-12-23 | 2.3 | Temperature and seed reach the provider | The Anthropic SDK 13.13.0 has no temperature or seed parameter, and it signs requests with `Authorization: Bearer` rather than `x-api-key`. The chat suite's parameter case can be narrowed per provider (`ParametersOnTheWire`) |
| 2026-12-23 | 2.7 | The sample references published packages from the local feed | The sample keeps project references in the solution; `samples/ThirdPartyProvider.PackageCheck`, a project of its own outside `tests/`, builds and tests it against `PrismAI.Gateway.*` packages from `build/local-feed`. `./build.ps1 test-sample-packages` packs only the four packages it uses and restores into a folder of its own |
| 2026-12-23 | 3.5 | `GatewayStoreMode` and the in-memory store are the library's default | Kept, per the owner's decision of 2026-12-23: PostgreSQL is the SQL backend and the default of every shipped host (reference host, CLI, samples, integration tests); the library keeps its in-memory stores as the fallback that needs no setup (GW-DX-1) |
| 2026-12-23 | 3.7 | With no store, the pipeline holds no quota decorator (plan) | `QuotaChatClient` is always present (design 02 §1 holds over the plan); with no store it checks no quota. `NoStoreModeTests` asserts that |
| 2026-12-23 | 4.2 | Six tables | Eight. `schema_history` keeps the checksum of each applied script so that a changed script stops the migrator. `rollup_state`, one row and no tenant's data (so no tenant policies), records the span of recorded times the daily roll-up covers |
| 2026-12-23 | 5.2 | Captured content passes the redactor for `Telemetry` | A client captures content only when no redactor is registered, or when outbound redaction is on, so that what is captured is what was redacted. Otherwise it captures none, as design 06 §9 allows |
| 2026-12-23 | 6.1 | `AddPrismGatewayInstrumentation` on the OpenTelemetry builders | The core references no OpenTelemetry package, so a host adds `GatewayTelemetryNames.SourceName` with `AddSource` and `AddMeter` |
| 2026-12-23 | 6.3 | The tool's configuration | `--set key=value` overrides configuration. `migrate` reads `--connection` or `Prism:Gateway:Stores:PostgreSql:OwnerConnectionString`. `tenants export` writes `<folder>/<tenant>.zip`. `--to` is exclusive. The operator from `--as` goes into each audit record's details |
| 2026-12-23 | 6.4 | Error codes of the catalogue only | An unauthenticated request answers 401 with `gateway.unauthenticated`, which is not in the error catalogue. A stream limit per caller answers 429 `model.rate_limited`. A failure after the first streamed update is sent as a final SSE error event |
| 2026-12-23 | 6.5 | Export streams with bounded memory | The server builds the ZIP in memory before sending it |
| 2026-12-23 | 6.4 | `/v1/models` lists every connection of the tenant | It lists the connections in configuration and the registered default connections; a host connection source's connections are not listed |
| 2026-12-23 | 4.3 | Sums read `usage_daily` for days that ended more than 24 hours ago | They do (`PostgreSqlStoreOptions.SumsFromRollup`, on by default), and only inside the span `rollup_state` says the roll-up covers, and not at all when a record of those days was recorded after the roll-up last ran. Without that guard a sum would be wrong on a database whose roll-up had not run, or after a late record. A sum that filters or groups by a tag reads the records |
| 2026-12-23 | 4.5 | A scheduled retention service | None: design 04 §11 and design 05 §8 give retention to `prism-gateway usage purge`, run by the operator's scheduler. With the owner's connection (`--connection`) it first drops the monthly partitions wholly past the deployment's period, then purges tenant by tenant |
| 2026-12-23 | 4.5 | The in-memory ledger keeps the ids of evicted records | It drops them with the records, so that a process that runs for months holds a bounded set. It also keeps its records in time order as they arrive: re-sorting the whole list on every append past `MaxRecordsPerTenant` cost about 100 µs a record |
| 2026-12-23 | 4.6 | The migrator refuses a destructive minor script | `GatewayMigrator.FindDestructive` finds DROP, RENAME, a change of column type and TRUNCATE; `RollingUpgradeTests` holds every script after a major's baseline to it, so a destructive script fails the build rather than a deployment. A reader refuses a usage record whose `format_version` is newer than it reads |
| 2026-12-23 | 3.3 | The recorder keeps every record pending until a counter read acknowledges it | It keeps pending amounts only while an enabled quota gate is registered, and drops a record at commit otherwise. With a ledger and quotas off, the pending list grew without bound and slowed the recorder (found by the performance tier) |
| 2026-12-23 | 5.5 | Timeouts at each call site | `TimeoutInventory` (public, in `Prism.Gateway.Diagnostics`) states every bound once; the call sites read it. `TimeoutCoverageTests` holds each default equal to its option's, every I/O interface of the abstractions to a row, and the source free of literal timeouts |
| 2026-12-23 | 6.1 | Logs carry a scope | The scope is opened by the metering decorators, one per model, so a fallback logs under the model it called. The `OpenTelemetryChatClient` and embedding generator beneath get no logger: they logged each failure a second time, with its stack trace, against design 07 §4 |
| 2026-12-23 | 6.5 | The OpenAPI document generated at build | Generated by `OpenApiDocumentTests` from the mapped routes (`Microsoft.AspNetCore.OpenApi`, a test-only reference) and committed at `docs/reference/openapi.json`; the test is the gate. The model routes are mapped through the delegate overloads, with names and summaries, so that they appear in it |
| 2026-12-23 | 1.5 | Agent Framework at the version of the plan | 1.29.0, the suite's pin, a test-only reference. The Prism-Agents probe showed it runs on Microsoft.Extensions.AI 11.0.1 |
| 2026-12-23 | 2.4 | `AddOpenAICompatible(name)` registers the connection | It did not; it does now. A connection in configuration that names no provider takes the provider of a connection a builder method registered under the same name |
| 2026-12-23 | 0.2 | Coverage collected by the test platform's own extension | `Microsoft.Testing.Extensions.CodeCoverage` is under Microsoft's proprietary licence terms. The licence gate allows it in test projects only and fails if a shipped project uses it. The owner approved this exception on 2026-12-23 |
| 2026-12-23 | 4.3 | The tenant is set by `SELECT set_config(...)` at the head of a batch (design 05 §5) | By `CALL prism_gateway.enter_session(...)`, a procedure in the baseline migration, so that every operation of design 05 §9 is one round trip (it was three, and the quota read four). The 1.0 baseline was amended, as for `rollup_state`: a database migrated with the earlier baseline fails the checksum and is recreated. Design 05 is corrected |
| 2026-12-23 | 4.3 | `StoreTimeBudgetTests` enforce the time budget | They always enforce one round trip per operation (a proxy counts them on the wire); the times are enforced only with `PRISM_GATEWAY_REFERENCE_DEPLOYMENT=1`, since a container on a developer's machine is not the reference deployment |
| 2026-12-23 | 4.4 | Every table of `prism_gateway` is inspected | `rollup_state`, `schema_info` and `schema_history` are exempt from `SchemaInspector`: they hold no tenant's data |
| 2026-12-23 | 5.5 | The store's health check relies on cancellation | It stops waiting at `TimeoutInventory.Probe` itself: Npgsql ignored cancellation while the server did not answer, so readiness lagged a paused database by up to 50 s |
| 2026-12-23 | 5.5 | The closed-network case runs where the egress test runs | It needs Docker in the Security tier: the reference host's image on a Docker `--internal` network, with every route exercised |
| 2026-12-23 | 6.5 | The image tests on Testcontainers | They drive the docker CLI, since they need an internal network and containers on two networks; the scripted provider is nginx with canned answers in OpenAI's form. The build stage pins `sdk:10.0.405`, the band `global.json` asks for |
| 2026-12-23 | 6.5 | The reference host's providers | It also registers `openai-compatible`, so that configuration can name compatible endpoints; without it the host refused to start with such a connection |
| 2026-12-23 | 6.5 | The image holds the host | It also holds the command-line tool (`prism-gateway` on the path), so that the same image runs the migration, and the operator console of WP-6.9 under `/ui`. `deploy/` holds a Compose stack and `deploy.ps1`: PostgreSQL with verified TLS from a CA made by `init`, logins created before the migration so that it runs as a role that is not a superuser, and bearer tokens signed by a local key or a named identity provider. The image is published as `ghcr.io/oss-brewers/prism-modelgateway` by the workflow of Prism-ModelGateway, whose token can write a package linked to it |
| 2026-12-23 | 6.5 | The management routes in the OpenAPI document | Named, tagged and typed; the usage routes bind their query string with `[AsParameters]` so that it is documented, and still parse it themselves so that a malformed value answers the gateway's 400 |
| 2026-12-23 | 6.8 | The API reference built by the documentation tool | Written by `ApiReferenceTests` from reflection and the XML documentation files into `docs/reference/api`; `tools/prism-gateway-docs.py --check` checks each type of a public-API baseline against the pages |
| 2026-12-23 | 6.9 | (a new work package) | The operator console, by the owner's decision (GW-SRV-5). TypeScript 5.9, since `openapi-typescript` needs 5.x; a router of its own over the History API; a version conflict is the route's 412; a `pretest` step reads the installed files once, since a scanner held the first read after `npm ci` past Vitest's start-up limit |
| 2026-12-23 | 0.2 | Mutation testing with Stryker | The scope is `build/mutation-scope.json`; a type within a file is mutated through a character span that `build.ps1` works out on every run; the bar of 70% applies to each area; Stryker's runner for Microsoft.Testing.Platform is a preview; mutants in `QuotaGate.AdmitAsync` and `CheckAsync` are dropped by Stryker (CS0165). The tool manifest holds Stryker only: the coverage gate reads Cobertura itself, so ReportGenerator is not needed |
| 2026-12-23 | 0.2 | The image built and scanned in the pipeline | A nightly `image` job builds it with fresh base images (`--pull`) and scans it with Trivy, run from its own pinned image rather than a third-party action; the pull-request job also runs the documentation check and `webui`, and the nightly packing job `test-sample-packages` |
| 2026-12-23 | 2.5 | The kit's chat suite against the reference models | The suite scripts exact answers, so the live run is `OllamaLiveChatConformance`, opted into with `PRISM_GATEWAY_OLLAMA_ENDPOINT`; the embedding suite runs unchanged. Models cannot be pulled by digest, so the pulled digests are checked against pinned values; the nightly job uses `ollama/ollama:0.40.21` |
| 2026-12-23 | 7.7 | T4 held by construction in the default provider | The default provider matched a tenant's section ignoring case, so tenant `TENANT-A` read `tenant-a`'s secrets; it now matches exactly. `SecretProviderConformance` in the kit holds a host's provider to the same rule |
| 2026-12-23 | 7.7 | T15: a connection without verified TLS is refused | The check also covers an `NpgsqlDataSource` that the host registers, which it skipped |
| 2026-12-23 | 7.7 | F-2: a host that allows tenant endpoints writes its own guard | `PublicEndpointGuard` ships as a reference guard: `https`, port 443 unless the host names others, no local names, and every resolved address a public unicast address |
| 2026-12-23 | 0.1 | The plan and the code in one folder | The owner moved `requirements/`, `architecture/`, `design/`, `implementation/` and `tools/` out of `Prism-Gateway`, now to `design/Prism-Gateway` with the requirements under `product/requirements`. `build.ps1` finds them at `../design/Prism-Gateway`, so `status` and `release-check` run in the monorepo and say so elsewhere; the documentation tool finds the code from its own place. Packages take `LICENSE` from beside the build files or one folder up, so that both repositories pack it |
| 2026-12-30 | 0.7, 7.2, 7.6 | Decision G8 and GW-PLT-9: the extraction starts "after Prism-RAG 1.0 has shipped", from the code "as released in Prism-RAG 1.0", with the two kits frozen at the commit of that release. Plan 08, WP-7.2: Prism-RAG adopts the gateway "under its own plan, after its release 1.0", in two releases, with `WorkspaceConnectionSource` | The owner stated on 2026-12-30 that nothing of the suite is released and that Prism-RAG's change into the context layer is a decision taken before release. No Prism-RAG 1.0 is released as the platform that held the model gateway; it is kept under the tag `prism-rag-platform-fixed-point`, which is now the source of the extraction and the commit of the frozen kits. Prism-RAG moved to the gateway in its code before any release and removed its own gateway (its work packages C2.1 to C2.3): one step, no release with two paths, and no source of connections, since its Models module and its tables are gone and connections are kept in the gateway's stores. No code of the gateway changed and no work package changed its state. Corrected in the requirements (G8, GW-PLT-9, GW-ADP-2, section 12, open questions 1 and 3), the architecture, design 08 and 09 (ADR-005), plan README, 00, 01 (WP-0.7) and 08 (WP-7.2, WP-7.6), each on a "Revised 2026-12-30" line. Not corrected, because they are generated or are scripts: design 11 and plan 09 (unchanged by this), `tools/prism-gateway-plan.py` (its text for `RAG-1.0` and `AG-P1`), `build.ps1 test-parity` (its message still says "waits for RAG-1.0") and the placeholder job `downstream-agents` of the pipeline |

**Open items of the work packages not yet done.**

| WP | Open |
|---|---|
| 0.2 | The workflow (`.github/workflows/prism-gateway.yml`) has never run on GitHub: the account's billing blocks every job. `test-parity` waits for WP-0.7, signing for a certificate (deferred by the owner), and the weekly bench is a placeholder |
| 2.2 | The nightly conformance matrix runs only once the workflow runs |
| 2.3, 2.4, 2.5 | `ExtractionParityTests` wait for the frozen kits of WP-0.7. The Ollama suites passed against the reference models in a local container; the nightly job has not run |
| 4.3 | The time budget of design 05 §9 on the reference deployment (WP-7.4). On a developer's machine, p95: quota read 12.6 ms (budget 3), settings read 13.6 (3), flush 25 (15), 31-day sum 21 (20) |
| 6.8 | The review: a reader who was not on the project follows the quick start and each operations procedure on a clean machine (GW-DX-2) |
| 6.9 | An operator has not yet administered a tenant with the console in a browser against a deployment; `webui` in the pipeline has not run |
| 7.1 | The downstream job that builds Prism-Agents against the packages: Prism-Agents has no code yet (`AG-P1`). *Updated 2026-12-30:* Prism-Agents has code and builds against the gateway's packages from its own local feed (`AG-P1`, section 2); the job `downstream-agents` of the pipeline is still the placeholder |
| 7.3 | Built in Prism AI Workflow on 2026-12-23 (its change log, Unreleased): `ModelClientRuleTests` and the ledger test (`ModelNodeGatewayTests`) pass locally. Prism AI Workflow is not released, and no pipeline of the monorepo builds it yet; a stable release of it waits for a published gateway (NU5104) |
| 7.2 | The adapter in Prism-RAG (its own plan). *Updated 2026-12-30:* built there before any release, as phase C2 of its context-layer plan (three work packages, done): `GatewayModelResolver`, the adapters for the gateway's host interfaces, the reranking client as an `IRerankModelProvider`, and the gateway's PostgreSQL stores; its own gateway is removed and the gateway is its only path. Not built, because Prism-RAG's design changed: `WorkspaceConnectionSource`, and a release with both paths. `ConnectionSourceConformance` is in the gateway's conformance package and has no implementation in Prism-RAG to prove. Open: a reviewer confirms "Done when" (Prism-RAG's suites pass on the gateway path) against Prism-RAG's own status, and decides what becomes of the connection-source item |
| 7.4 | The four budgets pass on a development machine (BenchmarkDotNet, short job); the reference deployment of design 10 §8 has not been provisioned |
| 7.5 | The matrices are defined in the workflow; none has run |
| 7.7 | The draft at `build/release/records/security-review-draft.md` walks T1 to T17. Findings F-1 to F-4 and F-6 to F-8 are proposed closed, each with its tests; F-5 (signing, bill of materials and the release vulnerability gate passing) is open. An independent reviewer grades and signs it |
| 7.8 | `release-check` passes every check but one proving test, `ExtractionParityTests`, which waits for WP-0.7 |

## 5. Requirements that slipped

None yet. A Should that moves to a later 1.x release is listed here with its reason, as release criterion 1 of the requirements asks.
