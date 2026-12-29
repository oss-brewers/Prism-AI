using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Functions;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(FunctionsPlugin))]

namespace PrismRag.Plugins.Functions;

/// <summary>The built-in supporting functions (L06, section 4.3): twelve pure functions templates name by <c>id@version</c>.</summary>
public sealed class FunctionsPlugin() : PrismRagPluginBase(PluginId, "Built-in supporting functions", PortId.KnowledgeFunction)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "functions.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddKnowledgeFunction<DatesNormalise>().AddKnowledgeFunction<EntitiesResolve>().AddKnowledgeFunction<TextNormalise>()
            .AddKnowledgeFunction<TextSplit>().AddKnowledgeFunction<HeadingsDetect>().AddKnowledgeFunction<TableInferTypes>()
            .AddKnowledgeFunction<ClusterThreshold>().AddKnowledgeFunction<TagsInfer>().AddKnowledgeFunction<JsonValidate>()
            .AddKnowledgeFunction<TextRedact>().AddKnowledgeFunction<LookupReference>().AddKnowledgeFunction<IdsHash>();
    }
}
