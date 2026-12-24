using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Fixtures.DynamicDependency;
using PrismRag.Fixtures.DynamicPlugin;

[assembly: PrismRagPlugin(typeof(DynamicFusionPlugin))]

namespace PrismRag.Fixtures.DynamicPlugin;

/// <summary>A plugin that implements the contract interfaces directly, as a plugin without the SDK would.</summary>
public sealed class DynamicFusionPlugin : IPrismRagPlugin
{
    public PluginManifest Manifest { get; } = new()
    {
        Id = "fixture.dynamic",
        DisplayName = "Fixture fusion (dynamic)",
        Version = new Version(1, 2, 3),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.FusionStrategy],
        Stability = PluginStability.Experimental,
    };

    public void Register(IPluginBuilder builder) => builder.AddFusionStrategy<EmptyFusion>();
}

/// <summary>Fuses everything into nothing. Its id comes from a library the host does not have.</summary>
public sealed class EmptyFusion : IFusionStrategy
{
    public string Id => FixtureNames.EmptyFusion;

    public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec) => [];
}
