using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// Retrieval (<see cref="IRetrievalService"/>, design document 06, section 1): checks the request against the ranges of
/// section 1.1, runs the pipeline in the current workspace as the current user, and returns what the last step shaped,
/// with the trace when it was asked for. Each retrieval is a span of its own (<c>retrieve</c>, source
/// <c>PrismRag.Retrieval</c>), which the model calls it makes are children of, and is timed.
/// </summary>
internal sealed class RetrievalService(RetrievalPipeline pipeline, IKnowledgeContext workspace, IEnumerable<IFusionStrategy> fusions, RetrievalMetrics metrics, IDatasetCatalog catalog, TimeProvider? clock = null) : IRetrievalService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Problem(request, fusions) is { } problem)
        {
            return Invalid(problem);
        }

        var current = workspace.Current ?? throw new InvalidOperationException("A retrieval runs in a workspace.");
        using var activity = RetrievalMetrics.Source.StartActivity("retrieve");
        activity?.SetTag("prism.rag.retrieval.datasets", request.Datasets.Count);
        var started = _clock.GetTimestamp();
        var context = new RetrievalContext(current, request.Question) { User = workspace.User };
        var run = new RetrievalRun(request);
        context.Items[RetrievalRun.Key] = run;
        var trace = await pipeline.RunAsync(context, cancellationToken).ConfigureAwait(false);
        if (run.Error is { } error)
        {
            activity?.SetTag("prism.rag.error.code", error.Code);
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
            return error;
        }

        var response = (run.Response ?? new RetrievalResponse([], [], 0, null)) with { EmbeddingModel = run.EmbeddingModel is { Length: > 0 } model ? model : null };
        metrics.Returned(response.Chunks.Count);
        metrics.Took(_clock.GetElapsedTime(started).TotalMilliseconds);
        activity?.SetTag("prism.rag.retrieval.results", response.Chunks.Count);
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
            : SettingsProblem(settings, fusions) is { } problem ? problem
            : request.Offset < 0 || request.Offset + settings.TopN > SearchRequest.MaximumLimit ? $"offset: from 0, with the page ending within the first {SearchRequest.MaximumLimit} results."
            : null;
    }

    /// <summary>The first setting out of its range, the fusion included.</summary>
    public static string? SettingsProblem(RetrievalSettings settings, IEnumerable<IFusionStrategy> fusions)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fusions);
        return settings.Problem()
            ?? (!fusions.Any(fusion => string.Equals(fusion.Id, settings.Fusion, StringComparison.Ordinal)) ? $"fusion: one of {string.Join(", ", fusions.Select(fusion => fusion.Id).Order(StringComparer.Ordinal))}." : null);
    }

    public async Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        ArgumentNullException.ThrowIfNull(settings);
        if (SettingsProblem(settings, fusions) is { } problem)
        {
            return Invalid(problem);
        }

        var ids = datasets.Distinct().ToList();
        if (ids.Count == 0)
        {
            return Result.Success();
        }

        var found = await catalog.ReadableAsync(ids, cancellationToken).ConfigureAwait(false);
        if (found.Count != ids.Count)
        {
            return Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset does not exist, or you cannot see it.");
        }

        var models = found.Select(dataset => dataset.EmbeddingModel).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return models.Count > 1 || found.Select(dataset => dataset.EmbeddingDimensions).Distinct().Count() > 1
            ? Error.Validation(RetrievalErrors.EmbeddingModelsDiffer, $"The datasets use different embedding models ({string.Join(", ", models)}). Choose datasets of one embedding model.")
            : Result.Success();
    }

    // A problem reads "field: what is wrong", and the API answers it with the field.
    private static ValidationError Invalid(string problem)
    {
        var field = problem[..problem.IndexOf(':', StringComparison.Ordinal)];
        return new ValidationError([new KeyValuePair<string, string>(field, problem[(field.Length + 2)..])], RetrievalErrors.Invalid, problem);
    }
}
