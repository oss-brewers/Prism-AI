using PrismRag.Abstractions.Models;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using PrismRag.AI.Context;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Infrastructure.Api;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Conversations.Application;

/// <summary>A search checked and ready to run: the app, the query, the page and the features to generate.</summary>
/// <param name="App">The search app.</param>
/// <param name="Query">What to look for.</param>
/// <param name="Documents">The documents the results are confined to; none for every document.</param>
/// <param name="Page">The page, from 1.</param>
/// <param name="PageSize">How many results a page holds.</param>
/// <param name="Features">The features to generate.</param>
internal sealed record SearchPlan(SearchApp App, string Query, IReadOnlyList<PrismRag.SharedKernel.Ids.DocumentId>? Documents, int Page, int PageSize, SearchFeatures Features);

/// <summary>
/// A search of a search app (design document 06, section 16; FR-SRCH-001…003): the retrieval pipeline with the app's
/// settings, its page of results grouped by document with their highlights; then, on the first page and each as a section
/// of its own, the summary of the top results streamed and cited, five related searches, and a mind map of the query and
/// the results' headings. A generated section that fails is reported and the next goes on.
/// </summary>
internal sealed partial class SearchService(IRetrievalService retrieval, IPlatformModelResolver models, ICitationService citations, ILogger<SearchService> logger)
{
    /// <summary>The longest query.</summary>
    public const int MaximumQueryLength = 2000;

    /// <summary>The most results a page holds.</summary>
    public const int MaximumPageSize = 50;

    /// <summary>The most results the summary is written from.</summary>
    public const int SummarySources = 8;

    /// <summary>How many related searches a search gives.</summary>
    public const int RelatedCount = 5;

    /// <summary>The deepest level of a mind map below its root.</summary>
    public const int MindMapDepth = 3;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private const string SummaryInstruction =
        "You answer a search from the passages below, briefly, in the language of the search. Use only what the passages say, and cite each statement with [ID:n], n the number of its passage. If the passages do not answer the search, say so.";

    private const string RelatedInstruction =
        "Suggest five searches a person who searched for the text below might make next, each different from it and from one another, each at most twelve words. Answer with JSON only: {\"queries\": [\"…\", …]}.";

    private const string MindMapInstruction =
        "Draw a mind map of the search below and of the topics of its results, whose headings are listed. The root is the search; under it the main topics, and under each its subtopics, at most three levels deep and at most seven children to a node, each label a few words. Answer with JSON only: {\"label\": \"…\", \"children\": [{\"label\": \"…\", \"children\": […]}]}.";

    /// <summary>The search checked against the app, or the problems of the request.</summary>
    public static Result<SearchPlan> Plan(SearchApp app, SearchQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var query = request.Query?.Trim() ?? string.Empty;
        if (query.Length is 0 or > MaximumQueryLength)
        {
            failures.Add(new("query", $"Say what to look for, in at most {MaximumQueryLength} characters."));
        }

        var page = request.Page ?? 1;
        if (page < 1)
        {
            failures.Add(new("page", "The first page is 1."));
        }

        var size = request.PageSize ?? app.Retrieval.TopN;
        if (size is < 1 or > MaximumPageSize)
        {
            failures.Add(new("pageSize", $"A page holds 1 to {MaximumPageSize} results."));
        }

        var asked = request.Features ?? app.Features;
        if ((asked.Summary && !app.Features.Summary) || (asked.Related && !app.Features.Related) || (asked.MindMap && !app.Features.MindMap))
        {
            failures.Add(new("features", "Ask only for the features the search app has on."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, SearchAppErrors.Invalid);
        }

        // The generated sections are written once, for the first page.
        return new SearchPlan(app, query, request.Documents is { Count: > 0 } documents ? documents : null, page, size, page == 1 ? asked : new SearchFeatures());
    }

    /// <summary>The search's events as server-sent events, numbered from 1.</summary>
    public async IAsyncEnumerable<ServerSentEvent> StreamAsync(SearchPlan plan, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<(string Type, SearchEvent Data)>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var running = Task.Run(async () =>
        {
            try
            {
                await RunAsync(plan, (type, data) => channel.Writer.WriteAsync((type, data), cancellationToken), cancellationToken).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                channel.Writer.TryComplete(failure);
            }
        }, CancellationToken.None);

        var sequence = 0;
        await foreach (var (type, data) in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return new ServerSentEvent((++sequence).ToString(System.Globalization.CultureInfo.InvariantCulture), type, JsonSerializer.Serialize(data, _json));
        }

        await running.ConfigureAwait(false);
    }

    /// <summary>Runs the search, telling each event as it comes; a retrieval that fails ends it with a failed <c>results</c> section.</summary>
    public async Task RunAsync(SearchPlan plan, Func<string, SearchEvent, ValueTask> emit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(emit);
        var app = plan.App;
        var settings = app.Retrieval with { Highlight = true, TopN = Math.Min(plan.PageSize, app.Retrieval.RerankCandidates) };
        var found = await retrieval.RetrieveAsync(new RetrievalRequest(plan.Query, app.Datasets)
        {
            Documents = plan.Documents,
            Settings = settings,
            Offset = (plan.Page - 1) * plan.PageSize,
        }, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            await emit(SearchEvents.SectionFailed, new SearchEvent { Section = "results", Code = found.Error.Code, Detail = found.Error.Message }).ConfigureAwait(false);
            await emit(SearchEvents.Done, new SearchEvent()).ConfigureAwait(false);
            return;
        }

        var chunks = found.Value.Chunks;
        await emit(SearchEvents.Results, new SearchEvent
        {
            Documents = Group(chunks),
            AllDocuments = [.. found.Value.Documents.Select(document => new SearchDocumentDto(document.Document, document.Name, document.Dataset, document.Hits, document.BestScore, []))],
            Total = found.Value.Total,
            Page = plan.Page,
        }).ConfigureAwait(false);

        if (plan.Features.Any && chunks.Count > 0)
        {
            var model = ModelRef.Parse(app.ChatModel!);
            if (plan.Features.Summary)
            {
                await SectionAsync("summary", () => SummaryAsync(app, model, plan.Query, chunks, emit, cancellationToken), emit, cancellationToken).ConfigureAwait(false);
            }

            if (plan.Features.Related)
            {
                await SectionAsync("related", () => RelatedAsync(app, model, plan.Query, emit, cancellationToken), emit, cancellationToken).ConfigureAwait(false);
            }

            if (plan.Features.MindMap)
            {
                await SectionAsync("mindmap", () => MindMapAsync(app, model, plan.Query, chunks, emit, cancellationToken), emit, cancellationToken).ConfigureAwait(false);
            }
        }

        await emit(SearchEvents.Done, new SearchEvent()).ConfigureAwait(false);
    }

    /// <summary>The results of a page grouped by document, the documents in the order of their best result.</summary>
    public static IReadOnlyList<SearchDocumentDto> Group(IReadOnlyList<RankedChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return [.. chunks.GroupBy(chunk => chunk.Document)
            .Select(group => new SearchDocumentDto(group.Key, group.First().DocumentName, group.First().Dataset, group.Count(), group.Max(chunk => chunk.Relevance), [.. group.Select(Hit)]))];
    }

    /// <summary>The related searches of an answer: distinct, none the query itself, at most five.</summary>
    public static IReadOnlyList<string> Related(string? answer, string query)
    {
        if (Json(answer) is not { } root || !root.TryGetProperty("queries", out var queries) || queries.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("The model gave no related searches.");
        }

        return [.. queries.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim())
            .Where(item => item.Length > 0 && !string.Equals(item, query, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(RelatedCount)];
    }

    /// <summary>The mind map of an answer, its root the query, at most three levels below it.</summary>
    public static MindMapNodeDto MindMap(string? answer, string query)
    {
        if (Json(answer) is not { } root || root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The model gave no mind map.");
        }

        return new MindMapNodeDto(query, Children(root, 1));

        static IReadOnlyList<MindMapNodeDto> Children(JsonElement node, int depth) =>
            depth > MindMapDepth || !node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array
                ? []
                : [.. children.EnumerateArray()
                    .Where(child => child.ValueKind == JsonValueKind.Object && child.TryGetProperty("label", out var label) && label.ValueKind == JsonValueKind.String && label.GetString()!.Trim().Length > 0)
                    .Take(7)
                    .Select(child => new MindMapNodeDto(child.GetProperty("label").GetString()!.Trim(), Children(child, depth + 1)))];
    }

    private static SearchHitDto Hit(RankedChunk chunk) =>
        new(chunk.Id, chunk.Document, chunk.DocumentName, chunk.Dataset, chunk.Text, chunk.HighlightedText, chunk.Pages, chunk.Positions, chunk.Relevance);

    // A section that fails is told as failed; the search goes on.
    private async Task SectionAsync(string section, Func<Task> run, Func<string, SearchEvent, ValueTask> emit, CancellationToken cancellationToken)
    {
        try
        {
            await run().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogSectionFailed(logger, section, failure);
            var code = failure is ModelResolutionException resolution ? resolution.Error.Code : "search.section_failed";
            await emit(SearchEvents.SectionFailed, new SearchEvent { Section = section, Code = code, Detail = $"The {section} could not be written." }).ConfigureAwait(false);
        }
    }

    private async Task SummaryAsync(SearchApp app, ModelRef model, string query, IReadOnlyList<RankedChunk> chunks, Func<string, SearchEvent, ValueTask> emit, CancellationToken cancellationToken)
    {
        var sources = chunks.Take(SummarySources).Select((chunk, index) => KnowledgeContextProvider.Source(index + 1, chunk)).ToList();
        var client = await models.GetChatClientAsync(model, new ModelUse("search.summary", app.Id.ToString()), cancellationToken).ConfigureAwait(false);
        List<ChatMessage> messages =
        [
            new(ChatRole.System, SummaryInstruction + "\n\n" + KnowledgeFormatter.Knowledge(sources)),
            new(ChatRole.User, query),
        ];
        var text = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(messages, new ChatOptions { Temperature = (float)app.Temperature }, cancellationToken).ConfigureAwait(false))
        {
            if (update.Text is { Length: > 0 } piece)
            {
                text.Append(piece);
                await emit(SearchEvents.SummaryDelta, new SearchEvent { Text = piece }).ConfigureAwait(false);
            }
        }

        var cited = await citations.AttributeAsync(text.ToString(), sources, new CitationOptions { Similarity = false }, cancellationToken).ConfigureAwait(false);
        await emit(SearchEvents.SummaryCompleted, new SearchEvent { Text = citations.RenderInline(cited), Citations = cited.Citations, Sources = cited.Sources }).ConfigureAwait(false);
    }

    private async Task RelatedAsync(SearchApp app, ModelRef model, string query, Func<string, SearchEvent, ValueTask> emit, CancellationToken cancellationToken)
    {
        var client = await models.GetChatClientAsync(model, new ModelUse("search.related", app.Id.ToString()), cancellationToken).ConfigureAwait(false);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.System, RelatedInstruction), new ChatMessage(ChatRole.User, query)],
            new ChatOptions { Temperature = (float)app.Temperature, ResponseFormat = ChatResponseFormat.Json }, cancellationToken).ConfigureAwait(false);
        await emit(SearchEvents.Related, new SearchEvent { Queries = Related(response.Text, query) }).ConfigureAwait(false);
    }

    private async Task MindMapAsync(SearchApp app, ModelRef model, string query, IReadOnlyList<RankedChunk> chunks, Func<string, SearchEvent, ValueTask> emit, CancellationToken cancellationToken)
    {
        var headings = chunks.Select(chunk => chunk.HeadingPath.Count > 0 ? $"{chunk.DocumentName}: {string.Join(" > ", chunk.HeadingPath)}" : chunk.DocumentName)
            .Distinct(StringComparer.Ordinal).Take(40);
        var client = await models.GetChatClientAsync(model, new ModelUse("search.mindmap", app.Id.ToString()), cancellationToken).ConfigureAwait(false);
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, MindMapInstruction), new ChatMessage(ChatRole.User, $"Search: {query}\n\nHeadings:\n- {string.Join("\n- ", headings)}")],
            new ChatOptions { Temperature = (float)app.Temperature, ResponseFormat = ChatResponseFormat.Json }, cancellationToken).ConfigureAwait(false);
        await emit(SearchEvents.MindMap, new SearchEvent { MindMap = MindMap(response.Text, query) }).ConfigureAwait(false);
    }

    // The JSON object in an answer, which may wrap it in a code fence; null when there is none.
    private static JsonElement? Json(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }

        var start = answer.IndexOf('{', StringComparison.Ordinal);
        var end = answer.LastIndexOf('}', StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(answer[start..(end + 1)]);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Section} of a search could not be written.")]
    private static partial void LogSectionFailed(ILogger logger, string section, Exception failure);
}
