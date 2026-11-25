using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Fixtures.CompiledInPlugin;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(CompiledInFusionPlugin))]

namespace PrismRag.Fixtures.CompiledInPlugin;

/// <summary>A plugin with one catalogue implementation, found through the assembly attribute.</summary>
public sealed class CompiledInFusionPlugin() : PrismRagPluginBase(PluginId, "Fixture fusion (compiled in)", PortId.FusionStrategy)
{
    public const string PluginId = "fixture.compiled-in";

    protected override string? License => "Apache-2.0";

    public override void Register(IPluginBuilder builder) => builder.AddFusionStrategy<FirstListFusion>();
}

/// <summary>Returns the hits of the first list unchanged.</summary>
public sealed class FirstListFusion : IFusionStrategy
{
    public string Id => "fixture-first-list";

    public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec) =>
        lists.Count == 0
            ? []
            : [.. lists[0].Hits.Select(hit => new FusedHit(hit.Record, hit.Score, new Dictionary<string, double> { [lists[0].Source] = hit.Score }))];
}
