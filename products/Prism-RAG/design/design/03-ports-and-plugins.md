# 03 — Ports and Plugins

What in Prism-RAG can be swapped, how a plugin is written, and which plugins ship. The plugin model is the platform's own, described in full in its plugin architecture (`docs/design/03-plugin-architecture.md` of the platform, at the tag `prism-rag-platform-fixed-point`). This document says what of it remains, what is added, and what the host supplies in place of what left.

## 1. Three kinds of seam

| Kind | Who fills it | Example | Default |
|---|---|---|---|
| **Port** | A plugin, chosen by configuration | The search store, a parser, a chunker, a retrieval strategy | One shipped provider for each port |
| **Host interface** | The application that embeds Prism-RAG | The caller's principal, the audit sink, the agentic retriever | Each has a default that is safe, and some defaults are "absent" |
| **Template** | A tenant, as data | How a contract is ingested | The built-in templates |

A port varies with the deployment. A host interface varies with what Prism-RAG is embedded in. A template varies with the content.

## 2. Ports

*Stays* ports keep the interfaces of `PrismRag.Abstractions`. Port identifiers are those of `PortId`.

| Port (`PortId`) | Interface | State | Capabilities it declares |
|---|---|---|---|
| `SearchIndex` | `ISearchIndexProvider`, `ISearchIndex` | Stays; two members added in C7.2 | Lexical, dense, server-side fusion, filter push-down, regular expressions, facets, fields added in place (`AddFields`). `ListCollectionsAsync` and `CountScopesAsync`, with defaults that refuse, find a tenant's records whichever datasets the rows name ([L03](../low-level-design/L03-search-index-and-storage.md), section 3). No collection declares a sparse field |
| `BlobStore` | `IBlobStore` | Stays | Signed URLs, ranged reads, server-side copy |
| `JobQueue`, `EventBus`, `Leases` | `IJobQueue`, `IEventBus`, `ILeaseProvider` | Stays | Delayed delivery, dead letters, fair leasing |
| `Cache` | The distributed cache | Stays | — |
| `SecretStore` | `ISecretStore` | Stays | Rotation |
| `ContentScanner` | `IContentScanner` | Stays | — |
| `DocumentParser`, `LayoutAnalyzer` | `IDocumentParser`, `ILayoutAnalyzer` | Stays | Formats, isolation mode, what it extracts |
| `Chunker` | `IChunker` | Stays | — |
| `Enricher` | `IChunkEnricher` | Stays | Whether it needs a model |
| `KnowledgeCompiler` | `IKnowledgeCompiler` | Stays | Scope: document or dataset; the artifact kind |
| `TextAnalyzer` | `ITextAnalyzer` | Stays | Languages |
| `Connector` | `IDataSourceConnector`, `IOAuthConnector` | Stays | Incremental cursor, deletion detection, permissions |
| `WebSearch` | `IWebSearchProvider` | Stays | — |
| `RetrievalStep`, `FusionStrategy` | `IRetrievalStep`, `IFusionStrategy` | Stays | The order slot |
| `RetrievalStrategy` | `IRetrievalStrategy` | New | What it needs: a graph, communities, a grader, a host retriever |
| `KnowledgeFunction` | `IKnowledgeFunction` | New | Deterministic, pure |

| Port that leaves | Why |
|---|---|
| `ModelProvider` | Prism Gateway's providers |
| `Sandbox` | Prism-Agents' sandbox |
| `WorkflowHost` | No run host |
| `Channel`, `AgentTool`, `WorkflowNode`, `ContextProvider`, `ProtocolAdapter` | They serve agents and the canvas, which left |
| `UsageSink` | Prism Gateway's ledger |

The retrieval toolset is not a port any more. It was an `AgentTool` plugin; it is now a fixed set of operations of the Retrieval module, published as routes and MCP tools ([document 07](07-retrieval-strategies-and-answers.md), section 7).

### 2.1 The two new ports

```csharp
public interface IRetrievalStrategy
{
    StrategyDescriptor Descriptor { get; }                       // id, display name, settings schema, what it requires
    Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken);
}

public interface IKnowledgeFunction
{
    FunctionDescriptor Descriptor { get; }                       // id, version, summary, input and output schema, deterministic, pure
    ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken);
}
```

A strategy is given the one pipeline as a service and may call it any number of times within its bounds. It may not call the search index itself: reference rule 9 stays, and a strategy outside the Retrieval module goes through the pipeline.

A function is given its input and a context with the tenant and a reader for the tenant's own table datasets, and nothing else. It has no model, no network and no clock but the one in its context.

## 3. Host interfaces

They replace what the platform had inside itself. All are in `PrismRag.Abstractions`.

| Interface | Replaces | Default | Design |
|---|---|---|---|
| `Prism.Gateway.IModelGateway` | The Models module | None: required. The reference host registers Prism Gateway | [L01](../low-level-design/L01-contracts.md) |
| The authentication scheme, and `IPrincipalAccessor` | The Identity module's sign-in | Bearer tokens and API keys, in the reference host | [08](08-access-tenancy-and-security.md) |
| `IKnowledgeAuthorizer` | The Identity module's permission service | Over the grants table | 08 |
| `IPrincipalDirectory` | The Identity module's user and group directory | Passes the source's own names through: `user:<x>` and `group:<x>` stand for the identity provider's subject and group of that name | 08 |
| `IKnowledgeAuditSink` | The Platform module's hash-chained audit log | A structured log record | 08 |
| `IAgenticRetriever` | The agentic retrieval agent of `PrismRag.AI` | Absent: the strategy `agentic` is refused | [07](07-retrieval-strategies-and-answers.md) |
| `ISkillScriptRunner` | The sandbox, for a skill's scripts | Absent: a template that needs a script fails validation | [04](04-templates-skills-and-functions.md) |
| `Prism.Gateway.ISecretProvider`, `IEndpointGuard`, `IRedactor` | — | Prism-RAG registers its own secret store, guard and redactor behind them, for the gateway to use | 08 |

A default that is absent is a deliberate state, not a missing registration: start-up reports each as "not supplied", and the catalogue routes say which strategies and template features are unavailable for that reason.

## 4. The plugin model

Unchanged in mechanism.

| Topic | Design |
|---|---|
| Entry point | `IPrismRagPlugin` with a `PluginManifest` (id, version, the ports it provides, the contract version it was built for) and `Register(IPluginBuilder)` |
| Registration | `IPluginBuilder.AddSearchIndexProvider<T>(key)`, `AddBlobStore<T>(key)`, …, and `AddProvider<TPort, TImplementation>(PortId, key)` for the ports with many providers. The builder loses `AddCodeSandbox`, `AddUsageSink` and `AddModelProvider`, and gains `AddRetrievalStrategy<T>()` and `AddKnowledgeFunction<T>()` |
| Selection | `Prism:Rag:Plugins:<port>:Provider` for a port with one active provider. Ports with many (parsers, chunkers, enrichers, compilers, functions, strategies, connectors) register all, and a template or a data source names one by id |
| Configuration | A plugin binds its own options from `Prism:Rag:Plugins:<port>:<id>:*`, validated at start-up |
| Capability negotiation | A provider declares what it can do. The platform falls back where a capability is missing: client-side fusion, filtering in memory, keyword similarity computed in ranking. A missing capability that has no fallback is a start-up error that names it |
| Discovery | Compiled-in plugins by reference from the host, and dynamic ones from a plugin folder, with a manifest check before load |
| Isolation | In process; out of process for native parsing, through the parser host; remote, for a parser service reached over HTTP through the outbound guard |
| Contract version | A plugin built for an earlier minor contract version loads. One built for another major version is refused with a message |

## 5. Shipped plugins

| Port | Plugins | State |
|---|---|---|
| Search index | PostgreSQL (`pgvector` and full text), Qdrant, Elasticsearch, OpenSearch, Azure AI Search, and a bridge to `Microsoft.Extensions.VectorData` | Stays |
| Blob store | File system, S3-compatible, Azure Blob, Google Cloud Storage | Stays |
| Job queue | PostgreSQL, NATS, RabbitMQ, Azure Service Bus | Stays |
| Cache | Redis | Stays |
| Secrets | Data Protection, Azure Key Vault, HashiCorp Vault, AWS Secrets Manager | Stays |
| Scanning | A `clamd` client | Stays |
| Parsers | PDF, Office, text and Markdown, web pages, email, media (audio and video through a transcription model), vision (images through a chat model), a layout analyser on ONNX models, and remote parser services | Stays |
| Chunkers | Token, title, and the ten template chunkers (`one`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`) | Stays |
| Enrichers | Keywords, questions, summary, tags, metadata | Stays. Metadata becomes a built-in extraction template |
| Compilers | Tree, page index, mind map, graph, timeline, wiki, navigation directory | Stays |
| Compilers | Communities | New |
| Analysers | Standard, and CJK | Stays |
| Connectors | Thirteen: object storage (three), productivity suites and wikis (five), source code hosting, WebDAV, sitemaps, feeds, and a generic REST connector | Stays |
| Web search | Two providers, one key-less | Stays |
| Functions | `functions.builtin`: twelve | New, lifted from existing code |
| Strategies | `hybrid`, `graph`, `corrective`, `agentic`, `sql` | New as a port; `hybrid` and `sql` are existing behaviour |

Transcription and document recognition models are reached by their parser plugins through factories of their own, as today. Prism Gateway does not serve them in its version 1.0.

## 6. Conformance kits

A provider is accepted when it passes the kit of its port. The kits are xUnit base classes in `PrismRag.Conformance`.

| Kit | Port | State |
|---|---|---|
| `TCK-SEARCH` | Search index: scope, filters, the access filter, fusion equivalence, generation visibility, bulk writes; since C7.2 the chunk schema (every field of L03, section 2.1, and the kinds `entity`, `community`, `wiki`), the census (`ListCollectionsAsync`, `CountScopesAsync`) and a store without `AddFields` | Stays, with cases added |
| `TCK-BLOB` | Blob store: streaming, ranges, copy, listing | Stays |
| `TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS` | Queue (at-least-once, expiry, deduplication, fairness), leases (fencing), event bus (fan-out, redelivery) | Stays |
| `TCK-SECRET` | Secret store: rotation | Stays |
| `TCK-PARSER`, `TCK-CHUNKER`, `TCK-COMPILER` | Document processing: golden parsed documents; token budget, no loss and deterministic identifiers; valid artifacts with in-scope sources | Stays |
| `TCK-ANALYZER`, `TCK-WEBSEARCH` | Text analysers; web search providers | Stays |
| `TCK-CONNECTOR` | Connectors: resume, incremental sync, snapshot, permissions | Stays |
| `TCK-STRATEGY` | Retrieval strategies | New: only what the caller may read is returned; the deadline is honoured; every passage has a source; reaching a bound returns a partial result marked as such |
| `TCK-FUNCTION` | Functions | New: the same input gives the same output; both schemas are honoured; no network, file, clock or model access; it returns within its time limit |
| `TCK-TEMPLATE` | Not a port: a kit for a set of templates | New: each validates, and its test run on the kit's samples gives the recorded stage results |
| `TCK-MODEL-CHAT`, `TCK-MODEL-EMBED`, `TCK-MODEL-RERANK`, `TCK-TOOL`, `TCK-SANDBOX`, `TCK-NODE`, `TCK-CHANNEL`, `TCK-WORKFLOWHOST` | — | Leave, with their ports. Published once at the fixed point, for the components that took those ports to re-check against |

The kits that stay are described in the platform's test strategy (`docs/design/10-test-strategy-and-quality-gates.md` of the platform, at the tag `prism-rag-platform-fixed-point`). `TCK-COMPILER` exists in the code and is missing from the platform's own table of kits.

## 7. Worked examples

| Task | Steps |
|---|---|
| Move the search store from PostgreSQL to Qdrant | Set `Prism:Rag:Plugins:SearchIndex:Provider`; run `prism-rag admin search migrate`. Unchanged from the platform |
| Bring a store to the record schema of a new build | `prism-rag admin search migrate --schema`, with ingestion stopped: fields are added in place, or each collection is rebuilt from its own records ([L03](../low-level-design/L03-search-index-and-storage.md), section 3) |
| Add a strategy | A class that implements `IRetrievalStrategy`; a descriptor with its settings schema; `AddRetrievalStrategy<T>()`; pass `TCK-STRATEGY`. It appears in `GET /catalog/strategies` and can be named by a retrieval template |
| Add a function | A class that implements `IKnowledgeFunction`; pass `TCK-FUNCTION`. A template can name it as `id@version` |
| Teach an extraction a new document type | No plugin: an extraction template, and a skill |
