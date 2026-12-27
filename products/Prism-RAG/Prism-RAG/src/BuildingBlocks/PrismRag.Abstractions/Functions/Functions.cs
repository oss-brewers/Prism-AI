using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Common;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Functions;

/// <summary>
/// A supporting function (L01, section 3.2; L06, section 4): a pure, deterministic step a template names by
/// <c>id@version</c>, to apply to a chunk's text, map an extracted field, validate a result, offer a model as a tool, or
/// post-process a passage. It calls no model and reads nothing but its input, its context and, when it says so, the
/// tenant's reference data.
/// </summary>
public interface IKnowledgeFunction
{
    /// <summary>What it is and what it takes and gives.</summary>
    FunctionDescriptor Descriptor { get; }

    /// <summary>Runs the function on an input its input schema allows; the output must meet its output schema.</summary>
    /// <param name="input">The input.</param>
    /// <param name="context">The tenant, the run's time, the language, reference data and the template's options.</param>
    /// <param name="cancellationToken">Cancels the call, as its time limit does.</param>
    ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken);
}

/// <summary>How much a function costs to run, for the stages that budget their work.</summary>
public enum FunctionCost
{
    /// <summary>The same for any input.</summary>
    Constant = 0,

    /// <summary>In proportion to its input.</summary>
    Linear = 1,

    /// <summary>More than in proportion, such as clustering.</summary>
    Heavy = 2,
}

/// <summary>A function's identity, schemas, cost and limits (L01, section 3.2).</summary>
/// <param name="Id">Its identifier, such as <c>dates.normalise</c>.</param>
/// <param name="Version">Its version: a reference names it, so that behaviour never changes under a template.</param>
public sealed record FunctionDescriptor(string Id, int Version)
{
    /// <summary>What it does, in a sentence.</summary>
    public required string Summary { get; init; }

    /// <summary>The JSON Schema of its input.</summary>
    public required JsonSchemaDocument InputSchema { get; init; }

    /// <summary>The JSON Schema of its output.</summary>
    public required JsonSchemaDocument OutputSchema { get; init; }

    /// <summary>How much it costs.</summary>
    public FunctionCost Cost { get; init; } = FunctionCost.Constant;

    /// <summary>The longest it may run.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether it reads the tenant's reference data, which then keys whatever used it.</summary>
    public bool ReadsReferenceData { get; init; }

    /// <summary>Its reference, <c>id@version</c>.</summary>
    public string Reference => $"{Id}@{Version}";

    /// <summary>Whether a model can call it as a tool: its input is an object a model can fill.</summary>
    public bool Callable => InputSchema.Root.ValueKind == JsonValueKind.Object
        && InputSchema.Root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "object";
}

/// <summary>What a function may know beyond its input (L01, section 3.2).</summary>
public sealed class FunctionContext
{
    /// <summary>The tenant.</summary>
    public required WorkspaceId Tenant { get; init; }

    /// <summary>The run's start time: the same on a repeat, so that relative dates resolve the same.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>The content's language, when known.</summary>
    public string? Language { get; init; }

    /// <summary>The rows of the tenant's table datasets; null unless the function reads reference data.</summary>
    public IReferenceData? Reference { get; init; }

    /// <summary>What the template passed with the reference.</summary>
    public JsonElement Options { get; init; }
}

/// <summary>The rows of a tenant's table datasets, for the functions that look things up (L06, section 4.4).</summary>
public interface IReferenceData
{
    /// <summary>The rows of a table dataset whose column equals a value, at most <paramref name="limit"/>.</summary>
    /// <param name="dataset">The dataset's name or identifier.</param>
    /// <param name="column">The column.</param>
    /// <param name="value">The value, compared after <c>text.normalise</c>.</param>
    /// <param name="limit">The most rows.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    ValueTask<IReadOnlyList<JsonObject>> LookupAsync(string dataset, string column, JsonNode value, int limit, CancellationToken cancellationToken);

    /// <summary>A value that changes when the dataset's content does: part of the cache key of whatever used a lookup.</summary>
    /// <param name="dataset">The dataset's name or identifier.</param>
    string GenerationKey(string dataset);
}

/// <summary>The functions of this deployment, from every loaded plugin (C4.5).</summary>
public interface IFunctionCatalogue
{
    /// <summary>Every function, each version.</summary>
    IReadOnlyList<IKnowledgeFunction> Functions { get; }

    /// <summary>A function by identifier and version, or null.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="version">The version.</param>
    IKnowledgeFunction? Find(string id, int version);
}
