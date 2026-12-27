using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>The strategies of this host (C5.1), by identifier.</summary>
internal sealed class StrategyRegistry(IEnumerable<IRetrievalStrategy> strategies)
{
    /// <summary>Every strategy, by identifier.</summary>
    public IReadOnlyList<IRetrievalStrategy> All { get; } = [.. strategies.GroupBy(strategy => strategy.Descriptor.Id, StringComparer.Ordinal).Select(group => group.First()).OrderBy(strategy => strategy.Descriptor.Id, StringComparer.Ordinal)];

    /// <summary>The strategy of the identifier, or null.</summary>
    public IRetrievalStrategy? Find(string id) => All.FirstOrDefault(strategy => string.Equals(strategy.Descriptor.Id, id, StringComparison.Ordinal));
}

/// <summary>
/// The pipeline as a service for one resolved retrieval (L08, section 2): every run goes through all the steps, scope,
/// access and the generation guard among them; its datasets are a subset of the resolved ones; its filter is joined to the
/// scope's by <c>and</c>.
/// </summary>
internal sealed class ResolvedPipeline(RetrievalPipeline pipeline, IKnowledgeContext workspace, ResolvedRetrieval resolved) : IRetrievalPipeline
{
    /// <summary>Whether any run's results were narrowed by documents' access lists.</summary>
    public bool AccessApplied { get; private set; }

    /// <summary>The datasets' embedding model, as the last run resolved it.</summary>
    public string? EmbeddingModel { get; private set; }

    public async Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datasets = request.Datasets ?? [.. resolved.Datasets.Where(dataset => !resolved.FallbackDatasets.Contains(dataset))];
        if (datasets.Count == 0 || datasets.Any(dataset => !resolved.Datasets.Contains(dataset)))
        {
            return Error.Validation(RetrievalErrors.Invalid, "datasets: a strategy reads a subset of the retrieval's datasets, and at least one.");
        }

        var settings = request.Settings ?? resolved.Settings;
        if (request.Kinds is { } kinds)
        {
            settings = settings with { Kinds = kinds };
        }

        var current = workspace.Current ?? throw new InvalidOperationException("A retrieval runs in a workspace.");
        var run = new RetrievalRun(new RetrievalRequest(request.Question, datasets)
        {
            Documents = resolved.Request.Documents,
            Settings = settings,
            Offset = resolved.Request.Offset,
            IncludeTrace = true,
            History = request.History.Count > 0 ? request.History : resolved.Request.History,
        })
        {
            ExtraFilter = request.ExtraFilter,
        };
        var context = new RetrievalContext(current, request.Question) { User = workspace.User };
        context.Items[RetrievalRun.Key] = run;
        var trace = await pipeline.RunAsync(context, cancellationToken).ConfigureAwait(false);
        if (run.Error is { } error)
        {
            return error;
        }

        AccessApplied |= run.AccessFilter is not null;
        if (run.EmbeddingModel is { Length: > 0 } model)
        {
            EmbeddingModel = model;
        }

        var response = run.Response ?? new RetrievalResponse([], [], 0, null);
        return new PipelineResult(response.Chunks, response.Documents, response.Total)
        {
            EmbeddingModel = run.EmbeddingModel is { Length: > 0 } embedding ? embedding : null,
            Query = run.Analysis?.Normalized ?? context.Query,
            Trace = trace,
            AccessApplied = run.AccessFilter is not null,
        };
    }
}

/// <summary>A strategy's chat clients, each call taken from its budget and counted under its feature (L01, section 3.1).</summary>
internal sealed class StrategyModels(IModelResolver models, StrategyBudget budget, DateTimeOffset deadline, string? resource) : IStrategyModels
{
    public async ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        if (!budget.TryTakeCall())
        {
            throw new StrategyBudgetExhaustedException(feature);
        }

        var client = await models.ChatAsync(new ModelUse(ModelFeatures.Strategy(feature), resource) { Lane = ModelLane.Interactive, Deadline = deadline }, target, cancellationToken).ConfigureAwait(false);
        return new CountingChatClient(client, budget);
    }

    // Counts each answer's tokens against the budget.
    private sealed class CountingChatClient(IChatClient inner, StrategyBudget budget) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            budget.Spend((response.Usage?.InputTokenCount ?? 0) + (response.Usage?.OutputTokenCount ?? 0));
            return response;
        }
    }
}
