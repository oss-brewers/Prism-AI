using PrismRag.Abstractions.Access;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using PrismRag.Infrastructure.Api;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Server.ExternalRetrieval;

/// <summary>A request of the external retrieval contract.</summary>
/// <param name="KnowledgeId">The dataset searched.</param>
/// <param name="Query">The question.</param>
/// <param name="RetrievalSetting">How many records, and the least score.</param>
/// <param name="MetadataCondition">Conditions the records' documents meet.</param>
internal sealed record ExternalRetrievalRequest(
    [property: JsonPropertyName("knowledge_id")] string? KnowledgeId,
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("retrieval_setting")] ExternalRetrievalSetting? RetrievalSetting,
    [property: JsonPropertyName("metadata_condition")] ExternalMetadataCondition? MetadataCondition);

/// <summary>How many records a request asks for, and the least score of each.</summary>
internal sealed record ExternalRetrievalSetting(
    [property: JsonPropertyName("top_k")] int? TopK,
    [property: JsonPropertyName("score_threshold")] double? ScoreThreshold);

/// <summary>Conditions on the documents' metadata and how they combine.</summary>
internal sealed record ExternalMetadataCondition(
    [property: JsonPropertyName("logical_operator")] string? LogicalOperator,
    [property: JsonPropertyName("conditions")] IReadOnlyList<ExternalCondition>? Conditions);

/// <summary>A condition: the metadata fields it reads, the comparison, and the value compared with.</summary>
internal sealed record ExternalCondition(
    [property: JsonPropertyName("name")] IReadOnlyList<string>? Name,
    [property: JsonPropertyName("comparison_operator")] string? ComparisonOperator,
    [property: JsonPropertyName("value")] JsonElement? Value);

/// <summary>A record of the answer: a passage, its score, its document's name and metadata.</summary>
internal sealed record ExternalRecord(
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("metadata")] IReadOnlyDictionary<string, object?> Metadata);

/// <summary>The answer: the records, best first.</summary>
internal sealed record ExternalRetrievalResponse([property: JsonPropertyName("records")] IReadOnlyList<ExternalRecord> Records);

/// <summary>
/// The external retrieval API (WP-8.9, FR-API-012): <c>POST /rag/v1/external/retrieval</c> in the knowledge-retrieval
/// contract that third-party LLM application platforms call (a knowledge id, a query, top-k and a score threshold, and
/// metadata conditions, answered with scored records), over <see cref="IRetrievalService"/> under the caller's API key
/// with the scope <c>datasets:read</c>. Errors are answered as <c>{ "error_code", "error_msg" }</c> with the HTTP status.
/// </summary>
internal static class ExternalRetrievalEndpoints
{
    /// <summary>The routes' base path.</summary>
    public const string BasePath = EndpointModuleExtensions.ApiRoot + "/external";

    /// <summary>The key scope the route needs.</summary>
    public const string Scope = "datasets:read";

    /// <summary>The error code of a refused credential.</summary>
    public const int AuthorizationFailed = 1002;

    /// <summary>The error code of a knowledge id that does not exist, or that the caller may not read.</summary>
    public const int KnowledgeNotFound = 2001;

    /// <summary>The error code of a request that is not valid.</summary>
    public const int InvalidRequest = 1003;

    private static readonly Dictionary<string, string> _operators = new(StringComparer.OrdinalIgnoreCase)
    {
        ["contains"] = "contains",
        ["not contains"] = "not contains",
        ["start with"] = "starts with",
        ["starts with"] = "starts with",
        ["end with"] = "ends with",
        ["ends with"] = "ends with",
        ["is"] = "=",
        ["="] = "=",
        ["is not"] = "≠",
        ["≠"] = "≠",
        ["!="] = "≠",
        ["empty"] = "is empty",
        ["is empty"] = "is empty",
        ["not empty"] = "is not empty",
        ["is not empty"] = "is not empty",
        [">"] = ">",
        ["<"] = "<",
        ["≥"] = "≥",
        [">="] = "≥",
        ["≤"] = "≤",
        ["<="] = "≤",
        ["before"] = "<",
        ["after"] = ">",
        ["in"] = "in",
        ["not in"] = "not in",
    };

    /// <summary>Maps the route and its health probe.</summary>
    public static IEndpointRouteBuilder MapExternalRetrieval(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // The contract is the third-party platforms'; the route is left out of the platform's own description.
        var group = endpoints.MapGroup(BasePath).ExcludeFromDescription().Protected();
        group.AddEndpointFilter<RouteGroupBuilder, ExternalErrorFilter>();
        group.MapPost("/retrieval", RetrieveAsync).WithName("ExternalRetrieval").RequirePermission(Permission.Read, Scope).InClass(EndpointClass.Inference);
        group.MapGet("/retrieval/health", () => Results.Ok(new { status = "ok" })).WithName("ExternalRetrievalHealth").RequirePermission(Permission.Read, Scope);
        return endpoints;
    }

    /// <summary>An error in the contract's shape.</summary>
    public static IResult Error(int status, int code, string message) =>
        Results.Json(new { error_code = code, error_msg = message }, statusCode: status);

    /// <summary>The platform's metadata conditions for the contract's, or why they cannot be read.</summary>
    public static Result<MetadataFilterSettings?> Filter(ExternalMetadataCondition? condition)
    {
        if (condition?.Conditions is not { Count: > 0 } conditions)
        {
            return (MetadataFilterSettings?)null;
        }

        var logic = string.Equals(condition.LogicalOperator?.Trim(), "or", StringComparison.OrdinalIgnoreCase) ? "or" : "and";
        var mapped = new List<MetadataCondition>();
        foreach (var given in conditions)
        {
            if (given.Name is not { Count: > 0 } names || given.ComparisonOperator is not { } op || !_operators.TryGetValue(op.Trim(), out var mappedOperator))
            {
                return new ValidationError([new("metadata_condition", $"Each condition names a field and one of the comparison operators {string.Join(", ", _operators.Keys)}.")]);
            }

            mapped.AddRange(names.Select(name => new MetadataCondition(name, mappedOperator, given.Value)));
        }

        var filter = new MetadataFilterSettings("manual", mapped, logic);
        return filter.Problem() is { } problem ? new ValidationError([new("metadata_condition", problem)]) : filter;
    }

    private static async Task<IResult> RetrieveAsync(ExternalRetrievalRequest? request, IRetrievalService retrieval, IDatasetCatalog catalog, HttpContext context)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Query))
        {
            return Error(StatusCodes.Status400BadRequest, InvalidRequest, "Give the query.");
        }

        if (!DatasetId.TryParse(request.KnowledgeId, out var dataset)
            || (await catalog.ReadableAsync([dataset], context.RequestAborted).ConfigureAwait(false)).Count == 0)
        {
            return Error(StatusCodes.Status404NotFound, KnowledgeNotFound, "The knowledge does not exist, or the key may not read it.");
        }

        var filter = Filter(request.MetadataCondition);
        if (filter.IsFailure)
        {
            return Error(StatusCodes.Status400BadRequest, InvalidRequest, filter.Error.Message);
        }

        var threshold = Math.Clamp(request.RetrievalSetting?.ScoreThreshold ?? 0, 0, 1);
        var settings = RetrievalSettings.Default with
        {
            TopN = Math.Clamp(request.RetrievalSetting?.TopK ?? 5, 1, 100),
            SimilarityThreshold = threshold,
            MetadataFilter = filter.Value,
        };
        var found = await retrieval.RetrieveAsync(new RetrievalRequest(request.Query.Trim(), [dataset]) { Settings = settings }, context.RequestAborted).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error.Kind == ErrorKind.NotFound
                ? Error(StatusCodes.Status404NotFound, KnowledgeNotFound, found.Error.Message)
                : Error(StatusCodes.Status400BadRequest, InvalidRequest, found.Error.Message);
        }

        return Results.Json(new ExternalRetrievalResponse([.. found.Value.Chunks
            .Where(chunk => chunk.Relevance >= threshold)
            .Select(chunk => new ExternalRecord(chunk.Text, Math.Round(chunk.Relevance, 4), chunk.DocumentName, Metadata(chunk)))]));
    }

    // The record's metadata: where the passage comes from, and its document's own metadata.
    private static Dictionary<string, object?> Metadata(RankedChunk chunk)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["document_id"] = chunk.Document.ToString(),
            ["dataset_id"] = chunk.Dataset.ToString(),
            ["chunk_id"] = chunk.Id,
            ["pages"] = chunk.Pages,
        };
        if (chunk.SourceUrl is { } url)
        {
            metadata["source_url"] = url.ToString();
        }

        if (chunk.Metadata is JsonElement { ValueKind: JsonValueKind.Object } own)
        {
            foreach (var property in own.EnumerateObject().Where(property => !metadata.ContainsKey(property.Name)))
            {
                metadata[property.Name] = property.Value;
            }
        }

        return metadata;
    }
}

/// <summary>Rewrites a problem a filter answered with, such as the permission filter's, in the contract's error shape.</summary>
internal sealed class ExternalErrorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var result = await next(context).ConfigureAwait(false);
        if (result is not ProblemHttpResult problem)
        {
            return result;
        }

        var status = problem.StatusCode;
        var code = status switch
        {
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => ExternalRetrievalEndpoints.AuthorizationFailed,
            StatusCodes.Status404NotFound => ExternalRetrievalEndpoints.KnowledgeNotFound,
            _ => ExternalRetrievalEndpoints.InvalidRequest,
        };
        return ExternalRetrievalEndpoints.Error(status, code, problem.ProblemDetails.Detail ?? problem.ProblemDetails.Title ?? "The request failed.");
    }
}
