using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Retrieval;

/// <summary>What a strategy needs of its host or its datasets (L01, section 3.1).</summary>
[Flags]
public enum StrategyRequirements
{
    /// <summary>Nothing beyond the pipeline.</summary>
    None = 0,

    /// <summary>A compiled knowledge graph of the datasets.</summary>
    Graph = 1,

    /// <summary>The graph's communities with their reports.</summary>
    Communities = 2,

    /// <summary>A model that grades passages.</summary>
    GraderModel = 4,

    /// <summary>An agentic retriever supplied by the host.</summary>
    HostRetriever = 8,

    /// <summary>Datasets whose rows are projected to a table.</summary>
    RowProjection = 16,

    /// <summary>A web search provider; the strategy runs without one, and does less.</summary>
    WebSearch = 32,
}

/// <summary>What a retrieval strategy is and needs (L01, section 3.1).</summary>
/// <param name="Id">Its identifier, which templates and requests name, such as <c>hybrid</c>.</param>
/// <param name="DisplayName">Its name for people.</param>
public sealed record StrategyDescriptor(string Id, string DisplayName)
{
    /// <summary>What it does.</summary>
    public string? Description { get; init; }

    /// <summary>The schema of its own section of a retrieval template, such as <c>corrective: { maxRounds }</c>.</summary>
    public JsonSchemaDocument SettingsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>What it needs of the host and the datasets.</summary>
    public StrategyRequirements Requires { get; init; }

    /// <summary>Whether it may return the answer itself, as an agentic retriever may.</summary>
    public bool ProducesAnswer { get; init; }
}

/// <summary>
/// A retrieval request once resolved (L01, section 4.1): the strategy, the narrowed settings, the datasets in scope
/// (a template's fallback datasets among them) and the strategy's own settings.
/// </summary>
/// <param name="Request">The request as the caller sent it.</param>
/// <param name="Strategy">The strategy.</param>
/// <param name="Settings">The settings after the template and the request's narrowing.</param>
/// <param name="Datasets">The datasets the retrieval may read.</param>
public sealed record ResolvedRetrieval(RetrievalRequest Request, string Strategy, RetrievalSettings Settings, IReadOnlyList<DatasetId> Datasets)
{
    /// <summary>The retrieval template's identity, <c>sha256:…</c>, when one was used.</summary>
    public string? TemplateIdentity { get; init; }

    /// <summary>The strategy's own section, or an empty object.</summary>
    public JsonElement StrategySettings { get; init; } = JsonElement.Parse("{}");

    /// <summary>The template's answer section, for the answer service; null without one.</summary>
    public JsonElement? Answer { get; init; }

    /// <summary>The datasets a strategy may widen to after its first run, a subset of <see cref="Datasets"/>.</summary>
    public IReadOnlyList<DatasetId> FallbackDatasets { get; init; } = [];
}

/// <summary>
/// What a strategy may spend (L01, section 3.1): model calls and tokens, counted down as the services a strategy calls
/// use them. Shared by the calls of one retrieval.
/// </summary>
public sealed class StrategyBudget
{
    private int _modelCalls;
    private long _tokens;

    /// <summary>A budget of so many model calls and tokens.</summary>
    public StrategyBudget(int modelCalls, long tokens)
    {
        _modelCalls = modelCalls;
        _tokens = tokens;
    }

    /// <summary>The model calls left.</summary>
    public int ModelCalls => Volatile.Read(ref _modelCalls);

    /// <summary>The tokens left.</summary>
    public long Tokens => Interlocked.Read(ref _tokens);

    /// <summary>Whether anything is left to spend.</summary>
    public bool Exhausted => ModelCalls <= 0 || Tokens <= 0;

    /// <summary>Takes one model call; false, and nothing taken, when none is left.</summary>
    public bool TryTakeCall()
    {
        while (true)
        {
            var left = Volatile.Read(ref _modelCalls);
            if (left <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _modelCalls, left - 1, left) == left)
            {
                return true;
            }
        }
    }

    /// <summary>Counts the tokens a call used.</summary>
    public void Spend(long tokens) => Interlocked.Add(ref _tokens, -Math.Max(0, tokens));
}

/// <summary>A chat client for a feature of a strategy, counted against its budget (L01, section 3.1).</summary>
public interface IStrategyModels
{
    /// <summary>A chat client for the feature, such as <c>retrieval.grade</c>, on the target given or the deployment's default.</summary>
    /// <param name="feature">The feature the use is counted under.</param>
    /// <param name="target">A model target, or null for the default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken);
}

/// <summary>What one run of the pipeline found (L08, section 2).</summary>
/// <param name="Chunks">The page of results, best first.</param>
/// <param name="Documents">The documents of every ranked result.</param>
/// <param name="Total">How many results passed the threshold within the candidate window.</param>
public sealed record PipelineResult(IReadOnlyList<RankedChunk> Chunks, IReadOnlyList<DocumentAggregate> Documents, int Total)
{
    /// <summary>The datasets' embedding model, for citation attribution.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>The query as analysed.</summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>What each step did.</summary>
    public IReadOnlyList<RetrievalTraceStep> Trace { get; init; } = [];

    /// <summary>Whether documents' access lists narrowed the results.</summary>
    public bool AccessApplied { get; init; }
}

/// <summary>A run of the pipeline a strategy asks for (L01, section 3.1).</summary>
/// <param name="Question">The question to search for, which may be a rewrite of the request's.</param>
public sealed record PipelineRequest(string Question)
{
    /// <summary>The conversation before the question.</summary>
    public IReadOnlyList<RetrievalTurn> History { get; init; } = [];

    /// <summary>Settings for this run; null for the resolved request's.</summary>
    public RetrievalSettings? Settings { get; init; }

    /// <summary>The kinds of chunk to search; null for the settings'.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>A filter joined to the scope's by <c>and</c>: it can only narrow.</summary>
    public Filter? ExtraFilter { get; init; }

    /// <summary>A subset of the resolved request's datasets; null for all but its fallback datasets.</summary>
    public IReadOnlyList<DatasetId>? Datasets { get; init; }
}

/// <summary>
/// The pipeline as a service (L08, section 2): the only way a strategy reaches the index. The scope, access and
/// generation steps always run, a strategy cannot add a dataset, and its filter can only narrow.
/// </summary>
public interface IRetrievalPipeline
{
    /// <summary>Runs the pipeline for the request.</summary>
    /// <param name="request">The run.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken);
}

/// <summary>What a strategy is handed (L01, section 3.1).</summary>
public sealed class StrategyContext
{
    /// <summary>The resolved request.</summary>
    public required ResolvedRetrieval Request { get; init; }

    /// <summary>Who the retrieval is for.</summary>
    public required KnowledgePrincipal Principal { get; init; }

    /// <summary>The strategy's own section of the template, or the request's strategy settings.</summary>
    public required JsonElement Settings { get; init; }

    /// <summary>When the retrieval must have answered by.</summary>
    public required DateTimeOffset Deadline { get; init; }

    /// <summary>What the strategy may spend.</summary>
    public required StrategyBudget Budget { get; init; }

    /// <summary>The pipeline.</summary>
    public required IRetrievalPipeline Pipeline { get; init; }

    /// <summary>Chat clients within the budget.</summary>
    public required IStrategyModels Models { get; init; }

    /// <summary>Notes the strategy adds to the trace, such as a round it ran.</summary>
    public System.Collections.ObjectModel.Collection<RetrievalTraceStep> Trace { get; } = [];

    /// <summary>The web search provider, when one is loaded.</summary>
    public IWebSearchProvider? WebSearch { get; init; }

    /// <summary>The host's services, for what a strategy of this release reaches through a contract of its own.</summary>
    public IServiceProvider? Services { get; init; }
}

/// <summary>
/// A form of retrieval (L01, section 3.1; L08): <c>hybrid</c>, <c>graph</c>, <c>corrective</c>, <c>agentic</c> and others.
/// Each answers a resolved request through the pipeline as a service.
/// </summary>
public interface IRetrievalStrategy
{
    /// <summary>What the strategy is and needs.</summary>
    StrategyDescriptor Descriptor { get; }

    /// <summary>Answers the request.</summary>
    /// <param name="context">The request and what the strategy may use.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken);
}

/// <summary>The error codes of strategies (L08, section 1).</summary>
public static class StrategyErrorCodes
{
    /// <summary>No strategy of that identifier is registered.</summary>
    public const string Unknown = "strategy.unknown";

    /// <summary>The strategy needs what this host does not give.</summary>
    public const string Unavailable = "strategy.unavailable";

    /// <summary>A request widened what its template allows.</summary>
    public const string TemplateWidened = "retrieval.template_widened";
}

/// <summary>
/// A strategy asked for a model call past its budget (L01, section 3.1). A strategy catches it and answers with what it has,
/// marked partial at the bound <c>model-calls</c>.
/// </summary>
public sealed class StrategyBudgetExhaustedException : Exception
{
    /// <summary>The budget is spent.</summary>
    public StrategyBudgetExhaustedException()
        : base("The retrieval's model budget is spent.")
    {
    }

    /// <summary>The budget is spent, and the feature was not called.</summary>
    public StrategyBudgetExhaustedException(string feature)
        : base($"The retrieval's model budget is spent; '{feature}' was not called.")
    {
    }

    /// <summary>The budget is spent, with the failure that found it.</summary>
    public StrategyBudgetExhaustedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
