using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Strategies;

/// <summary>
/// <c>agentic</c> (L08, section 6; C5.7): the question handed to the host's agentic retriever, with the datasets in scope
/// after the read rule, the effort level and the deadline; its passages become the response's, and its answer, when it gave
/// one, the response's answer, whose markers the answer service checks. Prism-RAG builds no agent: without a retriever in
/// the host the strategy is unavailable, with the reason.
/// </summary>
public sealed class AgenticStrategy : IRetrievalStrategy
{
    /// <summary>The strategy's identifier.</summary>
    public const string Id = "agentic";

    /// <summary>The effort levels, from the least to the most (L08, section 6).</summary>
    public static IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high", "ultra"];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public StrategyDescriptor Descriptor { get; } = new(Id, "Agentic")
    {
        Description = "Hands the question to the host's agent, which searches, reads and navigates the datasets with the retrieval tools until it has what it needs.",
        Requires = StrategyRequirements.HostRetriever,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "effort":{"enum":["low","medium","high","ultra"],"default":"medium","description":"The limits of the agent's run: model calls, tool calls, tokens and time"},
              "webSearch":{"type":"boolean","default":false,"description":"Whether the agent may search the web"},
              "answer":{"type":"boolean","default":false,"description":"Whether the agent answers as well as finding passages"}
            },"additionalProperties":true}
            """),
    };

    /// <inheritdoc />
    public async Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services?.GetService(typeof(IAgenticRetriever)) is not IAgenticRetriever retriever)
        {
            return Error.Conflict(StrategyErrorCodes.Unavailable, "strategy: 'agentic' needs an agentic retriever from its host, and none is registered in this deployment.");
        }

        var settings = context.Settings.ValueKind == JsonValueKind.Object ? context.Settings.Deserialize<AgenticSettings>(_json) ?? new AgenticSettings() : new AgenticSettings();
        var request = context.Request.Request;
        var result = await retriever.RetrieveAsync(new AgenticRequest(request.Question, context.Principal, context.Request.Datasets)
        {
            History = request.History ?? [],
            Effort = Efforts.Contains(settings.Effort, StringComparer.Ordinal) ? settings.Effort! : "medium",
            WantAnswer = settings.Answer,
            AllowWebSearch = settings.WebSearch,
            Deadline = context.Deadline,
        }, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var read = result.Value.Read;
        context.Trace.Add(new RetrievalTraceStep("agentic", 2100, 0, read.Count, [$"agentic retriever: {read.Count} passages read, effort {settings.Effort ?? "medium"}{(result.Value.Answer is null ? string.Empty : ", with an answer")}"]));
        var documents = read.Where(chunk => !chunk.Document.IsEmpty).GroupBy(chunk => chunk.Document)
            .Select(group => new DocumentAggregate(group.Key, group.First().DocumentName, group.First().Dataset, group.Count(), group.Max(chunk => chunk.Relevance)))
            .OrderByDescending(document => document.BestScore).ToList();
        return new RetrievalResponse(read, documents, read.Count, result.Value.Trace)
        {
            Completeness = result.Value.Completeness,
            Answer = string.IsNullOrWhiteSpace(result.Value.Answer) ? null : result.Value.Answer,
        };
    }

    /// <summary>The strategy's settings (L08, section 6).</summary>
    internal sealed record AgenticSettings
    {
        public string? Effort { get; init; } = "medium";

        public bool WebSearch { get; init; }

        public bool Answer { get; init; }
    }
}
