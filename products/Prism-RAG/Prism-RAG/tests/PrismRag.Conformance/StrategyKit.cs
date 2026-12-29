using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-STRATEGY</c> (design document 03, section 6; C5.1): a retrieval strategy is run against a recording pipeline and
/// must keep the rules of the pipeline as a service. Its descriptor is well formed; it reaches passages only through the
/// pipeline and invents none; it asks for no dataset outside the retrieval's; it answers, complete or partial, when its
/// model budget is spent; a failing pipeline makes it fail rather than answer with nothing said; and it returns soon after
/// a deadline that has passed.
/// </summary>
public static partial class StrategyKit
{
    private static readonly TenantId _tenant = TenantId.FromGuid(Guid.Parse("01938b64-0000-7000-8000-000000000002"));

    private static readonly DatasetId _dataset = new(Guid.Parse("01938b64-0000-7000-8000-000000000003"));

    /// <summary>Runs the kit on a strategy; answers the faults found, none when it conforms.</summary>
    /// <param name="strategy">The strategy.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IRetrievalStrategy strategy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        var faults = new List<string>();
        var descriptor = strategy.Descriptor;
        if (!IdPattern().IsMatch(descriptor.Id) || string.IsNullOrWhiteSpace(descriptor.DisplayName))
        {
            faults.Add($"The descriptor needs an identifier of lower-case letters, digits and hyphens and a display name; it has '{descriptor.Id}' and '{descriptor.DisplayName}'.");
        }

        // Its passages come from the pipeline, and its datasets are the retrieval's.
        var pipeline = new RecordingPipeline();
        var answered = await strategy.RetrieveAsync(Context(pipeline, new StrategyBudget(8, 50_000), TimeProvider.System.GetUtcNow().AddMinutes(1)), cancellationToken).ConfigureAwait(false);
        if (answered.IsFailure)
        {
            faults.Add($"It failed a plain retrieval: {answered.Error.Message}");
        }
        else
        {
            if (pipeline.Requests.Count == 0)
            {
                faults.Add("It answered without running the pipeline.");
            }

            var known = pipeline.Returned.Select(chunk => chunk.Id).ToHashSet(StringComparer.Ordinal);
            if (answered.Value.Chunks.FirstOrDefault(chunk => !known.Contains(chunk.Id)) is { } invented)
            {
                faults.Add($"It answered with the passage '{invented.Id}', which the pipeline did not give it.");
            }
        }

        if (pipeline.Requests.Any(request => request.Datasets is { } datasets && datasets.Any(dataset => dataset != _dataset)))
        {
            faults.Add("It asked the pipeline for a dataset outside the retrieval's.");
        }

        // A spent budget is a bound, not a failure.
        var spent = await strategy.RetrieveAsync(Context(new RecordingPipeline(), new StrategyBudget(0, 0), TimeProvider.System.GetUtcNow().AddMinutes(1)), cancellationToken).ConfigureAwait(false);
        if (spent.IsFailure)
        {
            faults.Add($"It failed when its model budget was spent, rather than answering complete or partial: {spent.Error.Message}");
        }

        // A failing pipeline is not an empty answer.
        var broken = await strategy.RetrieveAsync(Context(new RecordingPipeline(fail: true), new StrategyBudget(8, 50_000), TimeProvider.System.GetUtcNow().AddMinutes(1)), cancellationToken).ConfigureAwait(false);
        if (broken.IsSuccess && broken.Value.Completeness == Completeness.Complete)
        {
            faults.Add("It answered as complete when the pipeline failed.");
        }

        // A passed deadline is answered soon.
        var clock = Stopwatch.StartNew();
        await strategy.RetrieveAsync(Context(new RecordingPipeline(), new StrategyBudget(8, 50_000), TimeProvider.System.GetUtcNow().AddSeconds(-1)), cancellationToken).ConfigureAwait(false);
        if (clock.Elapsed > TimeSpan.FromSeconds(5))
        {
            faults.Add($"It took {clock.Elapsed.TotalSeconds:F1} s after its deadline had passed.");
        }

        return faults;
    }

    private static StrategyContext Context(IRetrievalPipeline pipeline, StrategyBudget budget, DateTimeOffset deadline)
    {
        var request = new RetrievalRequest("How long is annual leave?", [_dataset]);
        return new StrategyContext
        {
            Request = new ResolvedRetrieval(request, "kit", RetrievalSettings.Default, [_dataset]),
            Principal = new KnowledgePrincipal(_tenant, "kit", PrincipalKind.Service),
            Settings = JsonElement.Parse("{}"),
            Deadline = deadline,
            Budget = budget,
            Pipeline = pipeline,
            Models = new SpentModels(budget),
        };
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{0,63}$")]
    private static partial Regex IdPattern();

    // A pipeline that records what it is asked and answers with fixed passages, or fails.
    private sealed class RecordingPipeline(bool fail = false) : IRetrievalPipeline
    {
        public List<PipelineRequest> Requests { get; } = [];

        public IReadOnlyList<RankedChunk> Returned { get; } =
        [
            Chunk("kit-1", "Annual leave is twenty-five days a year.", 0.9),
            Chunk("kit-2", "Carry-over is five days at most.", 0.6),
        ];

        public Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(fail
                ? Result.Failure<PipelineResult>(Error.Unexpected("kit.pipeline_down", "The kit's pipeline is down."))
                : Result.Success(new PipelineResult(Returned, [], Returned.Count) { Query = request.Question }));
        }

        private static RankedChunk Chunk(string id, string text, double relevance) =>
            new(id, "text", text, null, new DocumentId(Guid.Parse("01938b64-0000-7000-8000-000000000004")), "handbook.txt", _dataset, [1], null, null, [], null, null, relevance, relevance, relevance, 0);
    }

    // Models that answer nothing useful, and refuse once the budget is spent.
    private sealed class SpentModels(StrategyBudget budget) : IStrategyModels
    {
        public ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken) =>
            budget.TryTakeCall() ? ValueTask.FromResult<IChatClient>(new SilentChat()) : throw new StrategyBudgetExhaustedException(feature);
    }

    private sealed class SilentChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
