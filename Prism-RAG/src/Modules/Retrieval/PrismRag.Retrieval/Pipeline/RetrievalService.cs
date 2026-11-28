using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Identity.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// Retrieval (<see cref="IRetrievalService"/>, design document 06, section 1): checks the request against the ranges of
/// section 1.1, runs the pipeline in the current workspace as the current user, and returns what the last step shaped,
/// with the trace when it was asked for.
/// </summary>
internal sealed class RetrievalService(RetrievalPipeline pipeline, IWorkspaceContext workspace, IEnumerable<IFusionStrategy> fusions, RetrievalMetrics metrics) : IRetrievalService
{
    public async Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Problem(request, fusions) is { } problem)
        {
            // A problem reads "field: what is wrong", and the API answers it with the field.
            var field = problem[..problem.IndexOf(':', StringComparison.Ordinal)];
            return new ValidationError([new KeyValuePair<string, string>(field, problem[(field.Length + 2)..])], RetrievalErrors.Invalid, problem);
        }

        var current = workspace.Current ?? throw new InvalidOperationException("A retrieval runs in a workspace.");
        var context = new RetrievalContext(current, request.Question) { User = workspace.User };
        var run = new RetrievalRun(request);
        context.Items[RetrievalRun.Key] = run;
        var trace = await pipeline.RunAsync(context, cancellationToken).ConfigureAwait(false);
        if (run.Error is { } error)
        {
            return error;
        }

        var response = run.Response ?? new RetrievalResponse([], [], 0, null);
        metrics.Returned(response.Chunks.Count);
        return request.IncludeTrace ? response with { Trace = new RetrievalTrace(run.Analysis?.Normalized ?? context.Query, trace) } : response;
    }

    /// <summary>The first field of the request out of its range, or null.</summary>
    public static string? Problem(RetrievalRequest request, IEnumerable<IFusionStrategy> fusions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fusions);
        var settings = request.Settings;
        return string.IsNullOrWhiteSpace(request.Question) ? "question: a retrieval needs a question."
            : request.Datasets is not { Count: > 0 } || request.Datasets.Any(dataset => dataset.IsEmpty) ? "datasets: a retrieval needs at least one dataset."
            : request.Documents is not null && request.Documents.Any(document => document.IsEmpty) ? "documents: a document id is empty."
            : settings is null ? "settings: the settings are missing."
            : settings.SimilarityThreshold is < 0 or > 1 || double.IsNaN(settings.SimilarityThreshold) ? "similarityThreshold: from 0 to 1."
            : settings.KeywordWeight is < 0 or > 1 || double.IsNaN(settings.KeywordWeight) ? "keywordWeight: from 0 to 1."
            : settings.RerankCandidates is < 1 or > SearchRequest.MaximumLimit ? $"rerankCandidates: from 1 to {SearchRequest.MaximumLimit}."
            : settings.TopN < 1 || settings.TopN > settings.RerankCandidates ? "topN: from 1 to rerankCandidates."
            : request.Offset < 0 || request.Offset + settings.TopN > SearchRequest.MaximumLimit ? $"offset: from 0, with the page ending within the first {SearchRequest.MaximumLimit} results."
            : !fusions.Any(fusion => string.Equals(fusion.Id, settings.Fusion, StringComparison.Ordinal)) ? $"fusion: one of {string.Join(", ", fusions.Select(fusion => fusion.Id).Order(StringComparer.Ordinal))}."
            : settings.Kinds is { } kinds && (kinds.Count == 0 || kinds.Any(string.IsNullOrWhiteSpace)) ? "kinds: at least one kind, none blank; leave it out for every kind."
            : null;
    }
}
