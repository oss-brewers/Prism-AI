# Extending Prism-RAG: the plugin model

**Level:** Beginner → Advanced · **Status:** Partly available — the plugin model, loader, registry, SDK, template and six conformance kits work today; most ports have no provider yet (see [Port reference](port-reference.md))

## In short

Everything Prism-RAG needs from the outside world (a search store, file storage, a queue, a model vendor, a document parser and so on) is reached through a **port**: a .NET interface. A **plugin** is an assembly that implements one or more ports. You choose which plugins a deployment loads, and which one serves each kind of infrastructure, in configuration alone; application code never names a plugin. Each port comes with a **conformance kit**, a shared test suite that every implementation must pass.

## Contents of this section

| Page | What it covers | Level |
|---|---|---|
| This page | The model: ports, plugins, how a host finds, checks and loads them | Beginner → Advanced |
| [Port reference](port-reference.md) | Every port: id, interface, members, capabilities, kit, providers, status | Intermediate → Advanced |
| [Writing a plugin](writing-a-plugin.md) | A full tutorial, from `dotnet new prismrag-plugin` to a plugin a host loads | Intermediate |
| [Configuration and loading](configuration-and-loading.md) | Every setting, the dynamic folder, the allow-list, start-up errors, `GET /api/v1/system/info` | Intermediate → Advanced |
| [Conformance kits](conformance-kits.md) | What each kit proves, how to run it, capability skipping, the test toolkit | Intermediate → Advanced |
| [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md) | The Agent Framework–facing extension points, MCP and the workflow host port | Advanced |
| [Protocol adapters](protocol-adapters.md) | Published agents through A2A, AG-UI and a Responses-style endpoint; declarative workflow import and export | Intermediate → Advanced |

## The idea, from the beginning

Think of Prism-RAG as a building with standard sockets in the wall. The building (the modules: identity, datasets, retrieval, agents and so on) is wired to the sockets and knows nothing about what is plugged in. A socket is a **port**. An appliance is a **plugin**. Swapping the PostgreSQL search store for another store is unplugging one appliance and plugging in another: the wiring does not change.

Three words recur on every page of this section:

| Word | Meaning | Where it lives |
|---|---|---|
| **Port** | An interface the platform depends on, with the records its members take and return | `PrismRag.Abstractions` ([source](../../src/BuildingBlocks/PrismRag.Abstractions)), or `PrismRag.Abstractions.Agents` for the ports that mention Agent Framework types ([source](../../src/BuildingBlocks/PrismRag.Abstractions.Agents)) |
| **Plugin** | An assembly with one entry point (`IPrismRagPlugin`) that states what it is in a **manifest** and registers its implementations | First-party plugins under [`src/Plugins/`](../../src/Plugins); yours anywhere |
| **Provider key** | The short name an implementation of an infrastructure port is registered under, for example `postgres` or `filesystem` | Chosen by the plugin; selected in configuration |

### Two kinds of port

| Kind | How many are active | How one is chosen | Ports today |
|---|---|---|---|
| **Infrastructure port** | Exactly one provider serves the deployment | `PrismRag:Plugins:<Port>:Provider` names its provider key | `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore`, `Sandbox`, `UsageSink` |
| **Catalogue port** | Many implementations are active together; the platform lists them and a resource (a dataset, a node, an assistant) refers to one by its descriptor id | Enabling the plugin is enough | `ModelProvider`, `DocumentParser`, `LayoutAnalyzer`, `Chunker`, `Enricher`, `KnowledgeCompiler`, `Connector`, `Channel`, `WebSearch`, `TextAnalyzer`, `RetrievalStep`, `FusionStrategy`, `AgentTool`, `WorkflowNode`, `ContextProvider` |

These are the 23 values of `PortId` in contract version 1.0 ([`PortId.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Plugins/PortId.cs)). `PortId.Infrastructure` lists the eight infrastructure ports and `PortId.IsInfrastructure` tells the two kinds apart. A ninth infrastructure port, `WorkflowHost`, is designed and arrives with WP-3.15 (release R1); a `Cache` port appears in the configuration example of [design 03 §5](../../../design/03-plugin-architecture.md#5-configuration) but has no `PortId` yet.

Six infrastructure ports are **required**: a host does not start without a provider for `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases` and `SecretStore` (`PortSelectionOptions.RequiredPorts`). `Sandbox` and `UsageSink` are optional and accept the value `none`.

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
  "PrismRag": {
    "Plugins": {
      "Load": { "Enabled": [ "storage.acme" ] },
      "BlobStore": { "Provider": "acme" }
    }
  }
}
```

[Writing a plugin](writing-a-plugin.md) builds this out into a complete, tested plugin.

## How a host finds, checks and loads plugins

Both hosts (`PrismRag.Api` and `PrismRag.Worker`) call `AddPrismRagHost`, which calls `AddPrismRagPlugins(configuration, environment, catalog)` ([`PluginServiceCollectionExtensions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginServiceCollectionExtensions.cs)). That runs the loader sequence of [design 03 §8](../../../design/03-plugin-architecture.md#8-discovery-and-loading), implemented in `PluginHost.Load` ([`PluginHost.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginHost.cs)):

```mermaid
flowchart TD
    CFG[(Configuration<br/>PrismRag:Plugins)] --> OPT[Read and validate<br/>PluginLoadOptions]
    HOST[Host assembly metadata<br/>PrismRag.Plugin = assembly name] --> CAT[PluginCatalog.FromHost<br/>compiled-in plugins]
    OPT --> RES{For each id in<br/>Load:Enabled}
    CAT --> RES
    RES -->|compiled in| CAND[Candidate]
    RES -->|not compiled in,<br/>DynamicDirectory set| DYN[DynamicPluginLoader<br/>plugin.json, SHA-256 allow-list,<br/>own AssemblyLoadContext]
    DYN --> CAND
    CAND --> VER[ContractVersion.IsCompatible]
    VER --> REQ[RequiresPlugins all enabled?]
    REQ --> BIND[Bind and validate OptionsType<br/>from the plugin's settings]
    BIND --> REG[plugin.Register builder]
    REG --> CHECK[Check what it registered:<br/>declared ports only, every declared port used,<br/>provider key free, no host service replaced]
    CHECK --> REGISTRY[(PluginRegistry<br/>manifests, status, registrations)]
    REGISTRY --> START[PluginStartupValidator<br/>before the host reports ready:<br/>resolve each selected provider once,<br/>run plugin health checks]
    START -->|any failure| STOP[PluginLoadException:<br/>host stops, message names<br/>the plugin and the setting]
    START -->|all good| READY[Host ready;<br/>/health/ready reflects plugins]
```

Step by step:

1. **Discover.** Compiled-in plugins come from `PluginCatalog.FromHost`: the build writes the name of every plugin assembly listed in [`build/Plugins.props`](../../build/Plugins.props) into the host's metadata (`AssemblyMetadata("PrismRag.Plugin", "<assembly name>")`), and the catalogue loads those assemblies and reads their `[assembly: PrismRagPlugin(...)]` attributes. No folder is scanned, which also works in a single-file deployment. A plugin that is present but not listed in `PrismRag:Plugins:Load:Enabled` is recorded as *disabled*.
2. **Resolve each enabled id.** An id that is not compiled in is loaded from disk only when `PrismRag:Plugins:Load:DynamicDirectory` is set; otherwise the host stops and lists the plugins it does have.
3. **Check the contract version** (below) and **required plugins** (`PluginManifest.RequiresPlugins` must all be enabled).
4. **Bind the options.** If the manifest names an `OptionsType`, the host creates it, binds it from the plugin's settings, validates its data annotations, and registers the instance as a singleton of that type.
5. **Register, then verify.** The host calls `Register(IPluginBuilder)` and afterwards checks what the plugin did. A registration for a port the manifest does not declare, a declared port with nothing registered, a provider key another plugin already holds, the reserved key `none`, or a host service removed or replaced each stops the host.
6. **Validate at start-up.** `PluginStartupValidator` runs in the host's `StartingAsync`, before the host reports ready. It resolves every selected infrastructure provider once, so a provider that cannot be constructed fails the start rather than the first request, then runs the plugins' health checks. An unhealthy plugin that serves a selected infrastructure port stops the host; any other unhealthy or degraded plugin is logged and recorded.
7. **Record.** `PluginRegistry` keeps the manifests, status, registrations and last health report. `GET /api/v1/system/info` and `prismrag admin status` show them; the readiness check `plugins` behind `/health/ready` reads them.

After loading, application code asks for the port, never for a plugin. The selected provider of each required port is also registered as a plain service, so a module takes `IBlobStore` in its constructor. For an optional port, code takes `PortResolver<ICodeSandbox>` (or `PortResolver<IUsageSink>`) and calls `TryResolve`.

## Capability negotiation

Providers differ: one search store fuses lexical and vector scores itself, another cannot; one blob store signs URLs, another does not. Rather than testing for a product name, every port that varies exposes a `[Flags]` capabilities value, and the platform either uses the feature or supplies a fallback.

| Port | Capabilities type | Values in contract 1.0 |
|---|---|---|
| Search index | `SearchCapabilities` | `Lexical`, `Dense`, `Sparse`, `ServerSideFusion`, `RankFeatures`, `Regex`, `FilterPushdown`, `Highlight`, `Facets`, `OrderedScan`, `PartialUpdate`, `ServerSideAnalysis`, `MultiVector` |
| Blob store | `BlobCapabilities` | `SignedUrls`, `RangedReads`, `ServerSideCopy` |
| Job queue | `QueueCapabilities` | `Priorities`, `DelayedDelivery`, `PushSignals`, `Deduplication`, `FairShare`, `UncountedRelease` |
| Models | `ModelCapabilities` | `Chat`, `Streaming`, `Tools`, `StructuredOutput`, `Vision`, `Reasoning`, `Embedding`, `Rerank`, `SpeechToText`, `TextToSpeech`, `DocumentOcr` |
| Connectors | `ConnectorCapabilities` | `IncrementalCursor`, `DeletionDetection`, `Permissions` |
| Sandbox | `SandboxCapabilities` | `FileInput`, `FileOutput`, `NetworkAccess`, `PackageInstall` |

A plugin that is asked for something it did not declare throws `CapabilityNotSupportedException`. The search fallbacks (for example, running lexical and dense legs separately and fusing them in the platform when the store lacks `ServerSideFusion`) are defined in [design 03 §6](../../../design/03-plugin-architecture.md#6-capability-negotiation). Today they exist as reference computations in the conformance kit (`SearchKit`); the platform's own fallbacks arrive with the retrieval work packages (WP-4.2, WP-4.3). The conformance kits skip a case whose capability the implementation does not declare: see [Conformance kits](conformance-kits.md).

## Stability levels

`PluginManifest.Stability` is a `PluginStability`:

| Value | Meaning |
|---|---|
| `Stable` (default) | Supported and covered by its conformance kit |
| `Preview` | Works, but its options or behaviour may still change. The in-memory test plugin `testing.memory` is `Preview` |
| `Experimental` | For trying things out; no promise at all |

The contract says a host *can* refuse anything but stable plugins in production. The loader does not enforce a stability policy yet; the value is recorded in the registry.

## Contract versioning

A plugin is compiled against a version of the contract assembly and states it in `PluginManifest.ContractVersion` (`PrismRagPluginBase` fills in `ContractVersion.Current`, which is `"1.0"`). The rule is in `ContractVersion.IsCompatible(pluginContractVersion, hostContractVersion)`:

> same **major** version, and a plugin **minor** version less than or equal to the host's.

| Plugin built against | Host implements | Loads? |
|---|---|---|
| 1.0 | 1.0 | Yes |
| 1.0 | 1.3 | Yes: the host has everything 1.0 had |
| 1.3 | 1.0 | No: the plugin may use members the host lacks |
| 2.0 | 1.3 | No: different major version |

A version must have exactly the form `major.minor`; `ContractVersion.TryParse` refuses anything else. The public surface of both contract assemblies is pinned by committed `PublicAPI.*.txt` baselines (2,939 entries for `PrismRag.Abstractions` and 149 for `PrismRag.Abstractions.Agents` at 1.0), so an unintended change fails the build. Additive changes arrive as new interfaces or default interface members, so existing plugins keep compiling; `IJobQueue.ReleaseAsync` is an example, added in WP-1.4 as a default method. See [design 03 §12](../../../design/03-plugin-architecture.md#12-contract-versioning).

## Isolation and trust

A plugin loaded into a host process runs with the full trust of that host; .NET has no in-process sandbox. That is why dynamic loading is off by default and every dynamically loaded assembly must be on a SHA-256 allow-list. The design places code at one of four tiers ([design 03 §9](../../../design/03-plugin-architecture.md#9-isolation-tiers)):

| Tier | Runs in | For | Status |
|---|---|---|---|
| In-process | The host | Pure managed plugins | Available now |
| Parser host | A supervised child process pool, `PrismRag.ParserHost` | Parsers and layout analysers with native code, or any parser whose `ParserDescriptor.Isolation` is `IsolationMode.ParserHost`; a crash or hang fails one document | Designed — arrives with WP-5.1 (release R2) |
| Sandbox | A container or remote executor behind `ICodeSandbox` | User- and model-written code | Designed — arrives with WP-6.10 (release R3) |
| Remote service | Another machine | MCP servers, model endpoints, remote parsers | Arrives with the features that use it (models WP-2.5, MCP WP-6.9) |

`PluginManifest.HasNativeDependencies` tells the host a plugin loads native code. Anything you do not trust belongs out of process: an MCP server for tools, an OpenAI-compatible endpoint for models.

## Rules every plugin follows

From [design 03 §4](../../../design/03-plugin-architecture.md#4-plugin-entry-point-and-manifest):

1. Register only through `IPluginBuilder`; never replace a platform service (the loader checks this).
2. Read only your own settings section (the loader gives you nothing else) and receive secrets as `ISecretStore` references, not raw configuration, in production. The one exception is a plugin the secret store itself stands on, such as the PostgreSQL queue reading the database connection string.
3. Hold no static mutable state; the container manages lifetime.
4. Make all I/O asynchronous and honour the cancellation token.
5. Throw `PortException` subclasses (`TransientPortException`, `ThrottledPortException`, `PermanentPortException`, `CapabilityNotSupportedException`) so the platform can retry, wait or stop uniformly.
6. Emit telemetry through `PluginTelemetry` names (`PrismRag.Plugin.<id>`).
7. Ship any tables in the platform's database as ordered SQL scripts (`PluginSchema`); the migrator applies them, and a host never changes the schema.

## What exists today

| Piece | Status |
|---|---|
| Contracts (`PrismRag.Abstractions` 219 public types, `PrismRag.Abstractions.Agents` 14), contract version 1.0 | Available now (WP-0.4) |
| Loader, catalogue, dynamic loader, registry, port resolver, start-up validator | Available now (WP-0.5) |
| SDK (`PrismRagPluginBase`, `PluginTelemetry`, `PluginSchema`) and the `prismrag-plugin` template, 11 kinds | Available now, used from a source tree (see [Writing a plugin](writing-a-plugin.md)) |
| Conformance kits `TCK-BLOB`, `TCK-QUEUE`, `TCK-LEASE`, `TCK-BUS`, `TCK-SECRET`, `TCK-SEARCH`; test toolkit `PrismRag.Testing` | Available now (WP-0.7), packed by `./build.ps1 pack` |
| Plugins `queue.postgres`, `storage.filesystem`, `secrets.dataprotection` | Available now in code (WP-1.4, WP-1.5, WP-1.6) |
| In-memory plugin `testing.memory` | Available now, for tests and development only |
| Every other provider in the provider matrix | Designed; see [Port reference](port-reference.md) for the work package of each |
| `GET /api/v1/admin/plugins` and the console's **Plugins** page | Available now (WP-9.2): every plugin with its providers, health and the validation errors of its settings. `prismrag admin plugins list` gives the same (WP-9.4, awaiting review) |

Check [`implementation/STATUS.md`](../../../implementation/STATUS.md) for the current state of every work package.

## Related

- [Port reference](port-reference.md), [Writing a plugin](writing-a-plugin.md), [Configuration and loading](configuration-and-loading.md), [Conformance kits](conformance-kits.md), [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md)
- [Architecture: system overview](../architecture/system-overview.md) and [decision digest](../architecture/decisions.md)
- [Glossary](../reference/glossary.md), [Current status](../current-status.md)
- Specification: [design 03 — Plugin architecture](../../../design/03-plugin-architecture.md); [implementation phase 0, WP-0.4, WP-0.5, WP-0.7](../../../implementation/01-phase-0-foundations.md)
