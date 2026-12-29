using PrismRag.Abstractions.Retrieval;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// A dataset's retrieval template (design 07, section 4.6): a retrieval or an answer that names neither a template nor a
/// strategy, over datasets that all have the same retrieval template (a profile applied records it), takes that template.
/// Datasets of different templates, or one without, leave the request as it is: hybrid, with its own settings.
/// </summary>
internal static class DatasetRetrievalTemplate
{
    /// <summary>The request with its datasets' retrieval template, when it names none of its own and they share one.</summary>
    public static async Task<RetrievalRequest> WithDefaultAsync(RetrievalRequest request, IDatasetCatalog? catalog, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (catalog is null || request.Template is not null || request.Strategy is not null || request.StrategySettings is not null || request.Datasets is not { Count: > 0 })
        {
            return request;
        }

        var readable = await catalog.ReadableAsync([.. request.Datasets.Distinct()], cancellationToken).ConfigureAwait(false);
        if (readable.Count == 0 || readable.Any(dataset => dataset.RetrievalTemplate is null))
        {
            return request;
        }

        var templates = readable.Select(dataset => dataset.RetrievalTemplate!).Distinct(StringComparer.Ordinal).ToList();
        return templates.Count == 1 ? request with { Template = templates[0] } : request;
    }
}
