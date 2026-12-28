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

### C7.2 — The index schema on every provider

**Requirements:** RAG-OPS-4, RAG-PLT-8 · **From:** K7.1 · **Depends on:** C5.4, C5.6, C6.3 · **Size:** S

| | |
|---|---|
| Starts from | `PrismRag.Abstractions/Search/SearchSchema.cs` (`ChunkCollection.Spec`); the six search plugins; `Modules/Ingestion/.../Maintenance/SearchMaintenance.cs` (`search.migrate`, `verify`, `rebuild`) |
| Code | `ChunkCollection.Spec` holds the fields of L03, section 2.1, with `acl_documents`, `entity_type`, `level`, `source_documents`. Each search plugin maps them. `prism-rag admin search migrate --schema`: adds fields where a provider can alter a collection in place, and otherwise rebuilds the collection from stage results under a new name and switches, as a resumable operation. The unused constant for a sparse field is removed or the field is declared, by the decision logged here. The tenant erasure's completeness check finds a tenant's records in every provider, also those of datasets whose rows are already gone, which today only the PostgreSQL provider's scan finds (from C6.5) |
| Tests | `TCK-SEARCH` on each of the six providers with the new fields, the string principals and the kinds `entity`, `community`, `wiki` · `SearchSchemaMigrationTests`: a collection of the old schema is migrated and every record keeps its identifier · `search verify` reports nothing after a migration |
| Verify | `test-conformance`, `test-integration` |
| Done when | Every shipped search provider carries the schema, and an existing collection reaches it by a command |

### C7.3 — Deployment assets and images

**Requirements:** RAG-PLT-5 · **From:** K7.3 · **Depends on:** C6.6 · **Size:** S

| | |
|---|---|
| Starts from | `deploy/compose` (`dev`, `minimal`, `standard`), `deploy/kubernetes` (base, the layout component, the overlays `local` and `scale`), `deploy/images`, `deploy/observability` (six dashboards and the alert rules), `deploy/backup`; `tests/PrismRag.Deployment.Tests` |
| Code | Images `prism-rag` (API and worker, by role), `prism-rag-parser`, `prism-rag-migrator`. Compose: `minimal` as L11, section 7; `standard` with the profiles `layout`, `qdrant`, `s3`, `valkey`, `nats`, `observability`. Kubernetes: the base without the executor; scaling rules kept. A new application host for local orchestration of the four hosts, in place of the one C3.6 deleted. Dashboards and alerts cut to knowledge, with the new instruments: strategy rounds, grades, unsupported sentences, extraction, communities. Settings in every asset under `Prism:Rag:` and `Prism:Gateway:`, and the database role `prism_rag_app` in every asset (from C6.1). Packages for the engine, the modules and the infrastructure, so that `PrismAI.RAG.Server` can be packed (from C6.6), if C7.5 has not made them |
| Tests | The deployment tests: each Compose file and manifest is valid and consistent with the options classes; the Minimal profile starts with PostgreSQL and a scripted model endpoint and nothing else, ingests a fixture and answers a question · `TelemetryNamesTests`: every instrument a dashboard uses exists |
| Verify | `images`, `test-release`, `tests/PrismRag.Deployment.Tests` |
| Done when | Release criterion 6 holds: the Minimal profile runs from the built assets |

### C7.4 — The requirement suites

**Requirements:** RAG-PERF-1 to RAG-PERF-7, RAG-SCALE-1 to RAG-SCALE-3, RAG-QUAL-1 to RAG-QUAL-8, RAG-REL-1 to RAG-REL-5, RAG-SEC-1 to RAG-SEC-7, RAG-MNT-1, RAG-MNT-2, RAG-OBS-1 to RAG-OBS-4 · **From:** K7.4 · **Depends on:** C7.1 to C7.3 · **Size:** L

| | |
|---|---|
| Starts from | `tests/PrismRag.LoadTests` and the targets `test-load`, `test-soak`, `test-scale`, `test-chaos`; `tests/PrismRag.Security.Tests`; `tests/eval`; the platform's own results for the requirements that are kept |
| Code | No product code but what the suites show to be needed. The load scenarios run with a simulated model behind Prism Gateway. New scenarios: an answer's first token; `corrective` with one round; `graph` local; a template test under load. The scale corpus on PostgreSQL and on one specialised store. The injection corpus extended to extraction, grading, checking and community reports. The secret-leak test over connectors' credentials and skill uploads. The restore drill, with and without a specialised search store. A record for each requirement of section 9 of the requirements: the measure, the run, the result |
| Tests | The requirement's own: load tests against RAG-PERF and RAG-SCALE; the evaluation gate against RAG-QUAL, with each strategy's measures recorded; chaos and fault injection against RAG-REL, including "a model is unreachable and retrieval without model steps still works"; the suite's isolation suite and `AccessOnEveryPathTests` against RAG-SEC; coverage, mutation and conformance against RAG-MNT; the trace-shape and inspection tests against RAG-OBS |
| Verify | `test-load`, `test-scale`, `test-soak`, `test-chaos`, `test-security`, `test-eval`, `coverage-gate`, `mutation`, `test-conformance`, `scan` |
| Done when | Every quality requirement has a recorded result. One that is not met is fixed, or is brought to the owner with the measured value before the release |

### C7.5 — Documents

**Requirements:** — · **From:** K7.2 · **Depends on:** C6.6 · **Size:** M

| | |
|---|---|
| Starts from | `products/Prism-RAG/docs/product`, `docs/design`, `docs/implementation`; `products/Prism-RAG/Prism-RAG/docs` (guides, reference, the suite pages under `Prism-AI`); `products/Prism-RAG/README.md`, `CLAUDE.md`; the suite architecture and the simplification plan |
| Code | The platform's product and design documents: each requirement area that left (FR-ID, FR-MOD, FR-CHAT, FR-SRCH, FR-AGT, FR-TOOL, FR-CH, and the experience parts of FR-API and FR-ADM) is marked *Withdrawn here*, with where it went; identifiers are not renumbered. Sections that this plan changed point to `products/Prism-RAG/design`. The platform's decision records ADR-003 and ADR-028 are rewritten as replaced, with the old choice under the rejected alternatives, by the platform's own rule. The differences between its documents and its code that design 11, section 2, lists are corrected. User guides: getting started as a backend; writing a template and a skill; the four strategies; embedding Prism-RAG in a host; the API and MCP reference, generated. The suite pages rewritten for five components. The product's `README.md` and `CLAUDE.md` describe the context layer and this plan's commands. The suite architecture and the simplification plan are revised for the decisions the owner took, in a change of their own |
| Tests | The documentation build: every relative link resolves; no page describes as Prism-RAG's what another component owns (a list of withdrawn terms is searched for); the check that the reference implementation is never named |
| Verify | `docs-build`, `release-check` |
| Done when | A reader of any Prism-RAG document meets the product it has become |

### C7.6 — Release 1.0

**Requirements:** RAG-PLT-10, RAG-SEC-7, RAG-API-2 · **From:** K7.4 · **Depends on:** C7.4, C7.5 · **Size:** M

| | |
|---|---|
| Starts from | The targets `pack`, `images`, `python-client`, `release-check`, `evidence-pack`, `release-notes`; `build/permitted-licences.txt`; the platform's release engineering |
| Code | Packages `PrismAI.RAG.Abstractions`, `PrismAI.RAG`, `PrismAI.RAG.Server`, `PrismAI.RAG.Client`, `PrismAI.RAG.Plugins.Sdk`, `PrismAI.RAG.Conformance`, `PrismAI.RAG.Cli` and the plugin packages, at 1.0.0; signed, with a bill of materials (`PrismAI.RAG.Server` once the engine has packages, C7.3). The description `openapi/v1.json` as a release asset and as the compatibility baseline, recorded under `openapi/released/`, from which `ApiCompatibilityTests` stops skipping its comparison. The Python client built from it by `python-client` (from C6.6, where Docker was not available). `release-check` verifies: every Must requirement has a passing test by the traceability matrix; the parity suite; the architecture tests; the evaluation record for each strategy; the isolation suite on the three stores; licences; no pre-release dependency. The branch is merged to `master` and tagged. A security review of what is new: templates, skills and their uploads, function invocation, the answer route, the token and key handling |
| Tests | `release-check` itself, and its own tests in `tests/build` |
| Verify | `release-check`, `scan`, `scan-history`, `notices -Check`, `test-release` |
| Done when | The release criteria of the requirements, section 12, hold, and Prism-RAG 1.0, the context layer, is published |
