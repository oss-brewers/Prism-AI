using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;
using PrismRag.AI.Agents;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

[assembly: PrismRagPlugin(typeof(RetrievalToolPlugin))]

namespace PrismRag.Plugins.Tools.Retrieval;

/// <summary>Dataset search as a tool (FR-AGT-012, FR-RET-041), and the agentic retrieval tools (FR-RET-018, FR-RET-050).</summary>
public sealed class RetrievalToolPlugin() : PrismRagPluginBase(PluginId, "Dataset search tool", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.retrieval";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolProvider<RetrievalToolProvider>();
        builder.AddToolProvider<AgenticRetrievalToolProvider>();
        builder.Services.TryAddScoped<IAgenticToolsetBuilder, AgenticToolsetBuilder>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgenticNavigationTools, NavigationTools>());
    }
}

/// <summary>
/// <c>search_datasets</c>: searches the datasets its settings name through the retrieval service, as the run's user
/// sees them, and returns the passages with their numbers. The passages are registered with the node's sources, so the
/// model cites them as <c>[n]</c> as it cites a Retrieval node's.
/// </summary>
public sealed class RetrievalToolProvider : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string Name = "search_datasets";

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = Name,
            Description = "Searches the knowledge base for passages that answer a question; cite a passage as [n] by its id.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"query":{"type":"string","description":"The question or keywords to search for."}},"required":["query"]}"""),
            SettingsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"datasets":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"dataset"},"topN":{"type":"integer","minimum":1,"maximum":20}},"required":["datasets"]}"""),
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var datasets = Datasets(context.Settings);
        var topN = context.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("topN", out var count) && count.TryGetInt32(out var value) ? Math.Clamp(value, 1, 20) : 5;
        return new(
        [
            AIFunctionFactory.Create(
                ([Description("The question or keywords to search for.")] string query, CancellationToken token) => SearchAsync(context, datasets, topN, query, token),
                new AIFunctionFactoryOptions { Name = Name, Description = "Searches the knowledge base for passages that answer a question; cite a passage as [n] by its id." }),
        ]);
    }

    /// <summary>The passages of a search as the model reads them, each with the number it cites it by.</summary>
    public static async Task<string> SearchAsync(ToolActivationContext context, IReadOnlyList<DatasetId> datasets, int topN, string query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (datasets.Count == 0)
        {
            return "No dataset is given to this tool.";
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return "Give a question to search for.";
        }

        if (context.GetService(typeof(IRetrievalService)) is not IRetrievalService retrieval)
        {
            return "The knowledge base cannot be searched from here.";
        }

        var found = await retrieval.RetrieveAsync(new RetrievalRequest(query, datasets) { Settings = RetrievalSettings.Default with { TopN = topN } }, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return $"The search failed: {found.Error.Message}";
        }

        var collector = context.GetService(typeof(RunSourceCollector)) as RunSourceCollector ?? new RunSourceCollector();
        var sources = collector.Add(found.Value.Chunks);
        return sources.Count == 0
            ? "No passage matches."
            : JsonSerializer.Serialize(sources.Select(source => new { id = source.Id, document = source.DocumentName, pages = source.Pages, text = source.Text }));
    }

    private static IReadOnlyList<DatasetId> Datasets(JsonElement? settings) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("datasets", out var items) && items.ValueKind == JsonValueKind.Array
            ? [.. items.EnumerateArray().Select(item => DatasetId.TryParse(item.GetString(), out var id) ? id : (DatasetId?)null).OfType<DatasetId>()]
            : [];
}
