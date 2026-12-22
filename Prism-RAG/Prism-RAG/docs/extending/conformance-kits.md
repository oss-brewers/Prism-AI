# Conformance kits

**Level:** Intermediate → Advanced · **Status:** Partly available — six kits exist (`TCK-BLOB`, `TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS`, `TCK-SECRET`, `TCK-SEARCH`); the others arrive with the work packages named below

## In short

A conformance kit is an abstract test suite that every implementation of a port must pass. You derive one class from the kit in your own test project, give it a fixture that creates your implementation, and run it. Because the PostgreSQL queue, the in-memory queue and your queue all pass the same suite, the platform can treat them as interchangeable. Kits skip a case when your implementation does not declare the capability it needs, so a simple provider is not failed for lacking an optional feature.

## Why kits exist

The plugin model promises that you can swap a provider by configuration alone ([design 03 §1](../../../design/03-plugin-architecture.md#1-goals), NFR-MNT-005). That promise only holds if every provider behaves the same where it matters: a leased job is invisible to other consumers, a missing blob is a permanent failure, a search never returns a record of another workspace. A kit writes those rules down as tests. Passing the kit is a merge requirement for a first-party plugin, and the plugin template generates the derived class for you.

## The pieces

Everything lives in [`tests/PrismRag.Conformance`](../../tests/PrismRag.Conformance), a library (not a test project) that ships as the package `PrismAI.RAG.Conformance`.

| Type | Role |
|---|---|
| `ConformanceFixture` | Base of every fixture; implements `IAsyncLifetime`. Override `InitializeAsync` to start what the implementation runs on (a container, a folder), `DisposeAsync` to clean up, and `ElapseAsync(TimeSpan, CancellationToken)` to move a fake clock (the default waits for real) |
| `BlobStoreFixture`, `JobQueueFixture`, `LeaseProviderFixture`, `EventBusFixture`, `SecretStoreFixture`, `SearchIndexFixture` | One per kit; each has one abstract property for the implementation under test (`Store`, `Queue`, `Leases`, `Bus`, `Secrets`, `Provider`) and a few optional overrides |
| `ConformanceTests<TFixture>` | Base of every kit: `Fixture`, `Cancellation`, `Unique(prefix)` for names no other test uses, and `Requires(declared, required)` for capability skipping |
| `BlobStoreConformanceTests<TFixture>`, `JobQueueConformanceTests<TFixture>`, `LeaseProviderConformanceTests<TFixture>`, `EventBusConformanceTests<TFixture>`, `SecretStoreConformanceTests<TFixture>`, `SearchIndexConformanceTests<TFixture>` | The kits |
| `SearchKit`, `SearchKitCorpus`, `SearchKitScenario` | The search corpus, its ranking scenarios, and reference computations of fusion, rank features, regular expressions and highlighting written against the port alone |
| `RequiresCapabilityAttribute` | Names the capability a case needs as a test trait (`Capability=…`), for filtering |

## Using a kit

```csharp
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;

public sealed class AcmeQueueFixture : JobQueueFixture
{
    public override IJobQueue Queue { get; } = new AcmeJobQueue();
}

public sealed class AcmeQueueConformance(AcmeQueueFixture fixture)
    : JobQueueConformanceTests<AcmeQueueFixture>(fixture), IClassFixture<AcmeQueueFixture>;
```

The fixture is created once per test class, and the cases share it, so each case uses `Unique(…)` names or fresh workspace ids and never assumes an empty store. A complete worked example, a blob store that passes `TCK-BLOB`, is in [Writing a plugin](writing-a-plugin.md#step-8--test-with-the-conformance-kit).

Fixture options worth knowing:

| Fixture | Override | Default | Use |
|---|---|---|---|
| `BlobStoreFixture` | `LargeObjectBytes` | 256 MiB | The size of the large-object case; lower only with a reason |
| | `HoldsContentInMemory` | `false` | `true` for a store that keeps content in the test process; the 64 MiB memory bound is then not applied |
| `SecretStoreFixture` | `ReadStoredPayloadsAsync` | returns null | Return what the store keeps at rest, so the kit can check that no value is stored as plaintext; null skips that check |
| `SearchIndexFixture` | `BulkRecords` | 10,000 | Records of the bulk case |
| any | `ElapseAsync` | real delay | Move a fake clock (the PostgreSQL queue's fixture uses `FakeTimeProvider`) |

## Capability-based skipping

A case that needs an optional capability starts with, for example:

```csharp
Requires(Queue.Capabilities, QueueCapabilities.DelayedDelivery);
```

`Requires` calls `Assert.SkipUnless`; the case is reported as skipped with *The implementation does not declare the capability DelayedDelivery.* The capability is read from the instance under test at run time, which is why the skip is a call and not an attribute. The rule for a provider is: **finished when every case passes or is skipped for a capability it does not declare.** Declaring a capability you do not implement makes the matching cases run and fail, which is the point.

For search, skipping is not the whole story. The platform promises fallbacks when a store lacks `ServerSideFusion`, `RankFeatures`, `Regex` or `Highlight`, and the kit proves them: `SearchKit` holds a reference computation of each fallback, written against the port alone, and `PrismRag.Conformance.Tests` runs the kit six times on the in-memory store (once full, once with each of those four capabilities masked, once with all optional capabilities masked). `SearchIndexFallbackTests` then checks that ids and scores of 13 scenarios are identical between a masked store answered through the reference and the full store, and that the masked store itself refuses what it does not declare. The reference computations *define* what the platform's fallbacks must produce when they arrive with WP-4.2 and WP-4.3.

## What each kit checks

### Available now

| Kit | Port | Cases | What it proves |
|---|---|---|---|
| `TCK-BLOB` | `IBlobStore` | 17 | Put then get returns the same bytes and content type; an empty blob; 256 MiB streamed with under 64 MiB managed-heap growth; ranged reads (`RangedReads`); head of a missing blob is null; reading or copying a missing blob is a `PermanentPortException`; overwrite replaces; `Overwrite = false` fails and keeps the first; delete is idempotent; listing by prefix returns only that prefix and never another workspace; copy is independent; keys with spaces, Unicode and reserved characters round-trip; a read URL is null unless `SignedUrls` |
| `TCK-QUEUE` | `IJobQueue` | 19 | Enqueue then lease; an empty queue; a leased job is invisible to others; lease expiry makes it visible again; renew extends; complete removes; abandon gives back at once and after a delay (`DelayedDelivery`); a deduplication key keeps one job (`Deduplication`); release without counting the attempt (`UncountedRelease`); dead-letter after the last attempt; a delayed job is not leased early; priority order (`Priorities`) and order within a priority; fair-share alternation and filtering (`FairShare`); 50 concurrent consumers never lease a job twice; stats; operations on a lease that is not held fail permanently; `WaitForWorkAsync` yields when a job arrives |
| `TCK-LEASE` | `ILeaseProvider` | 8 | A free resource is granted, a held one denied; expiry grants a new owner; the fencing token grows with every grant; renew by the owner keeps it, renew by one who lost it fails; release frees at once; under contention exactly one wins |
| `TCK-BUS` | `IEventBus` | 4 | Publish reaches every subscription; a failing handler gets the event again; two handlers on one subscription share the events; disposing a subscription ends it |
| `TCK-SECRET` | `ISecretStore` | 8 | Store then reveal (several values); nothing kept as plaintext (when the fixture can read the store); delete then reveal fails permanently; key rotation keeps old secrets readable; the same name in two scopes is two secrets; storing a name twice keeps both readable by their references |
| `TCK-SEARCH` | `ISearchIndexProvider`, `ISearchIndex` | 51 with the filter matrix | A record of another workspace or of a dataset outside the scope is never returned; the same id in two workspaces is two records; upsert is idempotent and a new version replaces the old; get by id with field selection; delete and patch (`PartialUpdate`) by filter within scope; a filter on the document id as the platform writes it (`doc_` and 32 hexadecimal digits) selects that document's records in a scan, a search, a facet and a delete; `EnsureCollection` is idempotent and may add a field; every filter operator (`FilterPushdown`); lexical ranking, term weights, field boosts, phrase slop, minimum-should-match (`Lexical`); nearest neighbours and minimum similarity (`Dense`); weighted-sum and reciprocal-rank fusion equal the reference (`ServerSideFusion`); rank features; unavailable records; paging joins up; regular expressions in reading order; ordered and unordered scan (`OrderedScan`); highlighting (`Lexical`); facets (`Facets`); text outside ASCII round-trips; 10,000-record bulk. A store without the lexical leg is searched by its dense leg in the cases about scope, availability, rank features and paging, as the platform's recall step searches it |

The derived classes in the repository: `PrismRag.Conformance.Tests` (every kit on the in-memory implementations, 472 cases of which 23 are skipped for masked capabilities, among them a run of the search kit without the lexical leg), `PrismRag.Plugins.Queue.Postgres.Tests` (`TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS` on a PostgreSQL container), `PrismRag.Plugins.Storage.FileSystem.Tests` (`TCK-BLOB`), `PrismRag.Plugins.Secrets.DataProtection.Tests` (`TCK-SECRET`), `PrismRag.Plugins.Search.Elasticsearch.Tests` and `PrismRag.Plugins.Search.OpenSearch.Tests` (`TCK-SEARCH` and its masked run on an Elasticsearch 9.2 and an OpenSearch 3.3 container) `PrismRag.Plugins.Secrets.Tests` (`TCK-SECRET` on OpenBao, Lowkey Vault and Moto, emulators of Vault, Azure Key Vault and AWS, in containers), `PrismRag.Plugins.Search.VectorData.Tests` (`TCK-SEARCH` on two `Microsoft.Extensions.VectorData` connectors: the in-memory one, with a masked run, and pgvector on a PostgreSQL container) and `PrismRag.Plugins.Search.AzureAISearch.Tests` (`TCK-SEARCH` and its masked run against a real Azure AI Search service, which has no emulator: the cases are skipped unless `PRISMRAG_TEST_AZURE_SEARCH_ENDPOINT` and `PRISMRAG_TEST_AZURE_SEARCH_API_KEY` name a service and an admin key; `PRISMRAG_TEST_AZURE_SEARCH_DELAY_SECONDS`, 2 unless set, is how long a write waits to become searchable. Each run makes indexes under a prefix of its own and drops them; the store's requests and its reading of the answers are tested without a service, against a fake that checks the documented shapes).

### Designed

| Kit | Port | Arrives with | What it will prove (from [design 03 §10](../../../design/03-plugin-architecture.md#10-conformance-kits)) |
|---|---|---|---|
| `TCK-MODEL-CHAT`, `TCK-MODEL-EMBED` | `IChatModelFactory`, `IEmbeddingModelFactory` | WP-2.5 (R1) | Streaming and non-streaming, cancellation, tool-call round trip, structured output, usage, error mapping for 401, 429 and 5xx; embedding order and dimensions — against a scripted HTTP fake, plus an opt-in live tier |
| `TCK-ANALYZER` | `ITextAnalyzer` | WP-3.4 (R1) | Tokenisation fixtures per language, offsets, idempotence |
| `TCK-PARSER`, `TCK-CHUNKER` | `IDocumentParser`, `IChunker` | WP-3.7 (R1) | Golden parsed documents, monotonic reading order, positions in page bounds, progress, cancellation, malformed input as `PermanentPortException`; token budgets, no lost or duplicated content, deterministic ids |
| `TCK-NODE` | `IWorkflowNodeFactory` | WP-3.11 (R1), extended in Phase 6 | Config schema validity, validation messages, declared message types, checkpoint round trip of node state |
| `TCK-WORKFLOWHOST` | `IWorkflowHost` | WP-3.15 (R1) | Gap-free event sequences stored before delivery; late observers replay then follow; suspend and resume on another replica; cancel; take-over after a replica dies; one replica per run; idempotent start; workspace isolation |
| `TCK-MODEL-RERANK` | `IRerankModelFactory` | WP-5.10 (R2), available | One score per document by index, order independence, normalisation to 0–1, empty input without a request, error mapping (429 with `Retry-After`, 5xx, 4xx); a fixture scripts the provider's HTTP API through `IRerankWire` |
| `TCK-TOOL`, `TCK-WEBSEARCH` | `IAgentToolProvider`, `IWebSearchProvider` | WP-6.8 (R3) | Schema validity, argument validation, SSRF guard on outbound calls, no credential in results; result shape and error mapping |
| `TCK-SANDBOX` | `ICodeSandbox` | WP-6.10 (R3) | Output capture, time, memory and output limits, network and filesystem denied, file in and out |
| `TCK-COMPILER` | `IKnowledgeCompiler` | WP-7.3 (R4) | Structural validity, source references, idempotent re-run, removal handling (planned in the implementation plan; not in the kit table of design 03) |
| `TCK-CONNECTOR` | `IDataSourceConnector` | WP-8.1 (R4), available | Descriptor and schema, settings valid, full load with content, incremental window, resume from every checkpoint, snapshot completeness, deletions reported by a connector that detects them, throttling as `ThrottledPortException` with the time to wait, OAuth credential renewed to a later expiry. A fixture derives from `ConnectorFixture` and changes its source (an emulator, a recording, an in-process fake of the protocol, or `FakeSourceProtocol`), and overrides `ExternalIdOf` when the source names items otherwise than the kit's ids (a site by address); `FakeConnector` over `FakeSourceProtocol` is the kit's own self-test (`ConnectorKitSelfTests`) |
| `TCK-CHANNEL` | `IChatChannel` | WP-8.6 (R4), available | Descriptor and schema, settings valid, a signed request delivered as its message and a forged one rejected without delivery, a message up to the platform's limit sent whole and in order, the platform's rate limit as `ThrottledPortException`, a long-lived connection delivering until it is closed. A fixture derives from `ChannelFixture` and drives its platform (an emulator, a recording, or `FakePlatform`); `FakeChatChannel` over `FakePlatform` is the kit's own self-test (`ChannelKitSelfTests`, `LiveChannelKitSelfTests`). A platform where every message is addressed to the assistant (WhatsApp) gives no unaddressed message, and the kit checks the addressed one alone. The first-party channels run it against a local server that plays their platforms (`tests/PrismRag.Plugins.Channels.Tests`) |

## Running the kits

From the solution root (`Prism-RAG/`):

```powershell
./build.ps1 test-conformance                                         # every class with Category=Conformance in the solution
./build.ps1 test-conformance -Project PrismRag.Conformance.Tests     # one project
dotnet test --project tests/PrismRag.Conformance.Tests/PrismRag.Conformance.Tests.csproj --filter-class "*InMemoryBlobStoreConformance"
```

Conformance classes carry the trait `Category=Conformance` (`PrismRag.Conformance.Tests` sets it as the project's `DefaultTestCategory`; the plugin test projects put `[Trait("Category", "Conformance")]` on each class). The PostgreSQL kits need Docker for Testcontainers. Results and coverage land in `artifacts/test/conformance`. `-Changed` is accepted for the pipeline; until there are many plugins every kit runs.

In your own plugin repository, run `dotnet test --project <Your>.Tests` with a `global.json` that selects Microsoft.Testing.Platform (see [Writing a plugin, step 8](writing-a-plugin.md#step-8--test-with-the-conformance-kit)). Filters are `--filter-class`, `--filter-method` and `--filter-trait`, not `--filter`.

## The test toolkit: `PrismRag.Testing`

[`tests/PrismRag.Testing`](../../tests/PrismRag.Testing) is the toolkit the kits stand on, and it is meant for plugin authors too (it ships as the package `PrismAI.RAG.Testing`).

| Folder | Types | Use |
|---|---|---|
| `Plugins` | `InMemorySearchIndexProvider` (with a capability mask: `new InMemorySearchIndexProvider(SearchCapabilities.ServerSideFusion)` masks fusion), `InMemoryBlobStore`, `InMemoryJobQueue`, `InMemoryEventBus`, `InMemoryLeaseProvider`, `InMemorySecretStore` | Reference implementations honouring port semantics, with time from `TimeProvider` |
| | `InMemoryPlugin` (`testing.memory`, key `memory`) and `InMemoryPlugin.Settings` | All of the above as one plugin, and the settings that enable and select it, so a test host starts without outside services |
| | `FakeSandbox`, `FakeConnectorSource`, `FakeChannelPlatform` | Scriptable doubles for ports whose kits come later; for a connector with sign-in, throttling or faults between batches, use `FakeSourceProtocol` and `FakeConnector` in `PrismRag.Conformance` |
| `Models` | `ScriptedChatClient`, `ScriptedReranker`, `ScriptedSpeechToText`, `ScriptedTextToSpeech`, `HashEmbeddingGenerator`, `RecordedEmbeddingGenerator`, `Cassette` with `RecordingChatClient` and `ReplayChatClient` | Deterministic model doubles; record real exchanges once and replay them offline |
| `Infrastructure` | `PostgresFixture` (Testcontainers PostgreSQL with `pgvector`, a template database cloned per caller), `Eventually`, `FakeClock`, `TestWorkspace`, `TestPrincipal` | Integration plumbing and polling assertions |
| `Data` | Builders `A.*`; `Fixtures.Document("report.pdf")` and the other embedded documents (`report.txt`, `table.csv`, `notes.md`) | Test data |

## Packages

`./build.ps1 pack` packs every project that sets `IsPackable` into `artifacts/packages`. Today that is two packages, both at the solution version `0.1.0`:

| Package | Contents |
|---|---|
| `PrismRag.Testing` | The toolkit above |
| `PrismRag.Conformance` | The kits, depending on `PrismRag.Testing` |

`./build.ps1 pack` also packs `PrismRag.Plugins.Sdk` and the contracts it rests on (`PrismRag.Abstractions`, `PrismRag.Abstractions.Agents`, `PrismRag.SharedKernel`) since WP-9.4, and the release workflow publishes every package to nuget.org for a release tag. Until the first release, reference the kits from a source tree (the template's `--sdk-source`), or add `artifacts/packages` as a local feed. The design says a plugin will state the kit version it passes in its package metadata ([design 03 §12](../../../design/03-plugin-architecture.md#12-contract-versioning)); kits are versioned with the contracts.

## Related

- [Writing a plugin](writing-a-plugin.md), [Port reference](port-reference.md), [The plugin model](README.md)
- [Contributing: building and testing](../contributing/building-and-testing.md), [quality gates](../contributing/quality-gates.md)
- Specification: [design 03 §10 Conformance kits](../../../design/03-plugin-architecture.md#10-conformance-kits), [design 10 — test strategy and quality gates](../../../design/10-test-strategy-and-quality-gates.md); [WP-0.7](../../../implementation/01-phase-0-foundations.md)
