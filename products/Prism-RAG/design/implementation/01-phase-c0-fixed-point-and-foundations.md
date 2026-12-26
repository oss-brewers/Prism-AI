# Phase C0 — Fixed Point and Foundations

**Goal:** a starting point that is known to work, is tagged, has its behaviour recorded, and is on the suite's versions and names. Nothing of the product's shape changes in this phase.

**Work packages:** 8 · **Engineer-weeks:** 5.5 · **Needs:** the owner's decision 1, for C0.2

| WP | Title | Size | Depends on |
|---|---|---|---|
| C0.1 | Pre-flight: the platform builds and passes | S | — |
| C0.2 | The fixed point | S | C0.1; the owner's decision 1 |
| C0.3 | Parity fixtures | M | C0.2 |
| C0.4 | The pipeline, the status file and the target rules | S | C0.2 |
| C0.5 | The untangling spike | S | C0.2 |
| C0.6 | .NET 11 and the suite's package versions | M | C0.4 |
| C0.7 | The suite's names | M | C0.6 |
| C0.8 | PostgreSQL alone | S | C0.4 |

**Exit:** milestone *Verified start*. The branch builds on .NET 11 with every existing suite green; `test-parity` passes on the platform's own code; `TargetRules` exists with its lists of known violations.

---

### C0.1 — Pre-flight: the platform builds and passes

**Requirements:** RAG-ORG-1 · **From:** new · **Depends on:** — · **Size:** S

| | |
|---|---|
| Starts from | The solution at the head of `master`. The platform's own status file says 112 of 131 work packages are in review; this package finds out what that means in practice |
| Code | None. A record, `records/c0.1-preflight.md`: the commit; the result of `restore`, `verify`, `test-unit`, `test-component`, `test-conformance`, `test-integration`, `test-security`, `arch`, `test-eval` (offline mode); for each failing or skipped test its name, its project and whether it belongs to code that stays or leaves |
| Tests | The existing suites, unchanged |
| Verify | `./build.ps1 ci-pr`; then the tiers above |
| Done when | The record exists. Every failure in code that stays is either fixed in this package or has a row in STATUS, section 4, with an owner. A failure in code that leaves is noted and left |

If more than a tenth of the tests of the six knowledge modules and their plugins fail, the plan stops here and the owner is told: the assumption that the kept code works does not hold, and salvaging module by module into a fresh solution has to be weighed again.

### C0.2 — The fixed point

**Requirements:** RAG-ORG-5 · **From:** K0.1 · **Depends on:** C0.1; the owner's decision 1 · **Size:** S

| | |
|---|---|
| Starts from | The commit that C0.1 recorded |
| Code | An annotated tag `prism-rag-platform-fixed-point` on that commit. An archive, `artifacts/fixed-point/`, built by a new script `build/fixed-point.ps1`: the sources of `tests/PrismRag.Conformance` (every kit), the Models module's tests, the sandbox escape tests, the outbound guard's test vectors, and a manifest with the SHA-256 of each file and the tag. The branch `prism-rag/context-layer`, cut at the tag. A note of the tag in the suite architecture's sources section |
| Tests | `tests/build/FixedPoint.Tests.ps1`: the manifest's hashes equal those of the tagged tree; the archive holds every `TCK-` kit the code has |
| Verify | `./build.ps1 test-build` |
| Done when | Prism Gateway's and Prism-Agents' parity work can name one tag and one archive as the source of what they extracted |

### C0.3 — Parity fixtures

**Requirements:** RAG-ORG-3, RAG-ORG-4 · **From:** new · **Depends on:** C0.2 · **Size:** M

| | |
|---|---|
| Starts from | `tests/fixtures`; the thirteen embedded pipelines in `BuildingBlocks/PrismRag.AI/Canvas/Pipelines/*.json`; `Modules/Conversations/.../Completions/CompletionService.cs`; `Plugins/Processing/PrismRag.Plugins.Enrichment/DocumentEnrichers.cs`; `Plugins/Tools/PrismRag.Plugins.Tools.Retrieval/*.cs` |
| Code | A test project `tests/PrismRag.Parity.Tests` and a recorder `tests/PrismRag.Parity.Recorder`. The recorder runs the platform's own code with scripted model answers and writes fixtures to `tests/fixtures/parity/`: (a) for each of the thirteen pipelines and its fixture file, the chunks: identifier, kind, ordinal, text hash, heading path, pages; (b) for the metadata enricher, the fields it wrote for each fixture document and scripted answer; (c) for the completion service, for 20 recorded turns (sources, model output), the citations and the final text; (d) for each agentic retrieval tool, its output for a set of scripted calls over the fixture corpus; (e) for the retrieval pipeline, the ranked chunk identifiers and scores of 50 fixture questions. The build target `test-parity` |
| Tests | `Parity.Tests`: one class for each of (a) to (e), each reading its fixture and running the same code the recorder ran. At this point they compare the platform with itself, and pass |
| Verify | `./build.ps1 test-parity`, twice, to show the recording is deterministic |
| Done when | Fixtures are committed; `test-parity` is green and stable; each fixture file names the tag it was recorded at |

### C0.4 — The pipeline, the status file and the target rules

**Requirements:** RAG-PLT-1, RAG-PLT-2 (the tests' scaffold) · **From:** new · **Depends on:** C0.2 · **Size:** S

| | |
|---|---|
| Starts from | `.github/workflows/prism-gateway.yml` as the model; `build.ps1` and `build/targets`; `tests/PrismRag.ArchitectureTests` |
| Code | `.github/workflows/prism-rag.yml`: on a change under `products/Prism-RAG` or `products/Prism-RAG/design`, runs `ci-pr` and `test-parity` on a Linux runner, on `master` and on the plan's branch. `build.ps1 status` reads `products/Prism-RAG/design/implementation/STATUS.md` (found relative to the product folder, as Prism Gateway's does). `ArchitectureTests/TargetRules.cs`: the nine rules of document 00, section 7, each with a committed list of its known violations in `TargetRules.Known.json`, generated once from the code |
| Tests | `TargetRulesTests`: each rule passes with its list; a seeded new violation fails; removing a violation without shortening the list fails ("the list has an entry that no longer violates") |
| Verify | `./build.ps1 arch`; a push to the branch shows a green run |
| Done when | The pipeline runs on the branch. The lists exist, and their sizes are recorded in STATUS as the starting counts |

### C0.5 — The untangling spike

**Requirements:** — · **From:** new · **Depends on:** C0.2 · **Size:** S

| | |
|---|---|
| Starts from | The nine files of the Ingestion module that use `PrismRag.AI`; the fourteen files of `PrismRag.Infrastructure` that use module contracts (document 00, section 1) |
| Code | None that is merged. On a throwaway branch: remove the project reference from `PrismRag.Ingestion` to `PrismRag.AI`, and from `PrismRag.Infrastructure` to the Identity, Platform and Models contracts; compile; list every error by type and member. A record, `records/c0.5-spike.md`: the list, grouped by what each needs (a seam, a moved type, a deletion), and whether the sizes of C1.1 to C1.4 still hold |
| Tests | — |
| Verify | — |
| Done when | The record exists. A size in phase C1 that the spike shows to be wrong is corrected in the plan and logged as a deviation before C1 starts |

### C0.6 — .NET 11 and the suite's package versions

**Requirements:** RAG-PLT-6 · **From:** K0.2 · **Depends on:** C0.4 · **Size:** M

| | |
|---|---|
| Starts from | `global.json` (SDK 10.0.400), `Directory.Build.props` (`net10.0`), `Directory.Packages.props` (`AgentFrameworkVersion` 1.28.0, `ExtensionsVersion` 11.0.1), the lock files |
| Code | `net11.0` and the .NET 11 SDK. `Microsoft.Extensions.AI` at 11.1.0, which Prism Gateway needs. Microsoft Agent Framework at 1.29.0 where it is still referenced, so that code which moves to Studio arrives on the suite's version; `tests/PrismRag.FrameworkProbe` re-run against it. EF Core, Npgsql and ASP.NET Core packages at their .NET 11 versions. `nuget.config` gains the local feed for Prism Gateway, and `build/gateway-feed.ps1` fills it. Lock files regenerated with `restore -Update`; `notices` regenerated |
| Tests | Every existing suite. `tests/PrismRag.Deployment.Tests`: the images build on the .NET 11 base images |
| Verify | `./build.ps1 ci-pr`; `test-component`; `test-conformance`; `test-parity` |
| Done when | The solution builds and passes on .NET 11. A behaviour that changed with a package (a serialiser default, an EF translation) is fixed or logged |

### C0.7 — The suite's names

**Requirements:** RAG-PLT-7 · **From:** K0.3 · **Depends on:** C0.6 · **Size:** M

| | |
|---|---|
| Starts from | Options classes bound from `PrismRag:`; `BuildingBlocks/PrismRag.Infrastructure/Telemetry/TelemetryCatalog.cs`; package identifiers in the project files; the tool name `prismrag`; environment variables `PRISMRAG_…` |
| Code | Options bound from `Prism:Rag:`. The old root is not read: a start-up check lists any key found under `PrismRag:` as a warning. Activity sources and meters `Prism.Rag.*`; metrics `prism.rag.*`; the attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id` on spans and log scopes; the service name `prism-rag`. W3C trace context on every outgoing HTTP call, through the guarded client factory. Package identifiers `PrismAI.RAG.*`. The tool `prism-rag`, and environment variables `PRISM_RAG_…`. Projects, namespaces and assembly names keep `PrismRag.` |
| Tests | `TelemetryNamesTests`: the registered instruments and attributes equal a committed list · `ConfigurationRootTests`: options bind from the new root; a key under the old root warns once · `TraceContextTests`: an outgoing call carries the caller's trace · `PackageIdTests`: every packable project has an identifier under `PrismAI.RAG` |
| Verify | `./build.ps1 verify`; `test-unit`; `test-component`; `tests/PrismRag.Deployment.Tests` for the renamed keys in the Compose files |
| Done when | Nothing carries a name that the suite contract will ask to change. The deployment assets use the new keys |

The row-level security settings, the schema name and the tenant claim are not changed here. They change with the caller (C1.1, C6.2) and the baseline (C7.1), where they can be changed once.

### C0.8 — PostgreSQL alone

**Requirements:** RAG-PLT-3 · **From:** K0.4 · **Depends on:** C0.4 · **Size:** S

| | |
|---|---|
| Starts from | `BuildingBlocks/PrismRag.Infrastructure.Migrations.MySql` (48 files); the MySQL branch of `Persistence/RelationalDialect.cs`; MySQL cases in `tests/PrismRag.Migration.Tests` and `tests/PrismRag.Infrastructure.Tests` |
| Code | The MySQL migrations project and its use in the migrator deleted. `RelationalDialect` reduced to PostgreSQL, keeping its row-level security helper. The MySQL provider package removed from `Directory.Packages.props`; `notices` regenerated. The platform's design and deployment documents that name MySQL are corrected by C7.5; a note is logged here |
| Tests | The migration suites, on PostgreSQL · `DialectTests` without the MySQL cases |
| Verify | `./build.ps1 verify`; `test-unit -Project PrismRag.Migration.Tests`; `test-component` |
| Done when | No project references a MySQL package, and one database engine is built and tested |
