# Conformance kits

**Level:** Intermediate → Advanced · **Status:** Available now — thirteen kits for ports, and `TCK-TEMPLATE` for the built-in templates, with the test toolkit `PrismRag.Testing`

## In short

A conformance kit is a shared test suite that every implementation of a port must pass. You derive one class from the kit, supply a fixture that creates your implementation, and run it: a provider is finished when every case passes or is skipped for a capability it does not declare. The kits live in [`tests/PrismRag.Conformance`](../../tests/PrismRag.Conformance), a library that ships as the package `PrismAI.RAG.Conformance`.

## Why kits exist

The plugin model promises that you can swap a provider by configuration alone. That promise only holds if every provider behaves the same where it matters: a leased job is invisible to other consumers, a missing blob is a permanent failure, a search never returns a record of another tenant, a supporting function gives the same output for the same input, a strategy reaches passages only through the pipeline. A kit writes those rules down as tests. Passing the kit is a requirement for a first-party plugin, and the plugin template generates the derived class for you.

## The pieces

| Type | Role |
|---|---|
| `ConformanceFixture` | Base of the port fixtures; implements `IAsyncLifetime`. Override `InitializeAsync` to start what the implementation runs on (a container, a folder), `DisposeAsync` to clean up, and `ElapseAsync(TimeSpan, CancellationToken)` to move a fake clock (the default waits for real) |
| `BlobStoreFixture`, `JobQueueFixture`, `LeaseProviderFixture`, `EventBusFixture`, `SecretStoreFixture`, `SearchIndexFixture`, `ChunkerFixture`, `CompilerFixture`, `ConnectorFixture`, and the fixtures of the parser and analyser kits | One per kit; each has an abstract property for the implementation under test and a few optional overrides |
| `ConformanceTests<TFixture>` | Base of the port kits: `Fixture`, `Cancellation`, `Unique(prefix)` for names no other test uses, and `Requires(declared, required)` for capability skipping |
| `…ConformanceTests<TFixture>` | The port kits (table below) |
| `FunctionKit`, `StrategyKit`, `TemplateKit` | The kits of supporting functions, retrieval strategies and templates, which run an implementation against generated inputs or a recording pipeline rather than a fixture of infrastructure |
| `SearchKit`, `SearchKitCorpus`, `SearchKitScenario` | The search corpus, its ranking scenarios, and reference computations of fusion, rank features, regular expressions and highlighting written against the port alone |
| `ScriptedAgenticRetriever` | A stand-in for a host's `IAgenticRetriever`, for tests of the strategy `agentic` |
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

The fixture is created once per test class, and the cases share it, so each case uses `Unique(…)` names or fresh tenant identifiers and never assumes an empty store. A complete worked example, a blob store that passes `TCK-BLOB`, is in [Writing a plugin](writing-a-plugin.md#step-8--test-with-the-conformance-kit).

| Fixture | Override | Default | Use |
|---|---|---|---|
| `BlobStoreFixture` | `LargeObjectBytes` | 256 MiB | The size of the large-object case; lower only with a reason |
| | `HoldsContentInMemory` | `false` | `true` for a store that keeps content in the test process; the 64 MiB memory bound is then not applied |
| `SecretStoreFixture` | `ReadStoredPayloadsAsync` | returns null | Return what the store keeps at rest, so the kit can check that no value is stored as plaintext; null skips that check |
| `SearchIndexFixture` | `BulkRecords` | 10,000 | Records of the bulk case |
| any | `ElapseAsync` | real delay | Move a fake clock |

## Capability-based skipping

A case that needs an optional capability starts with, for example:

```csharp
Requires(Queue.Capabilities, QueueCapabilities.DelayedDelivery);
```

`Requires` calls `Assert.SkipUnless`; the case is reported as skipped with *The implementation does not declare the capability DelayedDelivery.* The capability is read from the instance under test at run time, which is why the skip is a call and not an attribute. Declaring a capability you do not implement makes the matching cases run and fail, which is the point.

For search, skipping is not the whole story. Where a store lacks `ServerSideFusion`, `RankFeatures`, `Regex` or `Highlight`, the retrieval pipeline supplies the feature itself, and the kit proves the fallback: `SearchKit` holds a reference computation of each, and `PrismRag.Conformance.Tests` runs the kit on the in-memory store with each of those capabilities masked and checks that the identifiers and scores of the ranking scenarios are the same as the full store's.

## What each kit checks

| Kit | Implementation | What it proves |
|---|---|---|
| `TCK-BLOB` | `IBlobStore` | Put then get returns the same bytes and content type; an empty blob; 256 MiB streamed with under 64 MiB managed-heap growth; ranged reads (`RangedReads`); head of a missing blob is null; reading or copying a missing blob is a `PermanentPortException`; overwrite replaces; `Overwrite = false` fails and keeps the first; delete is idempotent; listing by prefix returns only that prefix and never another tenant's; copy is independent; keys with spaces, Unicode and reserved characters round-trip; a read URL is null unless `SignedUrls` |
| `TCK-QUEUE` | `IJobQueue` | Enqueue then lease; a leased job is invisible to others; lease expiry makes it visible again; renew, complete, abandon now and after a delay (`DelayedDelivery`); deduplication (`Deduplication`); release without counting the attempt (`UncountedRelease`); dead-letter after the last attempt; priority order (`Priorities`); fair-share alternation (`FairShare`); 50 concurrent consumers never lease a job twice; stats; `WaitForWorkAsync` yields when a job arrives |
| `TCK-LEASE` | `ILeaseProvider` | A free resource is granted, a held one denied; expiry grants a new owner; the fencing token grows with every grant; renewal by the owner keeps it, by one who lost it fails; release frees at once; under contention exactly one wins |
| `TCK-BUS` | `IEventBus` | Publish reaches every subscription; a failing handler gets the event again; two handlers on one subscription share the events; disposing a subscription ends it |
| `TCK-SECRET` | `ISecretStore` | Store then reveal; nothing kept as plaintext (when the fixture can read the store); delete then reveal fails permanently; key rotation keeps old secrets readable; the same name in two scopes is two secrets |
| `TCK-SEARCH` | `ISearchIndexProvider`, `ISearchIndex` | A record of another tenant or of a dataset outside the scope is never returned; the same identifier in two tenants is two records; string principals in the access fields filter as the pipeline writes them; upsert is idempotent; get with field selection; delete and patch (`PartialUpdate`) by filter within scope; `EnsureCollection` is idempotent and may add a field; every filter operator; lexical ranking (`Lexical`); nearest neighbours (`Dense`); fusion equal to the reference (`ServerSideFusion`); rank features; paging; regular expressions in reading order; scans; highlighting; facets; text outside ASCII; a 10,000-record bulk |
| `TCK-PARSER` | `IDocumentParser` | The parsed document of each sample equals its committed golden form (`<file>.parsed.json`, canonical JSON with volatile values scrubbed and positions rounded); reading order and positions; progress and cancellation; malformed input is a `PermanentPortException`; the descriptor names the formats it reads. Setting the environment variable the kit names rewrites the golden files instead of comparing |
| `TCK-CHUNKER` | `IChunker` | Chunks keep to the token budget unless one indivisible block is larger; no word of the text is lost and none is repeated beyond the overlap; positions are kept; identifiers are deterministic |
| `TCK-COMPILER` | `IKnowledgeCompiler` | Every artifact has a key unique in the run and a title; edges join artifacts the compilation wrote; every artifact cites chunks that were in scope; compiling the same chunks again writes the same artifacts; after a removal no artifact cites what went |
| `TCK-ANALYZER` | `ITextAnalyzer` | On samples in each language it serves: offsets map every token back to the text; analysis is idempotent on its own output, deterministic and in the order of the text; empty text, whitespace and punctuation give no tokens; a very long token neither fails nor points outside the text; a query never holds more tokens than the index holds for the same text |
| `TCK-CONNECTOR` | `IDataSourceConnector` | Descriptor and settings schema; settings valid; full load with content; incremental window; resume from every checkpoint; snapshot completeness; deletions reported by a connector that detects them; throttling as `ThrottledPortException` with the time to wait; an OAuth credential renewed to a later expiry. A fixture changes its source (an emulator, a recording, or `FakeSourceProtocol`); `FakeConnector` over `FakeSourceProtocol` is the kit's own self-test |
| `TCK-FUNCTION` | `IKnowledgeFunction` | A thousand runs over inputs generated from the input schema: an equal input gives an equal output, the output meets the output schema, and the call returns within its time limit. The context offers no clock but the run's time, and reference data that only records what is asked, so a function that reaches beyond its input fails the first check |
| `TCK-STRATEGY` | `IRetrievalStrategy` | Run against a recording pipeline: the descriptor is well formed; passages come only through the pipeline and none is invented; no dataset outside the retrieval's is asked for; it answers, complete or partial, when its model budget is spent; a failing pipeline makes it fail rather than answer with nothing said; it returns soon after a deadline that has passed |
| `TCK-TEMPLATE` | A set of templates | Not a port. Each template validates without an error, and its test run on the kit's sample gives the recorded stage results: the stages, how each ended, and their counters |

Web search providers have no shared kit: `websearch.searxng` and `websearch.brave` are tested in their own projects against the documented request and answer shapes.

The derived classes in the repository include `PrismRag.Conformance.Tests` (every port kit on the in-memory implementations, with masked runs of the search kit; `TCK-FUNCTION` on the twelve built-in functions), the PostgreSQL, Qdrant, Elasticsearch, OpenSearch, Azure AI Search and VectorData search plugins' projects (`TCK-SEARCH`), `PrismRag.Plugins.Queue.Postgres.Tests` and `PrismRag.Plugins.Messaging.Tests` (`TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS`), the storage and secrets plugins' projects (`TCK-BLOB`, `TCK-SECRET`, the vault stores on emulators in containers), the parser, chunker, compiler and analyser plugins' projects, the connector plugins' projects (`TCK-CONNECTOR`), `PrismRag.Retrieval.Tests` (`TCK-STRATEGY`) and `PrismRag.Templates.Tests` (`TCK-TEMPLATE` on the built-in ingestion templates). The Azure AI Search cases are skipped unless `PRISM_RAG_TEST_AZURE_SEARCH_ENDPOINT` and `PRISM_RAG_TEST_AZURE_SEARCH_API_KEY` name a service, since it has no emulator.

## Running the kits

From the solution root (`products/Prism-RAG/Prism-RAG`):

```powershell
./build.ps1 test-conformance                                         # every class with Category=Conformance in the solution
./build.ps1 test-conformance -Project PrismRag.Conformance.Tests     # one project
dotnet test --project tests/PrismRag.Conformance.Tests/PrismRag.Conformance.Tests.csproj --filter-class "*InMemoryBlobStoreConformance"
```

Conformance classes carry the trait `Category=Conformance`. The kits on PostgreSQL, Qdrant and the other servers need Docker for Testcontainers. Results and coverage land in `artifacts/test/conformance`. `-Changed` is accepted for the pipeline; every kit runs.

In your own plugin repository, run `dotnet test --project <Your>.Tests` with a `global.json` that selects Microsoft.Testing.Platform (see [Writing a plugin, step 8](writing-a-plugin.md#step-8--test-with-the-conformance-kit)). Filters are `--filter-class`, `--filter-method` and `--filter-trait`, not `--filter`.

## The test toolkit: `PrismRag.Testing`

[`tests/PrismRag.Testing`](../../tests/PrismRag.Testing) is the toolkit the kits stand on, and it is meant for plugin authors too (package `PrismAI.RAG.Testing`).

| Folder | Types | Use |
|---|---|---|
| `Plugins` | `InMemorySearchIndexProvider` (with a capability mask), `InMemoryBlobStore`, `InMemoryJobQueue`, `InMemoryEventBus`, `InMemoryLeaseProvider`, `InMemorySecretStore` | Reference implementations honouring port semantics, with time from `TimeProvider` |
| | `InMemoryPlugin` (`testing.memory`, key `memory`) | All of the above as one plugin, so that a test host starts without outside services |
| | `FakeConnectorSource`, `FakeScanningDaemon` | Scriptable doubles of a connector's source and of a clamd daemon |
| `Models` | `ScriptedChatClient`, `ScriptedReranker`, `ScriptedSpeechToText`, `ScriptedTextToSpeech`, `HashEmbeddingGenerator`, `RecordedEmbeddingGenerator`, `ScriptedModelProvider`, `UnreachableModelProvider`, `Cassette` with `RecordingChatClient` and `ReplayChatClient` | Deterministic model doubles, in front of Prism Gateway's resolver; record real exchanges once and replay them offline |
| `Infrastructure` | `PostgresFixture` (Testcontainers PostgreSQL with `pgvector`), `QdrantFixture`, `Eventually`, `FakeClock`, `TestWorkspace`, `TestPrincipal`, `TestSubjects` | Integration plumbing and polling assertions |
| `Data` | Builders `A.*`; `Fixtures.Document(…)` and the other embedded documents | Test data |

## Packages

`./build.ps1 pack` packs every project that sets `IsPackable` into `artifacts/packages`, among them `PrismAI.RAG.Testing`, `PrismAI.RAG.Conformance`, `PrismAI.RAG.Plugins.Sdk` and the contracts it rests on, at the solution version (`1.0.0`). They are published with the first release, which is not made yet. Until then, reference the kits from a source tree (the template's `--sdk-source`), or add `artifacts/packages` as a local feed. Kits are versioned with the contracts.

## Related

- [Writing a plugin](writing-a-plugin.md), [Port reference](port-reference.md), [The plugin model](README.md)
- [Contributing: building and testing](../contributing/building-and-testing.md), [quality gates](../contributing/quality-gates.md)
- Specification: [design 03 — Ports and plugins](../../../design/design/03-ports-and-plugins.md); [design 11 — Traceability, test strategy and plan](../../../design/design/11-traceability-test-strategy-and-plan.md)
