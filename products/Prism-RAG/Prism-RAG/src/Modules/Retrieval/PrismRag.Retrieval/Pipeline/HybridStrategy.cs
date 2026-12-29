using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// <c>hybrid</c> (L08, section 3): one run of the pipeline, as every retrieval was answered before strategies. It is built
/// into the module, so that a host answers a request without a template or a strategy whatever plugins it loads.
/// </summary>
internal sealed class HybridStrategy : IRetrievalStrategy
{
    /// <summary>The strategy's identifier.</summary>
    public const string Id = "hybrid";

    public StrategyDescriptor Descriptor { get; } = new(Id, "Hybrid")
    {
        Description = "Keyword and vector search over the datasets, fused, reranked and thresholded: one run of the pipeline.",
    };

    public async Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var run = await context.Pipeline.RunAsync(new PipelineRequest(context.Request.Request.Question) { History = context.Request.Request.History ?? [] }, cancellationToken).ConfigureAwait(false);
        return run.IsFailure ? run.Error : ToResponse(run.Value);
    }

    /// <summary>A pipeline run as a response, with its trace.</summary>
    public static RetrievalResponse ToResponse(PipelineResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new RetrievalResponse(result.Chunks, result.Documents, result.Total, new RetrievalTrace(result.Query, result.Trace)) { EmbeddingModel = result.EmbeddingModel };
    }
}
