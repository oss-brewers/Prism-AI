# Phase 0 — Foundations

**Goal.** A repository in which every later work package can be executed and verified: build, gates and CI in place; contracts and plugin host defined; deterministic test toolkit available; the three largest technical risks measured.

**Milestone.** M0 — Walking skeleton. **Release.** R1 (part). **Effort.** ≈ 8 engineer-weeks.

**Entry criteria.** Specifications in `../product` and `../design` accepted.

**Exit criteria.**

1. `./build.ps1 ci-pr` is green on a clean clone and in CI.
2. `PrismRag.AppHost` starts the API and worker; `/health/live` and `/health/ready` return 200; a trace appears in the Aspire dashboard.
3. The coverage gate, architecture tests, public-API check and OpenAPI check each fail on a deliberately introduced violation (demonstrated in WP-0.2 and WP-0.10 tests).
4. The framework probe compiles against Agent Framework 1.28.0, or its differences are recorded and absorbed in the design.
5. The reports for WP-0.8 (canvas validation) and WP-0.9 (layout spike) are committed with pass/fail against their criteria and the resulting decisions.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 0.1 | Repository, build and tool chain | M | — |
| 0.2 | CI pipelines and quality gates | M | 0.1 |
| 0.3 | Shared kernel | M | 0.1 |
| 0.4 | Port contracts | L | 0.3 |
| 0.5 | Plugin loader, registry and SDK | L | 0.4 |
| 0.6 | Framework probe and dependency lock | S | 0.1 |
| 0.7 | Test toolkit and conformance scaffolding | L | 0.4, 0.6 |
| 0.8 | Validation — canvas on the React graph library | S | 0.1 |
| 0.9 | Spike — layout model pack and PDF rendering | L | 0.1 |
| 0.10 | Walking skeleton and architecture tests | M | 0.5, 0.7 |

---

### WP-0.1 — Repository, build and tool chain

**Requirements:** NFR-MNT-007, NFR-PORT-001 · **Depends on:** — · **Size:** M

**Code**

| Item | Content |
|---|---|
| Repository skeleton | Layout of document 00, section 2, created with the commands in section 5 |
| `global.json`, `nuget.config`, `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `.editorconfig` | As specified in document 00, section 4; every package version re-verified and locked (`packages.lock.json` committed) |
| `build.ps1`, `build.sh`, `build/targets/*.ps1` | Targets `restore`, `build`, `format`, `web-lint`, `web-test`, `web-build`, `test-unit`, `verify` (others stubbed to fail with "not implemented in WP-0.1") |
| `BannedSymbols.txt` | Banned APIs listed in document 00, section 4.2 |
| `THIRD-PARTY-NOTICES.md` | Notices file generated from NuGet and npm package metadata by a build step. The repository's `LICENSE` (Apache License 2.0) already exists and is left as it is |
| Root `package.json`, `package-lock.json`, `.nvmrc`, `tsconfig.base.json`, `eslint.config.js`, `.prettierrc` | npm workspaces and shared web configuration of document 00, section 4.6; versions re-verified and locked |
| `src/Web/prismrag-web` | Vite React TypeScript application with `vite.config.ts`, `vitest.config.ts`, the folder skeleton, a placeholder shell page, the test setup file and one sample component test |
| `src/Clients/prismrag-client-ts` | `@prismrag/client` package skeleton with `generate` and `check` scripts (generation runs once an OpenAPI description exists, WP-1.11) |
| `PrismRag.Api` web build target | Publish-time target that builds the web client into `wwwroot/`; skipped with `BuildWebClient=false` |

**Tests** — `tests/PrismRag.SharedKernel.Tests` (placeholder), the sample web test, plus build-level checks

| Check | Case |
|---|---|
| Build | `dotnet build -warnaserror` succeeds on Windows and Linux |
| Format | `dotnet format --verify-no-changes` and the Prettier check succeed |
| Banned API | A scratch file using `DateTime.UtcNow` fails the build (verified once, not committed) |
| Lock files | `dotnet restore --locked-mode` and `npm ci` succeed |
| Web lint and types | ESLint and `tsc --noEmit` succeed; a scratch file using `any`, a cross-feature import, or a direct `fetch` fails lint (verified once, not committed) |
| Web test and build | `vitest run --coverage` passes and writes Cobertura; `vite build` succeeds within the bundle budget |
| Publish | `dotnet publish src/Hosts/PrismRag.Api` contains the built client under `wwwroot/` |

**Verify:** `./build.ps1 restore`, `./build.ps1 verify`, `./build.ps1 web-test`

**Done when:** a clean clone builds with zero warnings on both operating systems; every NuGet and npm package resolves at the pinned version; a dependency graph report shows no preview package in any non-adapter project; the published API serves the placeholder web shell.

---

### WP-0.2 — CI pipelines and quality gates

**Requirements:** NFR-MNT-001…003, 007, 008, 009; ADR-018 · **Depends on:** 0.1 · **Size:** M

**Code**

| Item | Content |
|---|---|
| `build/targets/test-*.ps1` | Tier-filtered test runs with coverage collection and TRX output under `artifacts/test/<tier>` |
| `build/targets/coverage.ps1` | Merge .NET coverage files and the web workspace's Cobertura report with ReportGenerator → `artifacts/coverage/Cobertura.xml`, HTML report, summary JSON |
| `build/targets/coverage-gate.ps1` | Reads `build/coverage-thresholds.json`; resolves the most specific group per assembly (.NET) or per source path (web workspaces); applies file, namespace and attribute exclusions; prints a table; computes changed-line coverage from `git diff --unified=0 <merge-base>` for C# and TypeScript files; exit code 1 on any failure |
| `build/targets/web-*.ps1` | `web-lint`, `web-client-check`, `web-test`, `web-build` wrappers over the npm scripts with consistent artefact paths |
| `build/coverage-thresholds.json` | Document 00, section 7 |
| `build/targets/api-check.ps1`, `openapi-check.ps1` | Public-API baseline verification; OpenAPI generation and diff with breaking-change classification (removed path or operation, removed response property, new required request property, changed type, narrowed enum) |
| `build/targets/scan.ps1` | `dotnet list package --vulnerable --include-transitive` and `npm audit --omit=dev` (fail on high or critical); licence check of npm dependencies against the permitted list; secret scan |
| `build/targets/mutation.ps1` | Stryker.NET configuration per core project with break threshold 70 |
| `build/ci/pr.yml`, `main.yml`, `nightly.yml`, `weekly.yml`, `release.yml` | Document 00, section 8 |

**Tests** — `tests/build/` Pester tests for the scripts (run by `./build.ps1 test-build`)

| Test file | Cases |
|---|---|
| `coverage-gate.Tests.ps1` | passes when all assemblies meet thresholds · fails when one assembly is below line threshold · fails when below branch threshold · core group overrides default · excluded namespace is ignored · excluded attribute is ignored · changed-line coverage below 90 % fails · unknown assembly uses default · malformed report fails with a clear message · web group matched by source path · web workspace below threshold fails · excluded web files (tests, generated types) ignored · changed TypeScript lines counted |
| `openapi-check.Tests.ps1` | identical documents pass · additive change passes with a notice · removed operation is breaking · new required request property is breaking · removed response property is breaking · enum value removed is breaking |
| `scan.Tests.ps1` | fixture report with a high-severity package fails |

**Verify:** `./build.ps1 test-build`; open a draft pull request and confirm the `pr` job runs and reports.

**Done when:** the pull-request pipeline runs end to end on an empty solution within 10 minutes; each gate is shown to fail on a seeded violation; the coverage table is posted as a pull-request comment.

---

### WP-0.3 — Shared kernel

**Requirements:** foundation for all modules · **Depends on:** 0.1 · **Size:** M

**Code** — `src/BuildingBlocks/PrismRag.SharedKernel`

| Type | Members and behaviour |
|---|---|
| `Error` (record) | `Code`, `Kind` (`ErrorKind` enum: Validation, Unauthenticated, Forbidden, NotFound, Conflict, PreconditionFailed, PayloadTooLarge, Unprocessable, RateLimited, NotImplemented, DependencyFailed, Unexpected), `Message`, `Metadata`; factories per kind; `WithMetadata` |
| `ValidationError` (record : `Error`) | `Errors`: field → messages |
| `Result`, `Result<T>` (readonly structs) | `IsSuccess`, `Value`, `Error`; `Success`, `Failure`; implicit conversions from `T` and `Error`; `Map`, `Bind`, `Match`, `Ensure`, async variants; throwing on wrong-state access |
| `StronglyTypedId<TSelf>` (abstract record struct pattern) and ids | `WorkspaceId`, `UserId`, `DatasetId`, `DocumentId`, `RunId`, … each with `New()`, `Parse`, `TryParse`, `ToString` (lower-case hex with prefix, e.g. `ds_…`), JSON converter |
| `IdFactory` | `NewGuid()` → UUID v7 from `TimeProvider`; the only permitted call site of GUID creation |
| `IClock` / `SystemClock` | Thin wrapper over `TimeProvider` for domain code |
| `Guard` | `NotNull`, `NotEmpty`, `InRange`, `MaxLength`, returning `Result` or throwing `ArgumentException` variants |
| `IDomainEvent`, `Entity<TId>`, `AggregateRoot<TId>` | Event collection, equality by id |
| `PageRequest`, `Page<T>`, `Cursor` | Opaque cursor encode/decode (signed, versioned) |
| `ContentHash` | SHA-256 helpers: of stream, of string, combine; base32 short form |
| `SharingScope`, `WorkspaceRole` | Enumerations with parsing |

**Tests** — `tests/PrismRag.SharedKernel.Tests` (Unit)

| Test class | Cases |
|---|---|
| `ResultTests` | success exposes value · failure exposes error · accessing value on failure throws · `Map` transforms success only · `Bind` short-circuits on failure · `Ensure` converts to failure · `Match` selects branch · implicit conversions · async `MapAsync`/`BindAsync` |
| `ErrorTests` | factory sets kind and code · metadata is copied not shared · validation error groups messages by field · equality by value |
| `StronglyTypedIdTests` | `New` produces time-ordered ids · round-trip `ToString`/`Parse` · wrong prefix fails `TryParse` · JSON round-trip · default value is not valid |
| `IdFactoryTests` | ids generated at increasing times sort ascending · version nibble is 7 · uses supplied `TimeProvider` |
| `CursorTests` | round-trip · tampered cursor rejected · unknown version rejected |
| `ContentHashTests` | known vectors · stream and string agree · combine is order-sensitive |
| `GuardTests` | each guard: passing and failing input |
| `ResultProperties` (CsCheck) | `Map(id)` is identity · `Bind` associativity |

**Coverage:** ≥ 95 % line, ≥ 90 % branch · **Verify:** `./build.ps1 test-unit -Project PrismRag.SharedKernel.Tests`, `coverage-gate`

**Done when:** all cases pass; public API baseline committed; no dependency beyond the base class library.

---

### WP-0.4 — Port contracts

**Requirements:** FR-EXT-001, 003, 007 · **Depends on:** 0.3 · **Size:** L

**Code** — `src/BuildingBlocks/PrismRag.Abstractions` and `PrismRag.Abstractions.Agents`

| Namespace | Types (as specified in design document 03) |
|---|---|
| `Plugins` | `IPrismRagPlugin`, `PluginManifest` (with `Validate`), `PortId`, `PluginStability`, `IPluginBuilder`, `PrismRagPluginAttribute`, `ContractVersion` (`Current`, `TryParse`, `IsCompatible`) |
| `Errors` | `PortException`, `TransientPortException`, `ThrottledPortException` (`RetryAfter`), `PermanentPortException`, `CapabilityNotSupportedException` |
| `Models` | `IModelProviderPlugin`, `ModelProviderDescriptor`, `ProviderInstance`, `ModelDescriptor`, `ModelCapabilities` (flags) with `ModelCapabilitiesExtensions` (`Supports`, `ToNames`, `Parse`, `TryParse`), `IChatModelFactory`, `IEmbeddingModelFactory`, `IRerankModelFactory`, `ISpeechToTextModelFactory`, `ITextToSpeechModelFactory`, `IDocumentOcrModelFactory`, `IAccountBalanceProvider`, `AccountBalance`, `IReranker`, `RerankScore`, `RerankOptions`, `ISpeechToText`, `TranscriptionOptions`, `Transcript`, `TranscriptSegment`, `ITextToSpeech`, `SpeechOptions`, `AudioChunk`, `IDocumentOcr`, `OcrRequest`, `OcrResult`, `OcrTextBlock`, `ConnectionCheck` |
| `Search` | `ISearchIndexProvider`, `ISearchIndex`, `SearchCapabilities`, `CollectionSpec`, `CollectionStats`, `FieldSpec`, `FieldType`, `VectorMetric`, `CollectionName`, `IndexFields`, `IndexScope`, `IndexRecord`, `SparseVector`, `RecordPatch`, `FieldSelection`, `SearchRequest`, `LexicalQuery`, `WeightedTerm`, `PhraseTerm`, `FieldBoost`, `DenseQuery`, `SparseQuery`, `RegexQuery`, `FusionSpec`, `RankFeatures`, `HighlightSpec`, `SearchResponse`, `SearchHit`, `ScanRequest`, `SortField`, `FacetRequest`, `FacetBucket`, `Filter` (abstract) with the factory methods `And`, `Or`, `Not`, `Eq`, `In`, `Range`, `Contains`, `StartsWith`, `EndsWith`, `Exists`, the fluent `AndAlso`, `OrElse`, `Negate`, one record per node type, `IFilterVisitor<TResult>`, `FilterValue`, `FilterValueKind` and `FilterSerializer` |
| `Storage` | `IBlobStore`, `BlobCapabilities`, `BlobKey`, `BlobPrefix`, `BlobInfo`, `BlobPutOptions`, `ByteRange`, `BlobRef` |
| `Messaging` | `IJobQueue`, `QueueCapabilities`, `JobEnvelope`, `EnqueueOptions`, `LeaseRequest`, `LeasedJob`, `LeaseToken`, `QueueStats`, `QueueSignal`, `IEventBus`, `IntegrationEvent`, `ILeaseProvider`, `ILease` |
| `Documents` | `IDocumentParser`, `ParserDescriptor`, `IsolationMode`, `ParseRequest`, `ParserOptions`, `SourceFileInfo`, `ParsedDocument`, `DocumentInfo`, `ParsedDocumentSerializer` and the `Block` hierarchy with `TableCell`, `Position`, `BoundingBox`, `OutlineEntry`, `ImageAsset`, `StageProgress`, `StageWarning`, `ILayoutAnalyzer`, `LayoutAnalyzerDescriptor`, `LayoutOptions`, `PageImage`, `PageLayout`, `LayoutRegion`, `LayoutRegionKind`, `IChunker`, `ChunkerDescriptor`, `ChunkerOptions`, `Chunk` (with `ComputeId`), `ChunkKind`, `IChunkEnricher`, `EnricherDescriptor`, `EnrichmentContext`, `IKnowledgeCompiler`, `CompilerDescriptor`, `CompilationScope`, `CompilationContext`, `CompiledArtifact`, `CompilationOutcome`, `ITextAnalyzer`, `AnalyzerDescriptor`, `AnalysisMode`, `AnalyzedToken` |
| `Retrieval` | `IRetrievalStep`, `RetrievalDelegate`, `RetrievalContext` (contract subset), `IFusionStrategy`, `RankedList`, `FusedHit`, `IWebSearchProvider`, `WebSearchDescriptor`, `WebSearchRequest`, `WebResult` |
| `Connectors` | `IDataSourceConnector`, `ConnectorDescriptor`, `ConnectorCapabilities`, `ConnectorAuthMethod`, `ConnectorConfig`, `SyncRequest`, `SourceBatch`, `SourceItem`, `SourceItemRef`, `SnapshotRequest`, `IOAuthConnector`, `OAuthDescriptor`, `OAuthCallback`, `ConnectorCredential` |
| `Channels` | `IChatChannel`, `ChannelDescriptor`, `ChannelTransport`, `ChannelConfig`, `IChannelInbox`, `InboundMessage`, `OutboundMessage`, `InboundHttpRequest`, `WebhookReply` |
| `Sandbox` | `ICodeSandbox`, `SandboxDescriptor`, `SandboxCapabilities`, `SandboxRequest`, `SandboxFile`, `SandboxResult` |
| `Security` | `ISecretStore`, `SecretRef`, `SecretScope`, `IContentScanner`, `ScanContext`, `ScanVerdict`, `IRedactor`, `RedactionContext`, `RedactionPurpose` |
| `Operations` | `IUsageSink`, `UsageRecord`, `UsageKind`, `HealthReport`, `HealthState` |
| `Common` | `ValidationOutcome`, `ValidationIssue`, `JsonSchemaDocument` (wrapper for descriptor schemas) |
| *Agents assembly* | `IAgentToolProvider`, `ToolDescriptor`, `ToolActivationContext`, `IWorkflowNodeFactory`, `NodeDescriptor`, `NodePort`, `NodeCategory`, `NodeDefinition`, `GraphEdge`, `GraphValidationContext`, `NodeBuildContext`, `IContextProviderFactory`, `ContextProviderActivationContext`, builder extension methods `AddToolProvider`, `AddNodeFactory`, `AddContextProviderFactory` |

Every asynchronous member names its cancellation token `cancellationToken`. Records that only carry data are marked `ExcludeFromCodeCoverage`; the types with behaviour are the ones the tests below cover. The two JSON forms the contracts own (the filter tree and the parsed document) use metadata generated at build time, because `PrismRag.Abstractions` is compatible with ahead-of-time compilation.

**Tests** — `tests/PrismRag.Abstractions.Tests` (Unit), covering both contract assemblies

| Test class | Cases |
|---|---|
| `FilterTests` | builder composes And/Or/Not · structural equality · visitor visits every node type · `In` with empty set is always-false · JSON round-trip of every node type · a value keeps its kind across the round trip · text that is not a filter fails with a JSON error |
| `IndexScopeTests` | cannot construct without workspace · empty dataset list rejected · equality by workspace and set of datasets |
| `SearchRequestTests` | default fusion is weighted-sum 0.7/0.3 · default limit 64 · `IncludeUnavailable` default false · request without any query leg is invalid (`Validate`) · paging out of range and empty legs name the field |
| `FusionSpecTests` | weights must be non-negative and not both zero · RRF `k` positive |
| `SearchSchemaTests` | collection names · field factories · collection, patch, field-selection and sparse-vector rules |
| `BlobKeyTests` | factories produce the documented layout · rejects path traversal and control characters · workspace is always the first segment · parse and JSON round-trip · prefixes · byte ranges |
| `ParsedDocumentSerializationTests` | every block type round-trips with discriminator · unknown discriminator fails clearly · `schemaVersion` written · positions preserved · unknown schema version rejected |
| `ChunkTests` | deterministic id formula: same inputs → same id; any input change → different id |
| `PluginManifestTests` | id format validation · contract version parse and compatibility · `Implements` non-empty · port ids |
| `PortExceptionTests` | throttled carries retry-after · hierarchy as specified |
| `ModelCapabilitiesTests` | flag combination and parsing |
| `ValidationOutcomeTests`, `JsonSchemaDocumentTests`, `SmallContractTests` | the small types with behaviour: outcomes, schemas, secret scopes, verdicts, health reports, webhook replies, sandbox results, the retrieval context |
| `GraphValidationContextTests`, `PluginBuilderAgentExtensionsTests` | edges found by node and port · duplicate node ids rejected · each agent registration is added once and resolves from the container |
| `PublicApiTests` | the committed baseline names every public type and no type that does not exist · contract version `1.0` |

**Coverage:** ≥ 95 % line and ≥ 90 % branch on types with behaviour (records without logic excluded by attribute; group `contracts` in the thresholds file) · **Verify:** `test-unit`, `api-check`, `coverage-gate`

**Done when:** contracts compile with XML documentation on every public member; `PrismRag.Abstractions` references only the shared kernel, `Microsoft.Extensions.AI.Abstractions` and the four `Microsoft.Extensions` abstraction packages whose types `IPluginBuilder` exposes; the public-API baselines are committed at contract version `1.0`.

---
### WP-0.5 — Plugin loader, registry and SDK

**Requirements:** FR-EXT-002, 004, 005, 007; NFR-SEC-014 · **Depends on:** 0.4 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Infrastructure/Plugins` | `PluginLoadOptions` | `Enabled`, `DynamicDirectory`, `AllowList`; validated |
| | `PluginLoadException` | The one exception of plugin loading; carries the plugin id and the path of the setting at fault |
| | `PluginCatalog` | Discovers compiled-in plugins via `PrismRagPluginAttribute`: `FromAssemblies` for given assemblies, `FromHost` for the assemblies a host names in its metadata (written by `build/Plugins.props`) |
| | `DynamicPluginLoader` | Reads `plugin.json`, verifies SHA-256 against the allow-list, loads the bytes it hashed into a load context of its own that takes every assembly the host has from the host |
| | `PluginBuilder : IPluginBuilder` | Keyed registrations per port; refuses a port the manifest does not declare and a provider key that is taken |
| | `PluginHost` | Loader sequence of design document 03, section 8: resolve → version check → dependency check → bind/validate options → `Register` → check what was registered. Scopes configuration to the plugin's section |
| | `PluginRegistry` | Manifests, status, registrations, health; queried by admin endpoints |
| | `PortSelectionOptions` + `PortResolver<TPort>` | Reads `PrismRag:Plugins:<Port>:Provider` and resolves the keyed service; clear error when missing |
| | `PluginStartupValidator : IHostedLifecycleService` | Resolves each selected provider once and runs health checks before the host reports ready |
| | `PluginServiceCollectionExtensions.AddPrismRagPlugins(configuration, environment, catalog)` | Entry point used by hosts; also registers the selected provider of every required port as a plain service |
| `PrismRag.Plugins.Sdk` | `PrismRagPluginBase` | Convenience base with manifest helpers |
| | `PluginTelemetry` | `ActivitySource`/`Meter` naming helpers |
| | `templates/prismrag-plugin` | `dotnet new` template with `--kind` choices (search-index, blob, queue, model, parser, chunker, connector, channel, tool, node, sandbox) producing plugin and test projects. `--key` sets the provider key, and `--sdk-source` makes the projects reference the SDK from a source tree instead of packages. Delivered after the conformance kits of WP-0.7, which the generated test project derives from |

**Tests** — `tests/PrismRag.Infrastructure.Tests/Plugins` (Unit) with small fixture plugin assemblies under `tests/fixtures`, built by the test project: one referenced like a compiled-in plugin, one loaded from disk only, and a library only the second one uses

| Test class | Cases |
|---|---|
| `PluginCatalogTests` | finds attributed plugin · ignores assembly without attribute · duplicate id fails · reads the assemblies a host names · an entry point that cannot serve as one fails and says why |
| `PluginLoadOptionsTests` | reads the section · malformed id, repeated id and malformed hash reported |
| `PluginHostTests` | registers enabled plugin · skips disabled plugin · unknown enabled id fails naming it · contract major mismatch rejected · plugin minor newer than host rejected · missing required plugin dependency fails · invalid options fail naming the key · `Register` exception surfaces with plugin id · undeclared port, unused declared port, taken provider key and a replaced host service rejected · a plugin sees only its own settings · agent ports registered through the service collection are recorded |
| `PortResolverTests` | resolves configured provider · missing provider setting fails with setting path · configured key not registered lists available keys · a port set to `none` has no provider |
| `DynamicPluginLoaderTests` | loads allow-listed assembly · rejects hash not on list · rejects when dynamic directory disabled · shares contract types with host (type identity) · loads the plugin's own library from its folder · malformed `plugin.json` fails clearly |
| `PluginStartupValidatorTests` | a host without plugins fails naming the first missing required port · unhealthy required provider blocks readiness · unhealthy optional catalogue plugin is reported not fatal · a health check that throws counts as unhealthy · a provider that cannot be created names its plugin |
| `PluginRegistryTests` | lists manifests with status · reflects health changes |
| `PluginSdkTests` | manifest built from constructor, assembly and contract version · overrides · telemetry names |
| `TemplateTests` (Component) | the output of `dotnet new prismrag-plugin` builds for every kind, and the generated conformance class of the blob kind compiles |

**Coverage:** ≥ 95 % line, ≥ 90 % branch for `PrismRag.Infrastructure/Plugins` · **Verify:** `test-unit`, `test-component -Project PrismRag.Infrastructure.Tests`

**Done when:** a host with no plugins fails with a message naming the first missing required port; a host with in-memory plugins (from WP-0.7) starts; the template produces a building plugin.

---
### WP-0.6 — Framework probe and dependency lock

**Requirements:** R-02; design document 04, section 14 · **Depends on:** 0.1 · **Size:** S

**Code** — `tests/PrismRag.FrameworkProbe`

| File | Content |
|---|---|
| `AgentAbstractionsProbe.cs` | Static methods that reference every member listed for `Microsoft.Agents.AI.Abstractions` (calls inside never-executed lambdas, so compilation is the check) |
| `AgentsProbe.cs`, `WorkflowsProbe.cs`, `HarnessProbe.cs`, `ExtensionsAIProbe.cs`, `McpProbe.cs` | Same for the other packages in the list |
| `ProbeFindings.md` | Recorded differences between the verified versions and 1.28.0, each with the adapter change that absorbs it |

**Tests** — same project (Unit)

| Test class | Cases |
|---|---|
| `WorkflowSmokeTests` | two-executor workflow runs in lockstep and yields output · conditional edge routes by predicate · fan-out and fan-in barrier complete · `RequestPort` raises `RequestInfoEvent` and resumes on `SendResponseAsync` · checkpoint with an in-memory JSON store then `ResumeStreamingAsync` continues from the checkpoint · state written with `QueueStateUpdateAsync` is readable in the next superstep |
| `AgentSmokeTests` | `ChatClientAgent` over a scripted `IChatClient` returns text · streaming yields updates · a custom `AIContextProvider` contributes a message and is called after the run · `ChatHistoryProvider` supplies and stores history · session serialise/deserialise round-trip · function tool is invoked through the agent |
| `McpSmokeTests` | client lists tools from an in-process test server as `AIFunction`s · server exposes a tool over the HTTP transport |

**Verify:** `./build.ps1 arch`

**Done when:** the probe builds against the pinned packages; every difference from the design's assumed API is recorded and the design documents are amended where a name changed; lock files committed.

---

### WP-0.7 — Test toolkit and conformance scaffolding

**Requirements:** NFR-MNT-005; ADR-027 · **Depends on:** 0.4, 0.6 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `tests/PrismRag.Testing/Models` | `ScriptedChatClient` | Queue of scripted turns (text, tool calls, streamed chunks, errors, delays); records received requests; `Verify` helpers |
| | `RecordingChatClient`, `ReplayChatClient`, `Cassette` | Request normalisation (strip volatile fields), hash key, JSON cassette files with scrubbing rules; replay fails on unknown request with a diff |
| | `HashEmbeddingGenerator` | Token-hash bag vector of configurable dimension, L2-normalised |
| | `RecordedEmbeddingGenerator` | Lookup by text hash from a binary fixture |
| | `ScriptedReranker`, `ScriptedSpeechToText`, `ScriptedTextToSpeech` | Deterministic doubles |
| `…/Plugins` | `InMemorySearchIndexProvider` (`search.memory`) | Full `ISearchIndex` semantics in memory: BM25-style lexical scoring over analysed tokens, exact cosine, filter evaluation, fusion, rank features, regex, ordered scan; configurable capability mask |
| | `InMemoryBlobStore`, `InMemoryJobQueue`, `InMemoryEventBus`, `InMemoryLeaseProvider`, `InMemorySecretStore` | Reference implementations honouring the port semantics (lease expiry driven by `TimeProvider`) |
| | `FakeConnectorSource`, `FakeChannelPlatform`, `FakeSandbox` | Scriptable doubles for the later kits |
| | `InMemoryPlugin` (`testing.memory`) | The in-memory implementations as one plugin under the provider key `memory`, with the settings that select it, so that a host starts without any outside service |
| `…/Infrastructure` | `PostgresFixture` | Testcontainers PostgreSQL with `pgvector`; template database prepared once through the overridable `MigrateTemplateAsync`; `CreateDatabaseAsync()` clones per class; `ExecuteAsync` runs SQL through the server's own client |
| | `TestWorkspace`, `TestPrincipal` | Ambient scope helpers (completed in Phase 1) |
| | `Eventually`, `FakeClock` helpers | Polling assertions with fake time |
| `…/Data` | Builders `A.*`, fixture file accessors `Fixtures.Document("report.pdf")` | The fixture documents (`report.pdf`, `report.txt`, `table.csv`, `notes.md`) are embedded in the assembly |
| `tests/PrismRag.Conformance` | `BlobStoreConformanceTests<TFixture>`, `JobQueueConformanceTests<TFixture>`, `LeaseProviderConformanceTests<TFixture>`, `EventBusConformanceTests<TFixture>`, `SecretStoreConformanceTests<TFixture>`, `SearchIndexConformanceTests<TFixture>` | Suites per design document 03, section 10; capability-aware skipping; fallback proof by capability masking |
| | `ConformanceFixture` base and one fixture class per kit, `ConformanceTests<TFixture>`, `RequiresCapabilityAttribute` | Kit plumbing: a fixture can move a fake clock (`ElapseAsync`), a case skips itself when the capability is not declared |
| | `SearchKit`, `SearchKitCorpus`, `SearchKitScenario` | The corpus of the search kit, its ranking scenarios and the reference computations (fusion, rank features, regular expression by ordered scan, highlighting) written against the port alone |

**Tests**

| Project | Test class | Cases |
|---|---|---|
| `PrismRag.Testing.Tests` | `ScriptedChatClientTests` | returns scripted text · streams chunks in order · emits scripted tool call then consumes tool result · throws scripted error · records requests · fails when script exhausted |
| | `CassetteTests` | record then replay returns identical response · volatile fields ignored in key · unknown request fails with diff · secrets scrubbed from stored file |
| | `HashEmbeddingGeneratorTests` | deterministic · unit length · similar texts closer than unrelated · dimension honoured |
| | `RecordedEmbeddingGeneratorTests`, `ScriptedModelTests`, `FakeSandboxTests`, `FakeConnectorSourceTests`, `FakeChannelPlatformTests`, `BuilderAndFixtureTests`, `EventuallyAndClockTests` | the other doubles, the builders, the fixture documents and the helpers |
| | `PostgresFixtureTests` (Integration) | every caller gets a copy of the template of its own · the copies have the vector extension · a failure reports what the server said |
| `PrismRag.Conformance.Tests` | `InMemoryBlobStoreConformance`, `InMemoryJobQueueConformance`, `InMemoryLeaseProviderConformance`, `InMemoryEventBusConformance`, `InMemorySecretStoreConformance`, `InMemorySearchIndexConformance` | Each derives its kit; all kit cases pass against the in-memory implementation |
| | `SearchIndexFallbackTests` and the kit derived once per masked capability | each capability masked in turn yields identical ranking on the kit's fixtures · the masked store itself refuses what it does not declare |

Kit case lists (minimum):

| Kit | Cases |
|---|---|
| `TCK-BLOB` | put then get returns same bytes · 256 MiB stream with bounded memory · ranged read · head of missing returns null · overwrite replaces · delete is idempotent · list by prefix returns only that prefix · copy · keys with unicode and spaces · signed URL returns null when unsupported |
| `TCK-QUEUE` | enqueue then lease returns job · leased job invisible to others · lease expiry makes job visible again · renew extends · complete removes · abandon with delay · dedup key prevents duplicate · dead-letter after max attempts · delayed job not leased early · priority ordering · fair-share: two keys alternate · 50 concurrent consumers never double-lease (stress) · stats reflect state |
| `TCK-LEASE` | acquire grants · second acquire denied · expiry allows new owner · fencing token increases · renew by non-owner fails · release frees |
| `TCK-BUS` | published event reaches every subscription · handler failure causes redelivery · two subscribers on one subscription compete |
| `TCK-SECRET` | round-trip · stored value differs from plaintext · delete then reveal fails · rotation keeps old secrets readable · scope is part of identity |
| `TCK-SEARCH` | scope isolation (two workspaces) · upsert idempotent · get by id · delete by filter · patch · each filter operator · lexical: term weights and field boosts order results as fixture expects · phrase with slop · minimum-should-match · dense: nearest neighbours order · dense minimum similarity · weighted-sum fusion equals reference computation · RRF equals reference computation · rank features add to score · `IncludeUnavailable` · pagination stable · regex match in reading order · ordered scan · highlight marks terms · facets count · CJK and accented text round-trip · bulk 10,000 upsert and query |

**Coverage:** `PrismRag.Testing` ≥ 85 % line (it is product-shipped SDK code) · **Verify:** `test-unit`, `test-conformance`, `test-integration`, `pack`

**Done when:** all kits pass against the in-memory implementations; the search kit's reference computations are implemented independently of `InMemorySearchIndexProvider` (so the kit does not test an implementation against itself); `PrismRag.Testing` and `PrismRag.Conformance` pack as NuGet packages.

---

### WP-0.8 — Validation: canvas on the React graph library

**Requirements:** NFR-PERF-020; ADR-016; R-03 · **Depends on:** 0.1 · **Size:** S · *Time-boxed: 3 days*

The canvas uses `@xyflow/react`. This work package confirms the performance target and settles three design points before the editor is built in WP-6.15: nested container nodes, keyboard-only operation, and the shape of the editor store.

**Code** — `spikes/canvas` (throw-away, not part of the workspace build)

| Item | Content |
|---|---|
| Prototype page | Generated graphs with custom node cards (title, three settings lines, typed handles), a parent node with child nodes confined to it (loop body), pan, zoom, drag, connect, delete, minimap, automatic layout with `@dagrejs/dagre` |
| Store sketch | Zustand store holding the canvas document with narrow selectors and patch-based undo/redo; measurement of re-renders while dragging one node |
| Keyboard prototype | Arrow-key node focus, a connect mode started and completed from the keyboard, delete and duplicate |
| Measurement harness | Playwright script: load time, frames per second while dragging a node and while panning, memory, for 50 / 100 / 200 nodes |

**Acceptance**

| Measure | Pass |
|---|---|
| Open 100 nodes / 150 edges | ≤ 2 s |
| Drag and pan at 100 nodes | ≥ 30 frames/s on the reference laptop profile |
| Dragging one node | Re-renders only that node and its edges |
| Keyboard: select, move, connect, delete | Possible without a pointer |
| Nested container rendering and child confinement | Works, including moving the parent |

**Deliverable:** `spikes/canvas/REPORT.md` with measurements, recordings, the chosen patterns for containers, keyboard operation and the editor store, and any library limitation that WP-6.15 must design around.

**Done when:** the report is reviewed and its patterns are referenced from WP-6.15. If a target is missed, the report states the mitigation (for example simplified node cards while dragging) rather than a change of library.

---

### WP-0.9 — Spike: layout model pack and PDF rendering

**Requirements:** NFR-QUAL-007, NFR-PERF-011; R-01, R-11 · **Depends on:** 0.1 · **Size:** L · *Time-boxed: 2 weeks*

**Code** — `spikes/layout` (throw-away; a console project outside the solution that takes its package versions from the central list)

| Item | Content |
|---|---|
| Console harness | Renders PDF pages (PDFium wrapper), reads embedded text (PdfPig), runs a candidate model pack through ONNX Runtime on CPU, and produces regions in reading order, text lines and table structures: steps 1 to 7 and 14 of design document 05, section 6.2 |
| Candidate packs | Four manifests of permissively licensed layout, text detection, text recognition and table-structure models, each file with its source, licence and SHA-256. The models are downloaded, not committed |
| Generated page set | 60 pages drawn by the harness, so that regions, reading order, line text and table cells are known exactly: single-column, two-column, tables (bordered and borderless), figures with captions, three languages; 40 digital and 20 turned into scans |
| Real pages | 60 pages of a public data set with regions labelled by people, for region detection only. Downloaded, not committed |
| Hand-labelled golden set | **Not made by this work package.** It needs a person to choose redistributable real documents, among them real scans, and to label regions, reading order and table cells. It is a precondition of `LayoutAnalyzerGoldenTests` in WP-5.2 |
| Metrics | Region detection F1, reading-order accuracy, OCR character accuracy, table cell F1, pages per minute, peak memory; on Windows x64 and on Linux x64 in a container of the reference worker's size. Linux arm64 is left to the pipeline of WP-5.2 |
| Child-process trial | The harness run as a child process under a resident-memory watchdog, a managed-heap limit and a time limit, with deliberate crashes and broken inputs |

**Acceptance**

| Measure | Pass |
|---|---|
| Reading-order accuracy | ≥ 0.95 |
| Table cell F1 | ≥ 0.90 |
| Throughput on the reference worker | ≥ 6 pages/min scanned, ≥ 20 pages/min digital |
| Peak memory per process | ≤ 3 GiB |
| Licences | All models and native assets permissive and redistributable or downloadable |
| Crash containment | Parent survives child crash and memory-limit kill |

The two quality measures are judged on the generated page set. Passing there is necessary, not sufficient: the report says what the generated pages lack, and the measures are judged again on the hand-labelled set in WP-5.2 and WP-5.3.

**Deliverable:** `spikes/layout/REPORT.md` with results per pack and platform, the chosen default pack and its manifest, the pre- and post-processing parameters, the findings the design must take up, and — if targets are missed — the fallback decision (make a remote parser plugin the recommended default for scanned documents and relax NFR-QUAL-007 for the built-in pack, recorded as a requirement change).

**Done when:** the report is reviewed; the amendments it proposes to design document 05, section 6 are accepted or rejected and the document is changed accordingly; a person has taken on the hand-labelled golden set for `tests/fixtures/layout-golden`.

---
### WP-0.10 — Walking skeleton and architecture tests

**Requirements:** NFR-AVAIL-008, NFR-OBS-001, NFR-MNT-006, NFR-PORT-009 · **Depends on:** 0.5, 0.7 · **Size:** M

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.ServiceDefaults` | `AddServiceDefaults`, `MapDefaultEndpoints` | OpenTelemetry (traces, metrics, logs; OTLP exporter), health checks (`/health/live`, `/health/ready`), resilience defaults |
| `PrismRag.Infrastructure/Hosting` | `HostRoleOptions`, `HostRoles` (flags), `HostKind`, `RoleGate` | Parse `PrismRag:Host:Roles`; conditional registration of role services |
| | `GracefulShutdown` | Stop intake, drain window, lease release hook |
| | `HostHeartbeatService`, `IHostHeartbeatWriter` | Writes `host_heartbeats` (no-op until Phase 1 persistence) |
| | `AddPrismRagHost` | What both hosts set up the same way: roles, plugins with their readiness check, graceful shutdown, heartbeat |
| `PrismRag.Infrastructure/Plugins` | `PluginReadinessCheck` | Makes `/health/ready` reflect the plugin registry |
| `PrismRag.Api` | `Program`, `ApiHost` | Service defaults, plugin host, problem-details handler, OpenAPI document, `GET /api/v1/system/info` (version, roles, plugins, telemetry). `ApiHost` holds the composition so that a test builds the same host on a test server |
| | `ProblemMapping` | The one mapper from `Error` to an RFC 9457 problem document |
| `PrismRag.Worker` | `Program` | Service defaults, plugin host, role gate, health endpoints |
| `PrismRag.AppHost` | `AppHost` | PostgreSQL resource (with `pgvector` image), API and worker projects, the web client's Vite dev server through the JavaScript hosting integration (proxying API paths to `PrismRag.Api`), health-check wiring |
| `build/Plugins.props` | *Walking skeleton* group | Compiles the in-memory plugin of the test toolkit into the hosts until the first real providers exist; only the Development settings enable it |
| `tests/PrismRag.ArchitectureTests` | `ArchitectureRules` and the rule classes | Rules below; each rule is a function that returns what breaks it |

**Tests**

| Project | Test class | Cases |
|---|---|---|
| `PrismRag.ArchitectureTests` (Unit) | `ModuleBoundaryTests` | a module assembly references other modules only via `*.Contracts` and along the module graph · no module references any `PrismRag.Plugins.*` assembly · no cycles between modules (graph from design document 01) · every project under `src` is referenced by the tests |
| | `LayeringTests` | `Domain` namespaces do not reference EF Core, ASP.NET Core or Agent Framework · `Abstractions` references only allowed assemblies · `Contracts` projects expose no EF or framework types |
| | `VisibilityTests` | types in module projects are internal except `<Name>Module` · every public type in the contract assemblies has XML documentation |
| | `ConventionTests` | async methods end with `Async` and accept a `CancellationToken` · no `IWorkspaceContext` parameter on repository methods · handlers return `Result` types · test classes have a category trait or inherit the default |
| | `PreviewDependencyTests` | only projects listed in `PreviewAdapters.txt` reference pre-release packages |
| | `SeededViolationTests` | each rule fails against a seeded violation: a fixture assembly for the rules about types, a made-up reference graph for the rules about references (proves the rule works) |
| `PrismRag.Infrastructure.Tests` (Unit) | `HostRolesTests` | parse `all` · parse list · unknown role fails · API host always has `api` · worker rejects `api` |
| | `GracefulShutdownTests` | stops intake first · waits for in-flight work up to the window · invokes lease release |
| | `HostHeartbeatServiceTests` | a heartbeat at once and at every interval |
| `PrismRag.E2E.Tests` (E2E) | `SkeletonTests` | AppHost starts · `/health/live` 200 · `/health/ready` 200 with in-memory plugins, for the API host and the worker · `/api/v1/system/info` returns version and roles · a path that does not exist returns problem details with a trace id · the API host exports telemetry under the name of its resource |
| `PrismRag.Api.Tests` (Component) | `ProblemDetailsTests` | each `ErrorKind` maps to its status code · validation error lists fields · unexpected error hides detail · an unhandled exception returns problem details with a trace id |
| | `SkeletonHostTests` | live and ready · an unhealthy plugin behind a selected port makes the host not ready · system info · the OpenAPI document is served · a host without plugins fails naming the first missing port · the trace id of a problem is the id of the request's trace |

**Coverage:** default thresholds for touched projects · **Verify:** `./build.ps1 ci-pr`

**Done when:** exit criteria 1–3 of this phase hold; the Aspire dashboard shows traces, metrics and logs from both hosts.