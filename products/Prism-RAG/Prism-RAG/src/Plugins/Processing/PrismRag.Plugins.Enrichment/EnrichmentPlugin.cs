using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Enrichment;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(EnrichmentPlugin))]

namespace PrismRag.Plugins.Enrichment;

/// <summary>The built-in enrichers (design document 05, section 9; FR-ENR-001…005): keywords, questions, tags from a tag set, contextual summaries and document metadata.</summary>
public sealed class EnrichmentPlugin() : PrismRagPluginBase(PluginId, "Built-in enrichers", PortId.Enricher)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "enrichment.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddEnricher<KeywordEnricher>().AddEnricher<QuestionEnricher>().AddEnricher<SummaryEnricher>().AddEnricher<MetadataEnricher>().AddEnricher<TagEnricher>();
    }
}
