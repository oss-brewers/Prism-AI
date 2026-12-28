# Extending Prism-RAG: the plugin model

**Level:** Beginner → Advanced · **Status:** Available now — contract version 2.2, the loader, the registry, the SDK and template, the conformance kits, and first-party providers for every port (see [Port reference](port-reference.md))

## In short

Everything Prism-RAG needs from the outside world (a search store, file storage, a queue, a secret store, a document parser, a connector to a source) is reached through a **port**: a .NET interface. A **plugin** is an assembly that implements one or more ports. You choose which plugins a deployment loads, and which one serves each kind of infrastructure, in configuration alone; application code never names a plugin. Each port that varies between providers has a **conformance kit**, a shared test suite that every implementation must pass.

Two things are *not* plugins of Prism-RAG:

- **Models.** Every chat, embedding and rerank model comes from Prism Gateway. A model provider is written for the gateway, not for Prism-RAG ([Models through Prism Gateway](../guide/models-through-prism-gateway.md); [Prism Gateway: writing a provider](../../../../Prism-Gateway/docs/guides/writing-a-provider.md)). The one exception in this repository is `rerank.http`, a rerank provider that Prism-RAG hands to the gateway (port `GatewayProvider`).
- **What a host supplies.** Who the caller is, how permissions are decided, where audit records go, an agentic retriever and a runner for skill scripts are **host interfaces**, filled through `PrismRagBuilder` when Prism-RAG is embedded. See [Host interfaces](host-interfaces.md).

## Contents of this section

| Page | What it covers | Level |
|---|---|---|
| This page | The model: ports, plugins, how a host finds, checks and loads them | Beginner → Advanced |
| [Port reference](port-reference.md) | Every port: id, interface, members, capabilities, kit, first-party providers | Intermediate → Advanced |
| [Writing a plugin](writing-a-plugin.md) | A full tutorial, from `dotnet new prismrag-plugin` to a plugin a host loads | Intermediate |
| [Configuration and loading](configuration-and-loading.md) | Every setting under `Prism:Rag:Plugins`, the dynamic folder, the allow-list, start-up errors, `GET /rag/v1/admin/plugins` | Intermediate → Advanced |
| [Conformance kits](conformance-kits.md) | What each kit proves, how to run it, capability skipping, the test toolkit | Intermediate → Advanced |
| [Host interfaces](host-interfaces.md) | What a host gives Prism-RAG in place of the defaults: authoriser, principal directory, audit sink, agentic retriever, skill script runner | Advanced |

## The idea, from the beginning

Think of Prism-RAG as a building with standard sockets in the wall. The building (the nine modules: Knowledge, Connectors, Templates, Ingestion, Compilation, Retrieval, Memory, Access, Platform) is wired to the sockets and knows nothing about what is plugged in. A socket is a **port**. An appliance is a **plugin**. Swapping the PostgreSQL search store for Qdrant is unplugging one appliance and plugging in another: the wiring does not change.

Three words recur on every page of this section:

| Word | Meaning | Where it lives |
|---|---|---|
| **Port** | An interface the modules depend on, with the records its members take and return | `PrismRag.Abstractions` ([source](../../src/BuildingBlocks/PrismRag.Abstractions)) |
| **Plugin** | An assembly with one entry point (`IPrismRagPlugin`) that states what it is in a **manifest** and registers its implementations | First-party plugins under [`src/Plugins/`](../../src/Plugins); yours anywhere |
| **Provider key** | The short name an implementation of an infrastructure port is registered under, for example `postgres` or `filesystem` | Chosen by the plugin; selected in configuration |

### Two kinds of port

| Kind | How many are active | How one is chosen | Ports |
|---|---|---|---|
| **Infrastructure port** | Exactly one provider serves the deployment | `Prism:Rag:Plugins:<Port>:Provider` names its provider key | `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore`, `UsageSink`, `Cache` |
| **Catalogue port** | Many implementations are active together; the modules list them, and a template or request names one by its identifier | Enabling the plugin is enough | `DocumentParser`, `LayoutAnalyzer`, `Chunker`, `Enricher`, `KnowledgeCompiler`, `KnowledgeFunction`, `RetrievalStrategy`, `Connector`, `WebSearch`, `TextAnalyzer`, `RetrievalStep`, `FusionStrategy`, `ContentScanner`, `GatewayProvider` |

These are the values of `PortId` in contract version 2.2 ([`PortId.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Plugins/PortId.cs)). `PortId.Infrastructure` lists the infrastructure ports and `PortId.IsInfrastructure` tells the two kinds apart.

Six infrastructure ports are **required**: a host does not start without a provider for `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases` and `SecretStore` (`PortSelectionOptions.RequiredPorts`). `UsageSink` and `Cache` are optional; without a cache provider (or with `memory`), each host keeps its caches in its own memory.

### Ports that left

Contract version 2.0 removed the ports of the parts that left Prism-RAG. A plugin that declares one is refused at start-up, and the message says where the port went (`PortId.Removed`):

| Removed port | Where it went |
|---|---|
| `ModelProvider` | Prism Gateway's model providers (register an `IModelProvider` under `GatewayProvider`) |
| `Sandbox` | Prism-Agents' sandbox providers |
| `WorkflowHost` | Runs are hosted by Prism-Agents and Prism Workflow; ingestion runs on Prism-RAG's own stage runner |
| `Channel`, `WorkflowNode` | Prism AI Studio |
| `AgentTool` | Prism AI Studio and Prism-Agents |
| `ContextProvider`, `ProtocolAdapter` | Prism-Agents |

### What a plugin looks like

The smallest useful plugin is two classes: an entry point and an implementation. The entry point derives from `PrismRagPluginBase` in the SDK, which builds the manifest for you:

```csharp
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(AcmeBlobPlugin))]

public sealed class AcmeBlobPlugin() : PrismRagPluginBase("storage.acme", "Acme blob store", PortId.BlobStore)
{
    public override void Register(IPluginBuilder builder) => builder.AddBlobStore<AcmeBlobStore>("acme");
}
```

The assembly attribute lets the host find the entry point without scanning every type. `Register` adds `AcmeBlobStore` (your `IBlobStore`) under the provider key `acme`. An operator then enables the plugin and selects the key:

```json
{
  "Prism": {
    "Rag": {
      "Plugins": {
        "Load": { "Enabled": [ "storage.acme" ] },
        "BlobStore": { "Provider": "acme" }
      }
    }
  }
}
```

As environment variables: `Prism__Rag__Plugins__Load__Enabled__0=storage.acme` and `Prism__Rag__Plugins__BlobStore__Provider=acme`. [Writing a plugin](writing-a-plugin.md) builds this out into a complete, tested plugin.

## How a host finds, checks and loads plugins

Every host (`PrismRag.Api`, `PrismRag.Worker`, and a host that embeds Prism-RAG through `AddPrismRag`) calls `AddPrismRagHost`, which calls `AddPrismRagPlugins(configuration, environment, catalog)` ([`PluginServiceCollectionExtensions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginServiceCollectionExtensions.cs)). The sequence is implemented in `PluginHost.Load` ([`PluginHost.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginHost.cs)):

1. **Discover.** Compiled-in plugins come from `PluginCatalog.FromHost`: the build writes the name of every plugin assembly listed in [`build/Plugins.props`](../../build/Plugins.props) into the host's metadata (`AssemblyMetadata("PrismRag.Plugin", "<assembly name>")`), and the catalogue loads those assemblies and reads their `[assembly: PrismRagPlugin(...)]` attributes. No folder is scanned, which also works in a single-file deployment. An embedding host passes its own catalogue to `PrismRagBuilder.UsePlugins`. A plugin that is present but not listed in `Prism:Rag:Plugins:Load:Enabled` is recorded as *disabled*.
2. **Resolve each enabled id.** An id that is not compiled in is loaded from disk only when `Prism:Rag:Plugins:Load:DynamicDirectory` is set; otherwise the host stops and lists the plugins it does have.
3. **Check the ports, the contract version and the required plugins.** A plugin that declares a removed port is refused with where the port went; the contract version must be compatible (below); `PluginManifest.RequiresPlugins` must all be enabled.
4. **Bind the options.** If the manifest names an `OptionsType`, the host creates it, binds it from the plugin's settings, validates its data annotations, and registers the instance as a singleton of that type.
5. **Register, then verify.** The host calls `Register(IPluginBuilder)` and afterwards checks what the plugin did. A registration for a port the manifest does not declare, a declared port with nothing registered, a provider key another plugin already holds, the reserved key `none`, or a host service removed or replaced each stops the host.
6. **Validate at start-up.** `PluginStartupValidator` runs in the host's `StartingAsync`, before the host reports ready. It resolves every selected infrastructure provider once, so a provider that cannot be constructed fails the start rather than the first request, then runs the plugins' health checks. An unhealthy plugin that serves a selected infrastructure port stops the host; any other unhealthy or degraded plugin is logged and recorded.
7. **Record.** `PluginRegistry` keeps the manifests, status, registrations and last health report. `GET /rag/v1/admin/plugins`, `GET /rag/v1/system/info` and `prism-rag admin status` show them; the readiness check `plugins` behind `/health/ready` reads them.

After loading, application code asks for the port, never for a plugin. The selected provider of each required port is also registered as a plain service, so a module takes `IBlobStore` in its constructor. For an optional port, code takes `PortResolver<IUsageSink>` and calls `TryResolve`. Catalogue implementations are listed by the modules and, for the ones a user picks, by the catalogue routes: `GET /rag/v1/catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers`, `/functions` and `/strategies`.

## Capability negotiation

Providers differ: one search store fuses lexical and vector scores itself, another cannot; one blob store signs URLs, another does not. Rather than testing for a product name, every port that varies exposes a `[Flags]` capabilities value, and the modules either use the feature or supply a fallback.

| Port | Capabilities type | Values |
|---|---|---|
| Search index | `SearchCapabilities` | `Lexical`, `Dense`, `Sparse`, `ServerSideFusion`, `RankFeatures`, `Regex`, `FilterPushdown`, `Highlight`, `Facets`, `OrderedScan`, `PartialUpdate`, `ServerSideAnalysis`, `MultiVector` |
| Blob store | `BlobCapabilities` | `SignedUrls`, `RangedReads`, `ServerSideCopy` |
| Job queue | `QueueCapabilities` | `Priorities`, `DelayedDelivery`, `PushSignals`, `Deduplication`, `FairShare`, `UncountedRelease` |
| Connectors | `ConnectorCapabilities` | `IncrementalCursor`, `DeletionDetection`, `Permissions` |

A plugin that is asked for something it did not declare throws `CapabilityNotSupportedException`. The capabilities of the search store also decide which tools of the retrieval toolset are offered: a store without `Lexical` does not serve `search_keyword_chunks`, and the MCP server leaves that tool out of its list ([Tools and the MCP server](../guide/tools-and-mcp.md)). The conformance kits skip a case whose capability the implementation does not declare: see [Conformance kits](conformance-kits.md).

## Stability levels

`PluginManifest.Stability` is a `PluginStability`:

| Value | Meaning |
|---|---|
| `Stable` (default) | Supported and covered by its conformance kit |
| `Preview` | Works, but its options or behaviour may still change. The in-memory test plugin `testing.memory` is `Preview` |
| `Experimental` | For trying things out; no promise at all |

The loader does not enforce a stability policy; the value is recorded in the registry and shown by `GET /rag/v1/admin/plugins`.

## Contract versioning

A plugin is compiled against a version of the contract assembly and states it in `PluginManifest.ContractVersion` (`PrismRagPluginBase` fills in `ContractVersion.Current`, which is `"2.2"`). The rule is in `ContractVersion.IsCompatible(pluginContractVersion, hostContractVersion)`:

> same **major** version and a plugin **minor** version less than or equal to the host's; or, on a 2.x host, any 1.x version.

| Plugin built against | Host implements | Loads? |
|---|---|---|
| 2.0 | 2.2 | Yes: the host has everything 2.0 had |
| 2.2 | 2.0 | No: the plugin may use members the host lacks |
| 1.x | 2.2 | Yes, unless it implements a removed port: the ports that stay are unchanged since 1.x |
| 3.0 | 2.2 | No: different major version |

Version 2.0 removed the ports of the carve-out (C3.6); 2.1 added `KnowledgeFunction` (C4.5) and 2.2 added `RetrievalStrategy` (C5.1). A version must have exactly the form `major.minor`; `ContractVersion.TryParse` refuses anything else. The public surface of the contract assembly is pinned by committed `PublicAPI.*.txt` baselines, so an unintended change fails the build. Additive changes arrive as new interfaces or default interface members, so existing plugins keep compiling; `IJobQueue.ReleaseAsync` is an example.

## Isolation and trust

A plugin loaded into a host process runs with the full trust of that host; .NET has no in-process sandbox. That is why dynamic loading is off by default and every dynamically loaded assembly must be on a SHA-256 allow-list.

| Tier | Runs in | For |
|---|---|---|
| In-process | The host | Pure managed plugins |
| Parser host | A supervised child process pool, `PrismRag.ParserHost` | Parsers and layout analysers with native code, or any parser whose `ParserDescriptor.Isolation` is `IsolationMode.ParserHost`; a crash or hang fails one document |
| Remote service | Another machine | Remote parsers (`parsing.docling`, `parsing.document-intelligence`), web search, models through Prism Gateway |

`PluginManifest.HasNativeDependencies` tells the host a plugin loads native code. Prism-RAG runs no user- or model-written code: a skill's scripts run only through a host's `ISkillScriptRunner` ([Host interfaces](host-interfaces.md)).

## Rules every plugin follows

1. Register only through `IPluginBuilder`; never replace a platform service (the loader checks this).
2. Read only your own settings section (the loader gives you nothing else) and receive secrets as `ISecretStore` references, not raw configuration, in production. The one exception is a plugin the secret store itself stands on, such as the PostgreSQL queue reading the database connection string.
3. Hold no static mutable state; the container manages lifetime.
4. Make all I/O asynchronous and honour the cancellation token.
5. Throw `PortException` subclasses (`TransientPortException`, `ThrottledPortException`, `PermanentPortException`, `CapabilityNotSupportedException`) so the modules can retry, wait or stop uniformly.
6. Emit telemetry through `PluginTelemetry` names (`Prism.Rag.Plugin.<id>`).
7. Ship any tables in the database as ordered SQL scripts (`PluginSchema`); the migrator applies them, and a host never changes the schema.
8. Every record and blob a plugin writes carries the tenant scope it was given; a search or blob call cannot be expressed without one.
9. A supporting function (`KnowledgeFunction`) is deterministic and has no effect: no network, file system, clock, random source or model. `TCK-FUNCTION` checks it.

## Related

- [Port reference](port-reference.md), [Writing a plugin](writing-a-plugin.md), [Configuration and loading](configuration-and-loading.md), [Conformance kits](conformance-kits.md), [Host interfaces](host-interfaces.md)
- [Architecture](../architecture/README.md), [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)
- [Glossary](../reference/glossary.md)
- Specification: [design 03 — Ports and plugins](../../../design/design/03-ports-and-plugins.md); [L01 — Contracts](../../../design/low-level-design/L01-contracts.md)
