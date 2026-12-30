# Phase C7 — Baseline and Release

**Goal:** the context layer is releasable: one migration baseline, a search schema that every provider carries, deployment assets for four hosts, the requirement suites passed, the documents rewritten, and release 1.0.

**Work packages:** 6 · **Engineer-weeks:** 6 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| C7.1 | One baseline | M | C4, C5, C6.1, C6.5 |
| C7.2 | The index schema on every provider | S | C5.4, C5.6, C6.3 |
| C7.3 | Deployment assets and images | S | C6.6 |
| C7.4 | The requirement suites | L | C7.1 to C7.3 |
| C7.5 | Documents | M | C6.6 |
| C7.6 | Release 1.0 | M | C7.4, C7.5 |

**Exit:** milestone *Release*: the release criteria of the requirements, section 12.

**Carried from phase C6.** These were left open by [phase C6](07-phase-c6-access-and-contract.md) and are done in this phase:

| Item | From | Taken by |
|---|---|---|
| Datasets' `parsing_mode` converted to template pins; `ParsingMode` leaves the contracts and the dataset routes take and give pins | C4.4, then C6.6 | C7.1 |
| The application's database role renamed from `prismrag_app` to `prism_rag_app`, with the deployment scripts and Prism Gateway's role | C6.1 | C7.1, and C7.3 for the assets |
| `SchemaGuardTests.An_old_host__runs_against_a_newer_minor_version` run as the application's role, which Prism Gateway accepts | C6.1 | C7.1 |
| Forgetting a user as an operation resource above 10,000 rows (L07, section 5.3); it runs in the request until then | C6.4 | Not yet given to a package: the owner's choice |
| The engine (the modules and the infrastructure) packaged, so that `PrismAI.RAG.Server` can be packed | C6.6 | C7.3 or C7.5, before C7.6 packs it |
| The Python client built from the description (`python-client`, which needs Docker), and the client contract checked for it | C6.6 | C7.6 |
| A completeness check of the search index for the providers other than PostgreSQL, for records of datasets whose rows are gone | C6.5 | C7.2 |

Where they stand: the parsing-mode conversion, `ParsingMode` leaving the contracts and the role `prism_rag_app` are done (C7.1, the assets in C7.3); `SchemaGuardTests` as the application's role and the Python client need the database tiers and Docker (C7.4, C7.6); the engine's packages are done (C7.3); the completeness check is done (C7.2); forgetting a user above 10,000 rows remains the owner's choice.

---

### C7.1 — One baseline

**Requirements:** RAG-PLT-3 · **From:** K7.1 · **Depends on:** C4, C5, C6.1, C6.5 · **Size:** M

| | |
|---|---|
| Starts from | `BuildingBlocks/PrismRag.Infrastructure.Migrations.Postgres`: the platform's migrations (134 files, 48,000 generated lines) and those this plan added on top; the entity configurations of the nine modules; `Infrastructure/Persistence/SchemaVersion.cs` |
| Code | The migration set replaced by `0001_Baseline`, generated from the model and then edited by hand to equal [L02](../low-level-design/L02-database.md): the schema `prism_rag`; check constraints on every enumeration, with values in lower case (the value converters that stored Pascal case are changed with it); `sharing` in place of the two forms of `sharing_scope`; the unique index on data source names; `oauth_pending`; no table that left; partitions for `ingestion_messages`; `EnableTenantRls` on every tenant-owned table. From C4.8: compilation template groups become tenant compilation templates (the data migrated by the migrator before the baseline replaces the set), `compile_backlog` and `compile_runs` take `template_version_id`, the tables `compilation_template_groups` and `compilation_templates` and their routes go, `CompilationContext` takes `Models` in place of the model reference string, and `memories.extraction` becomes `extraction_template_version_id`. `schema_info` starts again at version 1. A development database made before this package is recreated: the migrator refuses it with a message that says so. The migrator upserts built-in templates and skills after migrating, and turns each saved query's settings into a retrieval template where they differ from the defaults (from C5.1). From C6.6 (and C4.4 before it): the migrator converts each dataset's `parsing_mode` to pins (the built-in template of its mode, and a tenant template that extends it where its settings differ), which a SQL migration cannot do since it builds templates; `parsing_mode` is not in the baseline, `ParsingMode` leaves the contracts, and the dataset routes take and give template pins (the description and the clients regenerated). From C6.1: the application's role is `prism_rag_app` (renamed from `prismrag_app`, with the deployment scripts and the role Prism Gateway checks) |
| Tests | `CompilationTemplateMigrationTests`: each template group becomes a compilation template with the same compilers and settings · `ParsingModeMigrationTests`: each dataset's parsing mode becomes pins that configure its documents as before · `SchemaGuardTests`, run as the application's role: an old host runs against a newer minor version · `BaselineEqualsModelTests`: a fresh database from the baseline has no pending model change · `BaselineEqualsDesignTests`: the tables, columns, constraints and indexes of the database equal a committed listing derived from L02 · `TenantColumnTests`, now absolute · `EnumerationConstraintTests`: an out-of-range value is refused by the database for every enumeration column · the migration and migrator suites · every component and integration suite on a database from the baseline |
| Verify | Every tier |
| Done when | An installation is created by one migration into `prism_rag`, and that schema is the one the low-level design describes. A difference between the two found here is fixed in whichever is wrong, and logged |

**As built, and how it differs from the plan.** Datasets take ordered ingestion template pins (`builtin/general` when none are given) and keep only `DatasetSettings` (metadata fields, built-in metadata, tag source), which apply to every document whichever template ingests it; `ParsingMode` leaves the contracts for `IngestionConfiguration` and internal resolved settings, and `GET /catalog/parsing-modes` goes (commit ed7edac3). The parsing-mode conversion lives in the import tool, where datasets of the old form still arrive: it pins `builtin/<method>`, or publishes a tenant template `import-<id>` that extends it with the settings that differ (`ParsingModeMigrationTests`, 9). The compile stage runs from the ingestion template's `stages.compile`: the reference travels with the document, enters the configuration hash and plans a `compile` stage before `index`; compilation template groups, their tables and routes go, and `compile_backlog` and `compile_runs` record `template_version_id` without a chat model (`CompilationTemplatePlanTests` 2, `CompileStagePlanTests` 2; 27e6fe6c). A memory names an extraction template version; its per-type prompts and temperature give way to a tenant template that extends `builtin/memory-items` (FR-MEM-005 by template). Every enumeration property is checked lower-case text by `EnumColumnConvention` (`EnumerationColumnTests`, 20), `sharing` is `private` or `tenant`, `data_sources` has `oauth_pending` and the unique `ux_data_sources_name`, and the role is `prism_rag_app` (334c2354). The 137 migration files are replaced by one migration `Baseline` for each of the ten contexts, not one `0001_Baseline`: the role and its default grants, the partitions of `ingestion_messages`, the template checks and trigger, and forced `tenant_isolation` (`EnableTenantIsolation`) on exactly the tables that had row-level security; `schema_info` starts at 1.0; the migrator refuses a database made before the baseline (`PreBaselineDatabaseTests`; 3478f152). Every module's model equals its baseline.

Deviations: the schema `prism_rag` is not taken: moving every table needs a search path on every connection, the plugin scripts and the in-process gateway store, none of which can be checked without the database tiers, so the tables stay in the connection's schema until Docker answers (open). Template groups and saved queries are not converted and `CompilationTemplateMigrationTests` is not written: a database made before the baseline is refused, so no such rows can reach a converter. The built-in templates and skills are not upserted by the migrator: they are resolved from the embedded files, with ids made from their identities (L04, section 7). `host_data_protection_keys` and `host_heartbeats` stay, although L02, section 9 omitted them; `dataset_templates` keeps its built form (`id`, `reference`, `template_version_id`, `created_at`). The other differences between the baseline and L02's sketches, found when the documents were brought to the code at the phase's end, are listed in [L02](../low-level-design/L02-database.md), section 1.1, to be settled when `BaselineEqualsDesignTests` first runs. Not run (Docker): `PreBaselineDatabaseTests`, `BaselineEqualsDesignTests`, the database half of `EnumerationConstraintTests`, `SchemaGuardTests` as the application's role, and the component and integration suites on a database from the baseline.

### C7.2 — The index schema on every provider

**Requirements:** RAG-OPS-4, RAG-PLT-8 · **From:** K7.1 · **Depends on:** C5.4, C5.6, C6.3 · **Size:** S

| | |
|---|---|
| Starts from | `PrismRag.Abstractions/Search/SearchSchema.cs` (`ChunkCollection.Spec`); the six search plugins; `Modules/Ingestion/.../Maintenance/SearchMaintenance.cs` (`search.migrate`, `verify`, `rebuild`) |
| Code | `ChunkCollection.Spec` holds the fields of L03, section 2.1, with `acl_documents`, `entity_type`, `level`, `source_documents`. Each search plugin maps them. `prism-rag admin search migrate --schema`: adds fields where a provider can alter a collection in place, and otherwise rebuilds the collection from stage results under a new name and switches, as a resumable operation. The unused constant for a sparse field is removed or the field is declared, by the decision logged here. The tenant erasure's completeness check finds a tenant's records in every provider, also those of datasets whose rows are already gone, which today only the PostgreSQL provider's scan finds (from C6.5) |
| Tests | `TCK-SEARCH` on each of the six providers with the new fields, the string principals and the kinds `entity`, `community`, `wiki` · `SearchSchemaMigrationTests`: a collection of the old schema is migrated and every record keeps its identifier · `search verify` reports nothing after a migration |
| Verify | `test-conformance`, `test-integration` |
| Done when | Every shipped search provider carries the schema, and an existing collection reaches it by a command |

**As built, and how it differs from the plan.** `ChunkCollection.Spec` holds the fields of L03, section 2.1 (`acl_documents` added) and the six search plugins map them; the port gains `ISearchIndexProvider.ListCollectionsAsync`, `ISearchIndex.CountScopesAsync` and the capability `AddFields`, with defaults that refuse so that older plugins load, implemented by the six plugins and the in-memory store. `prism-rag admin search migrate --schema` starts the operation `search.migrate_schema` (`SearchMigrationRequest.target` optional, `schema`), which adds the fields in place, or rebuilds a collection through `next_{name}`, resumable through the `search_migrations` cursors. The tenant erasure's eraser and completeness check find a tenant's records on every provider, datasets without rows included (`TenantSearchRecords`). Tests: `TCK-SEARCH` chunk-schema and census cases on the in-memory store and the vector-store bridge, `SearchSchemaMigrationTests` (12), `TenantSearchRecordsTests` (9); commit 273f05ea.

Deviations: the rebuild of a collection a store cannot alter in place copies the collection's own records, with their vectors, to `next_{name}` and back, rather than running the pipelines from stage results: a new run would make a new generation and new record identifiers, and compiled records have no stage results. The port has no aliases, so the switch is a drop and recreate under the same name, run with ingestion stopped; none of the six shipped providers takes that path. Memory collections are included. `search verify` has no schema mode. The sparse field is not declared and its constant is removed, since nothing writes or reads it and two stores refuse such a field. Nothing writes `acl_documents` yet (open: retrieval filters compiled records by `source_documents` in memory). Not run (Docker): `TCK-SEARCH` on the container-backed providers, `SearchSchemaMigrationOnStoresTests`, the census case of `ErasureTests`.

### C7.3 — Deployment assets and images

**Requirements:** RAG-PLT-5 · **From:** K7.3 · **Depends on:** C6.6 · **Size:** S

| | |
|---|---|
| Starts from | `deploy/compose` (`dev`, `minimal`, `standard`), `deploy/kubernetes` (base, the layout component, the overlays `local` and `scale`), `deploy/images`, `deploy/observability` (six dashboards and the alert rules), `deploy/backup`; `tests/PrismRag.Deployment.Tests` |
| Code | Images `prism-rag` (API and worker, by role), `prism-rag-parser`, `prism-rag-migrator`. Compose: `minimal` as L11, section 7; `standard` with the profiles `layout`, `qdrant`, `s3`, `valkey`, `nats`, `observability`. Kubernetes: the base without the executor; scaling rules kept. A new application host for local orchestration of the four hosts, in place of the one C3.6 deleted. Dashboards and alerts cut to knowledge, with the new instruments: strategy rounds, grades, unsupported sentences, extraction, communities. Settings in every asset under `Prism:Rag:` and `Prism:Gateway:`, and the database role `prism_rag_app` in every asset (from C6.1). Packages for the engine, the modules and the infrastructure, so that `PrismAI.RAG.Server` can be packed (from C6.6), if C7.5 has not made them |
| Tests | The deployment tests: each Compose file and manifest is valid and consistent with the options classes; the Minimal profile starts with PostgreSQL and a scripted model endpoint and nothing else, ingests a fixture and answers a question · `TelemetryNamesTests`: every instrument a dashboard uses exists |
| Verify | `images`, `test-release`, `tests/PrismRag.Deployment.Tests` |
| Done when | Release criterion 6 holds: the Minimal profile runs from the built assets |

**As built, and how it differs from the plan.** Images `prism-rag` (the API host, which takes every role when given them), `prism-rag-parser` (the worker host, with the parser host and its native libraries, used by both worker groups), `prism-rag-migrator`, and `prism-rag-cli` for the layout profile, under `ghcr.io/oss-brewers`; the base image pinned by digest, `aspnet:11.0.1-resolute-chiseled-extra` (the noble tag the build named never existed for .NET 11). Compose `minimal` as L11, section 7, and `standard` with the profiles `layout`, `qdrant`, `s3`, `valkey`, `nats`, `observability`; no mail catcher; Prism Gateway's connections in an optional `models.env`. Kubernetes: the names, the workers on `prism-rag-parser`, and a repeated key in `worker-background.yaml` fixed. Dashboards: requests, queues, ingestion (with extraction and the compile stage), retrieval (with corrective rounds, grades and unsupported sentences), sources in place of runs, models; two alerts; three instruments added to the telemetry catalogue. The engine's projects are packable as `PrismAI.RAG.<name>`, the identifiers set only by the pack target. The secret scan reads `products/Prism-RAG` only. Tests: `PrismRag.Deployment.Tests` 306 pass, 11 skipped (retired compliance); `TelemetryNamesTests` 3; commit 750e218a.

Deviations: no application host for local orchestration, since the Aspire hosting packages are not pinned or locked and the plan forbids changing versions inside a package (open, for the owner). The engine ships one package for each project, not the single `PrismAI.RAG` of the architecture's section 12. No dashboards for extraction units or communities: the code has no such instruments. A gateway connection's API key cannot be given as a file (`Prism:Gateway:Secrets` is never read; open). Not run (Docker): `MinimalProfileTests`, so release criterion 6 is not yet shown.

### C7.4 — The requirement suites

**Requirements:** RAG-PERF-1 to RAG-PERF-7, RAG-SCALE-1 to RAG-SCALE-3, RAG-QUAL-1 to RAG-QUAL-8, RAG-REL-1 to RAG-REL-5, RAG-SEC-1 to RAG-SEC-7, RAG-MNT-1, RAG-MNT-2, RAG-OBS-1 to RAG-OBS-4 · **From:** K7.4 · **Depends on:** C7.1 to C7.3 · **Size:** L

| | |
|---|---|
| Starts from | `tests/PrismRag.LoadTests` and the targets `test-load`, `test-soak`, `test-scale`, `test-chaos`; `tests/PrismRag.Security.Tests`; `tests/eval`; the platform's own results for the requirements that are kept |
| Code | No product code but what the suites show to be needed. The load scenarios run with a simulated model behind Prism Gateway. New scenarios: an answer's first token; `corrective` with one round; `graph` local; a template test under load. The scale corpus on PostgreSQL and on one specialised store. The injection corpus extended to extraction, grading, checking and community reports. The secret-leak test over connectors' credentials and skill uploads. The restore drill, with and without a specialised search store. A record for each requirement of section 9 of the requirements: the measure, the run, the result |
| Tests | The requirement's own: load tests against RAG-PERF and RAG-SCALE; the evaluation gate against RAG-QUAL, with each strategy's measures recorded; chaos and fault injection against RAG-REL, including "a model is unreachable and retrieval without model steps still works"; the suite's isolation suite and `AccessOnEveryPathTests` against RAG-SEC; coverage, mutation and conformance against RAG-MNT; the trace-shape and inspection tests against RAG-OBS |
| Verify | `test-load`, `test-scale`, `test-soak`, `test-chaos`, `test-security`, `test-eval`, `coverage-gate`, `mutation`, `test-conformance`, `scan` |
| Done when | Every quality requirement has a recorded result. One that is not met is fixed, or is brought to the owner with the measured value before the release |

**State: done (2026-12-28).** Found while writing C7.5 and fixed: the request limits, the rate limits, the `no-store` header and the database's readiness chose requests by `/api` and `/openai` since C6.6, and missed the routes under `/rag/v1`; they now share one list of the API's surfaces (`ApiSurfacesTests`; commit ab1304eb). The suites themselves need Docker; they ran on 2026-12-28, and what they found and fixed is in the row of C7.4 in [STATUS](STATUS.md).

### C7.5 — Documents

**Requirements:** — · **From:** K7.2 · **Depends on:** C6.6 · **Size:** M

| | |
|---|---|
| Starts from | `products/Prism-RAG/docs/product`, `docs/design`, `docs/implementation`; `products/Prism-RAG/Prism-RAG/docs` (guides, reference, the suite pages under `Prism-AI`); `products/Prism-RAG/README.md`, `CLAUDE.md`; the suite architecture and the simplification plan |
| Code | The platform's product and design documents: each requirement area that left (FR-ID, FR-MOD, FR-CHAT, FR-SRCH, FR-AGT, FR-TOOL, FR-CH, and the experience parts of FR-API and FR-ADM) is marked *Withdrawn here*, with where it went; identifiers are not renumbered. Sections that this plan changed point to `products/Prism-RAG/design`. The platform's decision records ADR-003 and ADR-028 are rewritten as replaced, with the old choice under the rejected alternatives, by the platform's own rule. The differences between its documents and its code that design 11, section 2, lists are corrected. User guides: getting started as a backend; writing a template and a skill; the four strategies; embedding Prism-RAG in a host; the API and MCP reference, generated. The suite pages rewritten for five components. The product's `README.md` and `CLAUDE.md` describe the context layer and this plan's commands. The suite architecture and the simplification plan are revised for the decisions the owner took, in a change of their own |
| Tests | The documentation build: every relative link resolves; no page describes as Prism-RAG's what another component owns (a list of withdrawn terms is searched for); the check that the reference implementation is never named |
| Verify | `docs-build`, `release-check` |
| Done when | A reader of any Prism-RAG document meets the product it has become |

**As built, and how it differs from the plan.** The guides, reference, architecture, operate, deploy, extending, contributing and compliance pages and the suite pages (five components) are rewritten; new pages on templates and skills, the strategies, answers and citations, embedding in a host, tools and MCP, access and keys, models through Prism Gateway, and data sources; `reference/api.md` generated by the new target `api-reference` (188 paths and 16 MCP tools when written; 184 paths since the description was re-recorded at the phase's end, commit 0b00bdbe); the pages on what left are deleted, with pointers; `PRISM_RAG_*` names, no SMTP or invitations, and the data-flow inventory and the quick-start samples rewritten to retrieve and answer. `docs-build` passes (81 pages, no broken link); commit c1aa126c.

Deviations: the platform's product and design documents are not rewritten: they were removed earlier, as logged. The suite pages call the workflow component Prism AI Workflow, as the suite architecture does. The two client READMEs outside `docs/` were rewritten too. Not run (Docker): `QuickStartSampleTests`, `GeneratedClientSmokeTests`.

### C7.6 — Release 1.0

**Requirements:** RAG-PLT-10, RAG-SEC-7, RAG-API-2 · **From:** K7.4 · **Depends on:** C7.4, C7.5 · **Size:** M

| | |
|---|---|
| Starts from | The targets `pack`, `images`, `python-client`, `release-check`, `evidence-pack`, `release-notes`; `build/permitted-licences.txt`; the platform's release engineering |
| Code | Packages `PrismAI.RAG.Abstractions`, `PrismAI.RAG`, `PrismAI.RAG.Server`, `PrismAI.RAG.Client`, `PrismAI.RAG.Plugins.Sdk`, `PrismAI.RAG.Conformance`, `PrismAI.RAG.Cli` and the plugin packages, at 1.0.0; signed, with a bill of materials (`PrismAI.RAG.Server` once the engine has packages, C7.3). The description `openapi/v1.json` as a release asset and as the compatibility baseline, recorded under `openapi/released/`, from which `ApiCompatibilityTests` stops skipping its comparison. The Python client built from it by `python-client` (from C6.6, where Docker was not available). `release-check` verifies: every Must requirement has a passing test by the traceability matrix; the parity suite; the architecture tests; the evaluation record for each strategy; the isolation suite on the three stores; licences; no pre-release dependency. The branch is merged to `master` and tagged. A security review of what is new: templates, skills and their uploads, function invocation, the answer route, the token and key handling |
| Tests | `release-check` itself, and its own tests in `tests/build` |
| Verify | `release-check`, `scan`, `scan-history`, `notices -Check`, `test-release` |
| Done when | The release criteria of the requirements, section 12, hold, and Prism-RAG 1.0, the context layer, is published |

**As prepared, and what is not done (2026-12-30).** Prepared: the third-party notices regenerated, the scan clean, the build and release scripts on the release criteria, the versions set to 1.0.0 (Prism Gateway's packages included), the work merged to `master`, and the suite-wide tag `v1.0.0` set on caf33ea8. `release-check` runs and refuses on the traceability matrix and the attestations RC-3, RC-6, RC-7 and REVIEW; on 2026-12-29 the owner set the scope of 1.0 and accepted those for 1.1.

Not done: the release itself. The owner stated on 2026-12-30 that nothing is released, neither the suite nor any of its components: the version 1.0.0 in the sources and the tag `v1.0.0` name the version being prepared. So the "Done when" above is not met: Prism-RAG 1.0 is not published, the packages and the images are built from the source, and no released description is recorded under `openapi/released`. STATUS keeps the package as *Done* for what it prepared and lists the release as an open item for the owner ([STATUS](STATUS.md), sections 5 and 6).
