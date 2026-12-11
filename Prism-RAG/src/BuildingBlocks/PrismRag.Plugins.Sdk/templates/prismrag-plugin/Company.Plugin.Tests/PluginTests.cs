using PrismRag.Abstractions.Plugins;
#if (kind == "search-index")
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
#elif (kind == "blob")
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
#elif (kind == "queue")
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
#elif (kind == "tool")
using PrismRag.Abstractions.Agents;
using PrismRag.Conformance;
#endif

namespace Company.Plugin.Tests;

public sealed class PluginEntryTests
{
    [Fact]
    public void Manifest__is_valid_and_names_the_plugin()
    {
        var manifest = new PluginEntry().Manifest;

        manifest.Validate().IsValid.Should().BeTrue();
        manifest.Id.Should().Be(PluginEntry.PluginId);
        manifest.ContractVersion.Should().Be(ContractVersion.Current);
    }
}
#if (kind == "search-index")

/// <summary>Creates the search store the conformance kit runs against. Start whatever it needs in <c>InitializeAsync</c>.</summary>
public sealed class SearchFixture : SearchIndexFixture
{
    public override ISearchIndexProvider Provider { get; } = new Implementation();
}

/// <summary>TCK-SEARCH for this plugin. The plugin is finished when every case passes or is skipped for a capability it does not declare.</summary>
public sealed class SearchConformance(SearchFixture fixture) : SearchIndexConformanceTests<SearchFixture>(fixture), IClassFixture<SearchFixture>;
#elif (kind == "blob")

/// <summary>Creates the blob store the conformance kit runs against. Start whatever it needs in <c>InitializeAsync</c>.</summary>
public sealed class BlobFixture : BlobStoreFixture
{
    public override IBlobStore Store { get; } = new Implementation();
}

/// <summary>TCK-BLOB for this plugin. The plugin is finished when every case passes.</summary>
public sealed class BlobConformance(BlobFixture fixture) : BlobStoreConformanceTests<BlobFixture>(fixture), IClassFixture<BlobFixture>;
#elif (kind == "queue")

/// <summary>Creates the queue the conformance kit runs against. Start whatever it needs in <c>InitializeAsync</c>.</summary>
public sealed class QueueFixture : JobQueueFixture
{
    public override IJobQueue Queue { get; } = new Implementation();
}

/// <summary>TCK-QUEUE for this plugin. The plugin is finished when every case passes or is skipped for a capability it does not declare.</summary>
public sealed class QueueConformance(QueueFixture fixture) : JobQueueConformanceTests<QueueFixture>(fixture), IClassFixture<QueueFixture>;
#elif (kind == "tool")

/// <summary>
/// Creates the tool provider the conformance kit runs against, with the calls that must succeed and those that must be
/// refused. A tool that calls out gives the kit its client and the requests its scripted service received.
/// </summary>
public sealed class ToolFixture : AgentToolFixture
{
    public override IAgentToolProvider Provider { get; } = new Implementation();

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new("echo", new Dictionary<string, object?> { ["text"] = "hello" }),
    ];
}

/// <summary>TCK-TOOL for this plugin. The plugin is finished when every case passes.</summary>
public sealed class ToolConformance(ToolFixture fixture) : AgentToolConformanceTests<ToolFixture>(fixture), IClassFixture<ToolFixture>;
#endif