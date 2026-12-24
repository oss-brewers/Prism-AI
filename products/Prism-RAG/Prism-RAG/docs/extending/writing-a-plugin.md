# Writing a plugin

**Level:** Intermediate · **Status:** Available now — the SDK, the `prismrag-plugin` template and the blob, queue, lease, bus, secret and search kits work today. The template is used from a Prism-RAG source tree: its package mode needs packages that are not published yet

## In short

You create a plugin project from the `prismrag-plugin` template, implement one port, run the port's conformance kit until it passes, and then either compile the plugin into the hosts or drop it into the dynamic plugin folder. This page walks through all of it with a complete worked example: **a blob store that keeps files in a folder**, under the provider key `acme`. Every code sample on this page was built against the current contracts and passes `TCK-BLOB`.

## Before you start

You need:

- the .NET 10 SDK (the repository pins `10.0.400` in [`global.json`](../../global.json));
- a clone of the Prism-RAG repository, because the template references the SDK and the conformance kits from source (see [why](#why-the-template-needs-a-source-tree));
- a read of [the plugin model](README.md), so that *port*, *provider key* and *manifest* mean something.

Pick a port from the [Port reference](port-reference.md). The template has eleven kinds:

| `--kind` | Port | Interface | Kit derived by the generated tests |
|---|---|---|---|
| `search-index` | `SearchIndex` | `ISearchIndexProvider` | `TCK-SEARCH` |
| `blob` (default) | `BlobStore` | `IBlobStore` | `TCK-BLOB` |
| `queue` | `JobQueue` | `IJobQueue` | `TCK-QUEUE` |
| `sandbox` | `Sandbox` | `ICodeSandbox` | — (`TCK-SANDBOX` arrives with WP-6.10) |
| `model` | `ModelProvider` | `IModelProviderPlugin` | — (`TCK-MODEL-*` arrive with WP-2.5) |
| `parser` | `DocumentParser` | `IDocumentParser` | — (`TCK-PARSER` arrives with WP-3.7) |
| `chunker` | `Chunker` | `IChunker` | — (`TCK-CHUNKER` arrives with WP-3.7) |
| `connector` | `Connector` | `IDataSourceConnector` (with `IOAuthConnector` for OAuth sign-in); it calls its source through `ConnectorHttp` in `PrismRag.Infrastructure`, whose guarded client maps the source's answers to the port's failures | `TCK-CONNECTOR` |
| `channel` | `Channel` | `IChatChannel` (a long-lived one returns an `IChannelConnection` from `ConnectAsync`) | `TCK-CHANNEL` |
| `tool` | `AgentTool` | `IAgentToolProvider` | `TCK-TOOL`: the fixture names the calls that must succeed (the sample tool's `echo`) and, optionally, those that must be refused, the credentials, the client and the settings of a tool that calls out |
| `node` | `WorkflowNode` | `IWorkflowNodeFactory` | — (`TCK-NODE` arrives with WP-3.11) |

For a kind without a kit yet, the generated test project holds only a manifest test. Note that the platform features that would *use* most of these ports do not exist yet either (see [Current status](../current-status.md)): you can build and unit-test such a plugin today, but nothing will call it until its module arrives.

## Step 1 — Install the template

The template lives in the repository at [`src/BuildingBlocks/PrismRag.Plugins.Sdk/templates/prismrag-plugin`](../../src/BuildingBlocks/PrismRag.Plugins.Sdk/templates/prismrag-plugin). Install it from that folder (here the clone is at `C:\src\Prism-RAG\Prism-RAG`; use your own path, and on Linux or macOS forward slashes):

```powershell
dotnet new install C:\src\Prism-RAG\Prism-RAG\src\BuildingBlocks\PrismRag.Plugins.Sdk\templates\prismrag-plugin
```

This adds the template, short name `prismrag-plugin`, to your user's template list. `dotnet new uninstall <same path>` removes it. To keep it out of your own list (the repository's `TemplateTests` do this), add `--debug:custom-hive <folder>` to both the install and every `dotnet new prismrag-plugin` command.

`dotnet new prismrag-plugin --help` lists the options:

| Option | Short | Default | Meaning |
|---|---|---|---|
| `--kind` | `-k` | `blob` | The port, one of the eleven kinds above |
| `--key` | `-ke` | `custom` | The provider key; used by the infrastructure kinds (`search-index`, `blob`, `queue`, `sandbox`) |
| `--sdk-source` | `-ss` | empty | The folder that holds `PrismRag.slnx`. When given, the projects reference `PrismRag.Plugins.Sdk` and `PrismRag.Conformance` by project; otherwise by package (version `0.1.0`) |
| `--name` | `-n` | the output folder's name | The project name; the **plugin id is the name in lower case** |
| `--output` | `-o` | | Where to create it |

## Step 2 — Create the plugin

```powershell
dotnet new prismrag-plugin --kind blob --name Acme.PrismRag.Storage --key acme `
  --output Acme.PrismRag.Storage --sdk-source C:/src/Prism-RAG/Prism-RAG
```

You get:

```text
Acme.PrismRag.Storage/
├── README.md
├── Acme.PrismRag.Storage/
│   ├── Acme.PrismRag.Storage.csproj   net10.0, warnings as errors, references the SDK
│   ├── PluginEntry.cs                 the entry point and manifest; PluginId = "acme.prismrag.storage", ProviderKey = "acme"
│   └── Implementation.cs              IBlobStore with every member throwing NotImplementedException
└── Acme.PrismRag.Storage.Tests/
    ├── Acme.PrismRag.Storage.Tests.csproj   xunit.v3.mtp-v2, AwesomeAssertions, references PrismRag.Conformance
    └── PluginTests.cs                 a manifest test and a class deriving BlobStoreConformanceTests
```

The plugin id comes from `--name`: `Acme.PrismRag.Storage` becomes `acme.prismrag.storage`. A plugin id must be lower-case words of letters and digits, hyphenated at will, with at least one dot between them (`PluginManifest.IsValidId`), so choose a name that lowers to a valid id.

Check that it builds before changing anything:

```powershell
cd Acme.PrismRag.Storage
dotnet new sln --name Acme --format sln
dotnet sln Acme.sln add --in-root Acme.PrismRag.Storage/Acme.PrismRag.Storage.csproj Acme.PrismRag.Storage.Tests/Acme.PrismRag.Storage.Tests.csproj
dotnet build Acme.sln
```

### Why the template needs a source tree

Without `--sdk-source`, the generated projects reference the packages `PrismAI.RAG.Plugins.Sdk` and `PrismAI.RAG.Conformance` at version `0.1.0`. The release workflow publishes them to nuget.org for a release tag (WP-9.4); before the first release, `./build.ps1 pack` produces them, with `PrismRag.Testing` and the contract packages, into `artifacts/packages`, which `dotnet nuget add source` makes a local feed. Otherwise, use `--sdk-source`.

## Step 3 — The entry point and manifest

Rename `PluginEntry.cs` to `AcmeStoragePlugin.cs` and replace its content. The entry point derives from `PrismRagPluginBase`, which builds the `PluginManifest` from the constructor arguments, the assembly version and `ContractVersion.Current`; you override properties to say more.

```csharp
using Acme.PrismRag.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(AcmeStoragePlugin))]

namespace Acme.PrismRag.Storage;

/// <summary>The entry point: a blob store on a folder, under the provider key <c>acme</c>.</summary>
public sealed class AcmeStoragePlugin() : PrismRagPluginBase(PluginId, "Acme folder blob store", PortId.BlobStore)
{
    /// <summary>The id, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "acme.prismrag.storage";

    /// <summary>The provider key, as it is set in <c>PrismRag:Plugins:BlobStore:Provider</c>.</summary>
    public const string ProviderKey = "acme";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override PluginStability Stability => PluginStability.Preview;

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(AcmeBlobOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(new AcmeTelemetry(Manifest));
        builder
            .AddBlobStore<AcmeBlobStore>(ProviderKey)
            .AddHealthCheck<AcmeBlobHealthCheck>(AcmeBlobHealthCheck.Name);
    }
}
```

What each part does:

| Part | Effect |
|---|---|
| `[assembly: PrismRagPlugin(typeof(AcmeStoragePlugin))]` | How the loader finds the entry point; it needs a public parameterless constructor |
| `PrismRagPluginBase(id, displayName, params PortId[] implements)` | The manifest's `Id`, `DisplayName` and `Implements`. Declare exactly the ports you register: the loader stops the host for an undeclared registration *and* for a declared port with nothing registered |
| `Version` (overridable) | By default the assembly version, as major.minor.build |
| `Stability` | `Stable` by default; `Preview` or `Experimental` otherwise |
| `License` | SPDX identifier of the plugin and its mandatory dependencies |
| `RequiresPlugins` | Ids that must also be enabled; the host stops otherwise and names the setting to add them to |
| `HasNativeDependencies` | `true` if you load native code |
| `OptionsType` | The settings type the host binds and validates (step 4) |
| `Register(IPluginBuilder)` | Called once at start-up. Use `builder.Services` for your own helpers, and the builder's `Add…` methods for port implementations |

`builder.Configuration` is your own settings section and `builder.Environment` the host environment, should registration depend on them (`secrets.dataprotection` refuses to register in `Production` without a key-encryption key, for example). Registration is the only point at which you may add services; you may never remove or replace one (the loader compares the service collection before and after `Register`).

## Step 4 — Options binding and validation

```csharp
using System.ComponentModel.DataAnnotations;

namespace Acme.PrismRag.Storage;

/// <summary>
/// The settings, read from <c>PrismRag:Plugins:Catalogue:acme.prismrag.storage</c> overlaid by
/// <c>PrismRag:Plugins:BlobStore:Options</c>.
/// </summary>
public sealed class AcmeBlobOptions
{
    /// <summary>The folder the blobs are kept in. Created when it does not exist.</summary>
    [Required]
    public string Root { get; set; } = string.Empty;

    /// <summary>The buffer size used when streaming content to and from disk.</summary>
    [Range(4096, 4 * 1024 * 1024)]
    public int BufferSize { get; set; } = 81920;
}
```

How the host treats it (`PluginHost.BindOptions`):

1. It builds your settings: `PrismRag:Plugins:Catalogue:<plugin id>`, then overlays `PrismRag:Plugins:<Port>:Options` for every infrastructure port you implement (a later source wins). You see nothing else.
2. It creates `AcmeBlobOptions` with its parameterless constructor and binds the settings onto it.
3. It validates the data annotations of its properties (`Validator.TryValidateObject` with all properties; nested objects are not validated recursively).
4. It registers **the instance itself** as a singleton of type `AcmeBlobOptions`, so you inject `AcmeBlobOptions`, not `IOptions<AcmeBlobOptions>`.

A failure stops the host and names the full key. These are the real messages for the example:

```text
The settings of the plugin 'acme.prismrag.storage' are not valid. PrismRag:Plugins:BlobStore:Options:Root: The Root field is required.
The settings of the plugin 'acme.prismrag.storage' are not valid. PrismRag:Plugins:BlobStore:Options:BufferSize: The field BufferSize must be between 4096 and 4194304.
```

Never put a production secret in options. Take a `SecretRef` and reveal it through `ISecretStore` (rule 2 of [the plugin model](README.md#rules-every-plugin-follows)); only a plugin that the secret store itself depends on, such as a database connection string for the store's own tables, reads one from settings.

## Step 5 — Telemetry

The host subscribes to every activity source and meter whose name starts with `PrismRag.` (`ServiceDefaults`), and `PluginTelemetry` names yours `PrismRag.Plugin.<plugin id>`. Keep the source and meter in a class of your own that the container owns, rather than in static fields (rule 3):

```csharp
using System.Diagnostics;
using System.Diagnostics.Metrics;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;

namespace Acme.PrismRag.Storage;

/// <summary>The activity source and meter of the plugin, both named <c>PrismRag.Plugin.acme.prismrag.storage</c>.</summary>
public sealed class AcmeTelemetry : IDisposable
{
    /// <summary>Creates the telemetry of the plugin.</summary>
    public AcmeTelemetry(PluginManifest manifest)
    {
        Source = PluginTelemetry.CreateActivitySource(manifest);
        Meter = PluginTelemetry.CreateMeter(manifest);
        BytesWritten = Meter.CreateCounter<long>("acme.blob.bytes_written", "By");
    }

    /// <summary>The activity source.</summary>
    public ActivitySource Source { get; }

    /// <summary>The meter.</summary>
    public Meter Meter { get; }

    /// <summary>Bytes written to the store.</summary>
    public Counter<long> BytesWritten { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        Source.Dispose();
        Meter.Dispose();
    }
}
```

`PluginTelemetry` also has `Prefix` (`"PrismRag.Plugin."`), `Wildcard` (`"PrismRag.Plugin.*"`) and `SourceName(pluginId)`.

## Step 6 — The implementation

Rename `Implementation.cs` to `AcmeBlobStore.cs`. The store keeps each blob as two files named after the SHA-256 of its key (so that any key, including `?`, `#` and non-ASCII characters, is a valid file name): the content (`.blob`) and a small JSON file with the key, media type and length.

```csharp
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;

namespace Acme.PrismRag.Storage;

/// <summary>
/// A blob store on a folder. Each blob is two files named after the SHA-256 of its key: the content
/// (<c>.blob</c>) and what is known about it (<c>.json</c>), which also holds the key for listing.
/// </summary>
public sealed class AcmeBlobStore(AcmeBlobOptions settings, AcmeTelemetry telemetry) : IBlobStore
{
    private readonly string _root = Directory.CreateDirectory(settings.Root).FullName;

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.None;

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var put = options ?? new BlobPutOptions();
        using var activity = telemetry.Source.StartActivity("acme.blob.put");
        var (contentPath, metadataPath) = PathsOf(key);

        if (!put.Overwrite && File.Exists(metadataPath))
        {
            throw new PermanentPortException($"A blob with the key '{key}' already exists.");
        }

        var temporary = $"{contentPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            long length;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, settings.BufferSize, useAsync: true))
            {
                await content.CopyToAsync(file, settings.BufferSize, cancellationToken).ConfigureAwait(false);
                length = file.Length;
            }

            File.Move(temporary, contentPath, overwrite: true);
            var metadata = new AcmeBlobMetadata(key.Value, put.ContentType, length);
            await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(metadata), cancellationToken).ConfigureAwait(false);
            telemetry.BytesWritten.Add(length);
            return new BlobInfo(key, length, File.GetLastWriteTimeUtc(contentPath), put.ContentType);
        }
        catch (IOException exception)
        {
            throw new TransientPortException($"The blob '{key}' could not be written: {exception.Message}", exception);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <inheritdoc />
    public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        if (range is not null)
        {
            throw new CapabilityNotSupportedException(AcmeStoragePlugin.PluginId, nameof(BlobCapabilities.RangedReads));
        }

        var (contentPath, metadataPath) = PathsOf(key);
        if (!File.Exists(metadataPath))
        {
            throw new PermanentPortException($"There is no blob with the key '{key}'.");
        }

        Stream stream = new FileStream(contentPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, settings.BufferSize, useAsync: true);
        return Task.FromResult(stream);
    }

    /// <inheritdoc />
    public async Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        var (contentPath, metadataPath) = PathsOf(key);
        return File.Exists(metadataPath)
            ? ToInfo(await ReadMetadataAsync(metadataPath, cancellationToken).ConfigureAwait(false), contentPath)
            : null;
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken)
    {
        var (contentPath, metadataPath) = PathsOf(key);
        var existed = File.Exists(metadataPath);
        File.Delete(metadataPath);
        File.Delete(contentPath);
        return Task.FromResult(existed);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var metadataPath in Directory.EnumerateFiles(_root, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = await ReadMetadataAsync(metadataPath, cancellationToken).ConfigureAwait(false);
            if (prefix.Contains(BlobKey.Parse(metadata.Key)))
            {
                yield return ToInfo(metadata, Path.ChangeExtension(metadataPath, ".blob"));
            }
        }
    }

    /// <inheritdoc />
    public async Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        var info = await HeadAsync(source, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentPortException($"There is no blob with the key '{source}'.");
        await using var content = await OpenReadAsync(source, null, cancellationToken).ConfigureAwait(false);
        await PutAsync(destination, content, new BlobPutOptions { ContentType = info.ContentType }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);

    private (string Content, string Metadata) PathsOf(BlobKey key)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key.Value)));
        return (Path.Combine(_root, name + ".blob"), Path.Combine(_root, name + ".json"));
    }

    private static async Task<AcmeBlobMetadata> ReadMetadataAsync(string path, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<AcmeBlobMetadata>(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false))
        ?? throw new PermanentPortException($"The metadata file '{path}' is empty.");

    private static BlobInfo ToInfo(AcmeBlobMetadata metadata, string contentPath) =>
        new(BlobKey.Parse(metadata.Key), metadata.Length, File.GetLastWriteTimeUtc(contentPath), metadata.ContentType);
}

/// <summary>What the store keeps beside a blob.</summary>
internal sealed record AcmeBlobMetadata(string Key, string? ContentType, long Length);
```

Points worth copying into any plugin:

- **Errors are port exceptions.** A missing blob and a refused overwrite are `PermanentPortException`s (the kit checks both); an I/O failure that may pass is a `TransientPortException`; a request for an undeclared capability is `CapabilityNotSupportedException`.
- **Capabilities are honest.** The store declares `BlobCapabilities.None`, so it refuses ranges and returns null from `CreateReadUrlAsync`; the kit skips the ranged-read case and checks that the URL is null.
- **Streams stay streams.** Content is copied through a buffer, never read into memory; the kit's large-object case puts 256 MiB through and fails if the managed heap grows by 64 MiB or more.
- **Cancellation is honoured** on every await.

The example is deliberately simple. Its weakness is that content and metadata are two files, so a crash between the two writes can leave them out of step; the first-party `storage.filesystem` keeps the key, media type, length, hash and metadata in a trailer of the blob's one file for exactly that reason ([`FileSystemBlobStore.cs`](../../src/Plugins/Storage/PrismRag.Plugins.Storage.FileSystem/FileSystemBlobStore.cs)). Listing is also a scan of every metadata file. Read the first-party plugin before writing a store for production.

## Step 7 — A health check

```csharp
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Acme.PrismRag.Storage;

/// <summary>Healthy when the store's folder can be written to.</summary>
public sealed class AcmeBlobHealthCheck(AcmeBlobOptions settings) : IHealthCheck
{
    /// <summary>The name the host reports the check under.</summary>
    public const string Name = "acme.blob.folder";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var probe = Path.Combine(Directory.CreateDirectory(settings.Root).FullName, $".health-{Guid.NewGuid():N}");
            await File.WriteAllTextAsync(probe, "ok", cancellationToken).ConfigureAwait(false);
            File.Delete(probe);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return HealthCheckResult.Unhealthy($"The folder '{settings.Root}' cannot be written to.", exception);
        }
    }
}
```

`AddHealthCheck<T>(name)` registers the type as a singleton and records it in the registry. `PluginStartupValidator` runs every plugin health check **once, during start-up**, before the host reports ready:

| Result | Plugin serves a selected infrastructure port | Any other plugin |
|---|---|---|
| Healthy | — | — |
| Degraded | Logged; readiness reports *degraded* | Logged; readiness reports *degraded* |
| Unhealthy (or the check throws) | **The host does not start** | Logged; readiness reports *degraded* |

The readiness check `plugins` behind `/health/ready` reports the last recorded result. Nothing re-runs plugin health checks after start-up yet.

## Step 8 — Test with the conformance kit

Replace `PluginTests.cs` in the test project:

```csharp
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;

namespace Acme.PrismRag.Storage.Tests;

public sealed class PluginEntryTests
{
    [Fact]
    public void Manifest__is_valid_and_names_the_plugin()
    {
        var manifest = new AcmeStoragePlugin().Manifest;

        manifest.Validate().IsValid.Should().BeTrue();
        manifest.Id.Should().Be(AcmeStoragePlugin.PluginId);
        manifest.ContractVersion.Should().Be(ContractVersion.Current);
        manifest.Implements.Should().Equal(PortId.BlobStore);
        manifest.OptionsType.Should().Be<AcmeBlobOptions>();
    }
}

/// <summary>Creates the store the kit runs against, on a temporary folder of its own.</summary>
public sealed class AcmeBlobFixture : BlobStoreFixture
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"acme-blobs-{Guid.NewGuid():N}");
    private readonly AcmeTelemetry _telemetry = new(new AcmeStoragePlugin().Manifest);

    public AcmeBlobFixture() => Store = new AcmeBlobStore(new AcmeBlobOptions { Root = _root }, _telemetry);

    public override IBlobStore Store { get; }

    public override async ValueTask DisposeAsync()
    {
        _telemetry.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Left to the temporary folder.
        }

        await base.DisposeAsync();
    }
}

/// <summary>TCK-BLOB for this plugin: done when every case passes or is skipped for a capability it does not declare.</summary>
public sealed class AcmeBlobConformance(AcmeBlobFixture fixture)
    : BlobStoreConformanceTests<AcmeBlobFixture>(fixture), IClassFixture<AcmeBlobFixture>;
```

The fixture creates the implementation once per test class; override `InitializeAsync` to start a container or service, `ElapseAsync` if your store reads a fake clock, and `LargeObjectBytes` or `HoldsContentInMemory` only with a reason.

The test project runs on Microsoft.Testing.Platform. Outside the Prism-RAG tree, `dotnet test` needs a `global.json` beside your solution that selects that runner, or it fails with `MSB1001: Unknown switch. Switch: --project`:

```json
{ "test": { "runner": "Microsoft.Testing.Platform" } }
```

Then:

```powershell
dotnet test --project Acme.PrismRag.Storage.Tests
```

For the example this reports 18 tests: 17 pass (the manifest test and 16 kit cases) and 1 is skipped, `OpenRead__a_range__returns_only_those_bytes`, with *The implementation does not declare the capability RangedReads.* The plugin is finished when every case passes or is skipped for a capability it does not declare. What each kit checks is on [Conformance kits](conformance-kits.md).

> The generated `README.md` of the template shows `dotnet test --project Company.Plugin.Tests` without mentioning the `global.json`; inside the Prism-RAG tree the repository's own `global.json` already selects the runner.

## Step 9 — Put it in a host

There are two ways, and the configuration that enables the plugin is the same for both.

### Compiled in (the default way)

Inside the Prism-RAG source tree, add one item to [`build/Plugins.props`](../../build/Plugins.props), in the group of its release:

```xml
<PrismRagPlugin Include="$(SolutionRoot)src/Plugins/Storage/Acme.PrismRag.Storage/Acme.PrismRag.Storage.csproj" />
```

Both hosts import that file. Every item becomes a project reference, and the build writes the assembly name into the host's metadata (`AssemblyMetadata("PrismRag.Plugin", "Acme.PrismRag.Storage")`), which is how `PluginCatalog.FromHost` finds the plugin without scanning the output folder. A plugin compiled in but not enabled is listed as *disabled* and does nothing. The design also allows a plugin shipped as a NuGet package and referenced from `build/Plugins.props`; today the file turns its items into project references only.

### Loaded from disk (opt-in)

1. Publish the plugin: `dotnet publish Acme.PrismRag.Storage/Acme.PrismRag.Storage.csproj -c Release -o publish`. Keep the `.deps.json`: the loader resolves the plugin's own libraries through it.
2. Create `<DynamicDirectory>/acme.prismrag.storage/` and copy the output there. The folder name must be the plugin id.
3. Add `plugin.json` to that folder: `{"id":"acme.prismrag.storage","assembly":"Acme.PrismRag.Storage.dll"}`. The `assembly` is a file name only, no path.
4. Set `PrismRag:Plugins:Load:DynamicDirectory` (relative paths are taken from the host's content root) and put the SHA-256 of the entry assembly on `PrismRag:Plugins:Load:AllowList`. If you start without it, the host refuses and prints the hash:

```text
The assembly of the plugin 'acme.prismrag.storage' (Acme.PrismRag.Storage.dll) is not on the allow-list, so it was not loaded. Its SHA-256 is 8b1457b1…; add that to 'PrismRag:Plugins:Load:AllowList' only if you trust the plugin.
```

The loader hashes the bytes it then loads, so the file cannot be swapped in between. The plugin gets an `AssemblyLoadContext` of its own; any assembly the host already has (the contracts, `Microsoft.Extensions.*`) is taken from the host so that types are identical on both sides, and the rest is read from the plugin folder into memory. A plugin loaded this way runs with the host's full trust: put only plugins you trust on the allow-list. Details are in [Configuration and loading](configuration-and-loading.md#dynamic-loading).

### Enable and select it

```json
{
  "PrismRag": {
    "Plugins": {
      "Load": { "Enabled": [ "queue.postgres", "secrets.dataprotection", "testing.memory", "acme.prismrag.storage" ] },
      "BlobStore": { "Provider": "acme", "Options": { "Root": "/var/lib/prismrag/blobs" } }
    }
  }
}
```

Or with environment variables, as the application model does for the first-party plugins: `PrismRag__Plugins__BlobStore__Provider=acme` and `PrismRag__Plugins__BlobStore__Options__Root=/var/lib/prismrag/blobs`. Keep the other required ports selected (the Development settings in [`src/Hosts/PrismRag.Api/appsettings.Development.json`](../../src/Hosts/PrismRag.Api/appsettings.Development.json) show a full set).

Check the result: `GET /api/v1/system/info` lists every plugin with its status, ports and health, and `prismrag admin status` prints the same.

## A plugin with its own tables

If a plugin keeps tables in the platform's database, it describes them as a `PluginSchema` (from the SDK): a component name such as `queue_postgres` and ordered `PluginSchemaScript(Id, Sql)` steps. A released script is never changed; a change is a new script. The migrator applies them in order with a history table `__migrations_<component>`; hosts never change the schema. Today the migrator applies the schemas of first-party plugins it lists itself (`MigrationTargets` in [`src/Hosts/PrismRag.Migrator/MigrationRunner.cs`](../../src/Hosts/PrismRag.Migrator/MigrationRunner.cs)), so a third-party plugin's schema is not picked up automatically yet. See [`QueuePostgresSchema.cs`](../../src/Plugins/Messaging/PrismRag.Plugins.Queue.Postgres/QueuePostgresSchema.cs) for an example.

## Troubleshooting load errors

Every load failure is a `PluginLoadException` whose message names the plugin and the setting, and whose `PluginId` and `Setting` properties carry them. The host stops before it reports ready. The messages below are verbatim from the loader.

| You see | Cause | Fix |
|---|---|---|
| `The setting 'PrismRag:Plugins:Load:Enabled' names the plugin 'x', which is not compiled into this host, and dynamic loading is switched off. The plugins compiled in are: …` | Typo in the id, or the plugin is not referenced | Correct the id, add it to `build/Plugins.props`, or set `DynamicDirectory` |
| `The plugin 'x' is not compiled into this host and was not found on disk: there is no plugin.json in '<folder>'.` | Dynamic folder missing or misnamed | The folder must be `<DynamicDirectory>/<plugin id>/` with a `plugin.json` |
| `… is not on the allow-list, so it was not loaded. Its SHA-256 is …` | Hash not allow-listed, or the assembly changed | Add the printed hash if you trust the plugin |
| `The setting 'PrismRag:Plugins:BlobStore:Provider' is 'acmee', but no enabled plugin registers a BlobStore provider under that key. The available keys are: acme, memory.` | Wrong provider key, or the plugin that has it is not enabled | Use one of the listed keys; enable the plugin |
| `The setting 'PrismRag:Plugins:SearchIndex:Provider' is not set, and the host needs a SearchIndex provider. …` | A required port has no provider | Select one; see the list of required ports |
| `The settings of the plugin 'x' are not valid. <key>: <message>` | An options property failed validation | Set the named key |
| `The plugin 'x' was built against contract version 2.0, and this host implements 1.0. …` | Contract major differs or the plugin's minor is newer | Rebuild against the host's contract version |
| `The plugin 'x' requires the plugin 'y'; add it to 'PrismRag:Plugins:Load:Enabled'.` | `RequiresPlugins` not satisfied | Enable `y` |
| `The plugin 'x' registers an implementation of the BlobStore port, which its manifest does not declare. …` | `Register` and `Implements` disagree | Declare the port in the constructor |
| `The manifest of the plugin 'x' declares the port SearchIndex, but the plugin registered nothing for it.` | Declared but not registered | Register it, or stop declaring it |
| `… registers the BlobStore provider 'acme', which the plugin 'y' has already registered. A provider key must be unique for its port.` | Two plugins chose the same key | Change your key |
| `The plugin 'x' removed or replaced a service that was registered before it. A plugin may only add services.` | `Services.Replace`, `RemoveAll` or similar | Only add (`TryAdd…` is fine) |
| `The plugin 'x' failed while registering: …` | `Register` threw | Read the inner message |
| `The BlobStore provider 'acme' of the plugin 'x' could not be created: …` | The constructor cannot be satisfied or throws | Register what the constructor needs; check the options |
| `A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. …` | Your health check failed at start-up | Fix the dependency it checks |
| `The plugin entry point … needs a public constructor without parameters.` | Entry point has constructor parameters | Make it parameterless; take dependencies in `Register` |

Two quick diagnostics: `prismrag admin config explain` shows every setting a host on this machine would read and where it comes from (masked when secret), and `GET /api/v1/system/info` shows which plugins loaded.

## Related

- [The plugin model](README.md), [Port reference](port-reference.md), [Configuration and loading](configuration-and-loading.md), [Conformance kits](conformance-kits.md)
- [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md) for the `tool` and `node` kinds
- [Contributing: building and testing](../contributing/building-and-testing.md), [coding conventions](../contributing/coding-conventions.md)
- Source: [`PrismRagPluginBase`](../../src/BuildingBlocks/PrismRag.Plugins.Sdk/PrismRagPluginBase.cs), [`PluginTelemetry`](../../src/BuildingBlocks/PrismRag.Plugins.Sdk/PluginTelemetry.cs), [`PluginSchema`](../../src/BuildingBlocks/PrismRag.Plugins.Sdk/PluginSchema.cs), [template](../../src/BuildingBlocks/PrismRag.Plugins.Sdk/templates/prismrag-plugin/.template.config/template.json), [`TemplateTests`](../../tests/PrismRag.Infrastructure.Tests/Plugins/TemplateTests.cs)
- Specification: [design 03 §4, §8, §13](../../../design/03-plugin-architecture.md#13-worked-examples); [WP-0.5](../../../implementation/01-phase-0-foundations.md)
