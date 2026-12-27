using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.AI.Runs;
using PrismRag.AI.Skills;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Text;
using PrismRag.Memory.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using ValidationIssue = PrismRag.Abstractions.Common.ValidationIssue;

namespace PrismRag.Plugins.Nodes;

/// <summary>What the nodes that call a model share: the model gateway in a scope of their own, and their failures as node failures.</summary>
internal static class ModelCalls
{
    /// <summary>The code of a node that names something the run cannot reach: a tool, a sub-agent.</summary>
    public const string UnavailableCode = "agent.unavailable";

    /// <summary>An empty JSON object.</summary>
    public static JsonElement EmptyObject { get; } = JsonSerializer.SerializeToElement(new { });

    /// <summary>The workspace the node runs in.</summary>
    public static WorkspaceId Workspace(NodeExecution execution) =>
        execution.Run?.Workspace ?? WorkspaceScope.CurrentWorkspace ?? throw new NodeFailedException(RunLimits.NodeFailedCode, "A model node runs in a workspace.");

    /// <summary>A scope of the platform's services for one activation; the gateway and the retrieval service are scoped.</summary>
    public static AsyncServiceScope Scope(IServiceProvider services) =>
        (services.GetService<IServiceScopeFactory>() ?? throw new NodeFailedException(UnavailableCode, "The platform's services are not available to this run.")).CreateAsyncScope();

    /// <summary>The model gateway of a scope.</summary>
    public static IModelResolver Resolver(IServiceProvider provider) =>
        provider.GetService<IModelResolver>() ?? throw new NodeFailedException(UnavailableCode, "The model gateway is not available to this run.");

    /// <summary>A model reference of the configuration, or null for the workspace's default.</summary>
    public static ModelRef? Model(JsonElement config, string property)
    {
        var text = FlowNodeFactory.Text(config, property);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ModelRef.TryParse(text, out var model) ? model : throw new NodeFailedException(RunLimits.InputFailedCode, $"'{text}' is not a model reference: write it as model@instance@provider.");
    }

    /// <summary>The model's description, or null when the gateway cannot give one.</summary>
    public static async Task<ModelDescriptor?> DescribeAsync(IModelResolver resolver, ModelRef? model, CancellationToken cancellationToken)
    {
        try
        {
            var named = model ?? await resolver.ResolveDefaultAsync(ModelCapabilities.Chat, cancellationToken).ConfigureAwait(false);
            return await resolver.DescribeAsync(named, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException)
        {
            return null;
        }
    }

    /// <summary>A failure of the model gateway or the knowledge base as the node's failure, with its stable code; null for any other.</summary>
    public static NodeFailedException? AsNodeFailure(Exception failure) => failure switch
    {
        ModelResolutionException resolution => new NodeFailedException(resolution.Error.Code, resolution.Message),
        KnowledgeRetrievalException retrieval => new NodeFailedException(retrieval.Error.Code, retrieval.Error.Message),
        ContextWindowExceededException exceeded => new NodeFailedException(ContextWindowExceededException.Code, exceeded.Message),
        _ => null,
    };

    /// <summary>Whether a failure may pass on its own, so that the call is worth trying again.</summary>
    public static bool IsTransient(Exception failure) => failure is TransientPortException or HttpRequestException;

    /// <summary>The integer of a property, or the default when it is absent or not one.</summary>
    public static int Integer(JsonElement config, string property, int fallback) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    /// <summary>The boolean of a property, or the default when it is absent or not one.</summary>
    public static bool Flag(JsonElement config, string property, bool fallback) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    /// <summary>The texts of an array property; none when it is absent.</summary>
    public static IReadOnlyList<string> Texts(JsonElement config, string property) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Where(item => item.Length > 0)]
            : [];

    /// <summary>The datasets of an array property, each written as its id.</summary>
    public static IReadOnlyList<DatasetId> Datasets(JsonElement config, string property)
    {
        var ids = new List<DatasetId>();
        foreach (var text in Texts(config, property))
        {
            ids.Add(DatasetId.TryParse(text, out var id) ? id : throw new NodeFailedException(RunLimits.InputFailedCode, $"'{text}' is not a dataset id."));
        }

        return ids;
    }

    /// <summary>The retrieval settings of a property, the defaults for any left out.</summary>
    public static RetrievalSettings Retrieval(JsonElement config, string property)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return RetrievalSettings.Default;
        }

        try
        {
            return value.Deserialize<RetrievalSettings>(JsonSerializerOptions.Web) ?? RetrievalSettings.Default;
        }
        catch (JsonException failure)
        {
            throw new NodeFailedException(RunLimits.InputFailedCode, $"The retrieval settings are not valid: {failure.Message}");
        }
    }

    /// <summary>The problem of retrieval settings in a configuration, or null.</summary>
    public static string? RetrievalProblem(JsonElement config, string property)
    {
        try
        {
            return Retrieval(config, property).Problem();
        }
        catch (NodeFailedException failure)
        {
            return failure.Message;
        }
    }

    /// <summary>The text of a property, or the run's query when it gives none.</summary>
    public static async ValueTask<string> QueryAsync(NodeExecution execution, string property, CancellationToken cancellationToken)
    {
        if (FlowNodeFactory.Text(execution.Inputs, property) is { Length: > 0 } given)
        {
            return given;
        }

        var query = await execution.Variables.GetAsync(VariableScopes.System, "query", cancellationToken).ConfigureAwait(false);
        return query is { ValueKind: JsonValueKind.String } text ? text.GetString()! : string.Empty;
    }

    /// <summary>Usage as the outputs carry it.</summary>
    public static object Usage(NodeUsage usage) => new { inputTokens = usage.InputTokens, outputTokens = usage.OutputTokens, totalTokens = usage.TotalTokens };

    /// <summary>The usage of a model's response.</summary>
    public static NodeUsage Usage(UsageDetails? details) => new(details?.InputTokenCount ?? 0, details?.OutputTokenCount ?? 0);

    /// <summary>Two usages added.</summary>
    public static NodeUsage Add(NodeUsage first, NodeUsage second) => new(first.InputTokens + second.InputTokens, first.OutputTokens + second.OutputTokens);
}

/// <summary>
/// Retrieval (FR-AGT-012): searches the node's datasets for a text, with any retrieval settings, through the retrieval
/// service. It writes <c>formalized_content</c>, the passages in the knowledge format a model is given, and
/// <c>results</c>; it registers the passages as the run's sources, so that an Agent node after it can cite them. With the
/// source <c>memory</c> it searches memories instead (FR-MEM-007), for the run's end user, and writes what they hold in the
/// same outputs. A search that finds nothing writes empty outputs and is not a failure.
/// </summary>
public sealed class RetrievalNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "retrieval",
    DisplayName = "Retrieval",
    Category = NodeCategory.Agent,
    Description = "Searches datasets for the passages that answer a text.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "query":{"type":"string","title":"Text"},
          "datasets":{"type":"array","title":"Datasets","items":{"type":"string"},"x-prismrag-resource":"dataset"},
          "source":{"type":"string","title":"Search","enum":["datasets","memory"]},
          "memories":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"},
          "memoryTypes":{"type":"array","title":"Memory types","items":{"type":"string","enum":["raw","semantic","episodic","procedural"]}},
          "settings":{"type":"object","title":"Retrieval settings"}
        }}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("formalized_content", NodeValueTypes.String, "The passages as a model is given them, numbered for citations."),
        new NodeValue("results", NodeValueTypes.Array, "The passages with their documents and scores."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "retrieval" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The source that searches memories instead of datasets.</summary>
    public const string MemorySource = "memory";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        if (ModelCalls.RetrievalProblem(node.Config, "settings") is { } problem)
        {
            issues.Add(new ValidationIssue("settings", problem));
        }

        if (MemoryCalls.MemoriesProblem(node.Config, "memories") is { } memories)
        {
            issues.Add(new ValidationIssue("memories", memories));
        }
        else if (Text(node.Config, "source") == MemorySource && ModelCalls.Texts(node.Config, "memories").Count == 0)
        {
            issues.Add(new ValidationIssue("memories", "Choose the memories to search."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            if (Text(config, "source") == MemorySource)
            {
                return await MemoryAsync(execution, config, cancellationToken).ConfigureAwait(false);
            }

            var datasets = ModelCalls.Datasets(config, "datasets");
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            if (datasets.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return Empty;
            }

            await using var scope = ModelCalls.Scope(_services);
            var retrieval = scope.ServiceProvider.GetService<IRetrievalService>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "The retrieval service is not available to this run.");
            var found = await retrieval.RetrieveAsync(new RetrievalRequest(query, datasets) { Settings = ModelCalls.Retrieval(config, "settings") }, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure)
            {
                throw new NodeFailedException(found.Error.Code, found.Error.Message);
            }

            if (found.Value.Chunks.Count == 0)
            {
                return Empty;
            }

            var sources = await CitationRegistry.RegisterAsync(execution.Context, found.Value.Chunks, cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new
            {
                formalized_content = KnowledgeFormatter.Knowledge(sources),
                results = sources.Select(source => new
                {
                    id = source.Id,
                    text = source.Text,
                    chunkId = source.ChunkId,
                    document = source.Document?.ToString(),
                    documentName = source.DocumentName,
                    dataset = source.Dataset?.ToString(),
                    pages = source.Pages,
                    score = source.Score,
                }),
            });
        }

        // The memories searched instead of datasets (FR-MEM-007), with the retrieval settings' top N.
        private async Task<NodeResult> MemoryAsync(NodeExecution execution, JsonElement config, CancellationToken cancellationToken)
        {
            var memories = MemoryCalls.Memories(config, "memories");
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            if (memories.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return Empty;
            }

            var (endUser, _, _) = await MemoryCalls.IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
            var types = ModelCalls.Texts(config, "memoryTypes");
            var top = config.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object ? ModelCalls.Integer(settings, "topN", MemoryQuery.DefaultTopN) : MemoryQuery.DefaultTopN;
            await using var scope = ModelCalls.Scope(_services);
            var hits = await MemoryCalls.SearchAsync(MemoryCalls.Service(scope.ServiceProvider), new MemoryQuery(memories, query) { Types = types.Count == 0 ? null : types, EndUser = endUser, TopN = Math.Clamp(top, 1, 50) }, cancellationToken).ConfigureAwait(false);
            return hits.Count == 0 ? Empty : NodeResult.WithOutputs(new { formalized_content = MemoryFormatter.Format(hits), results = MemoryCalls.Results(hits) });
        }

        private static NodeResult Empty => NodeResult.WithOutputs(new { formalized_content = string.Empty, results = Array.Empty<object>() });
    }
}
