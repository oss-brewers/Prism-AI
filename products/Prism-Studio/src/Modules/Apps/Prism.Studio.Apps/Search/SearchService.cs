using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Search;

/// <summary>A search app's settings (design 06, section 7.5): which of its layer's retrieval templates it searches with (the first when none is named),
/// how many results a page holds, the optional sections of its page, and the model its related searches and mind map are written by.</summary>
public sealed record SearchSettings
{
    /// <summary>The most results a page holds.</summary>
    public const int MaximumPageSize = 50;

    /// <summary>The name of the layer's retrieval template the app searches with; the layer's first when null.</summary>
    public string? Retrieval { get; init; }

    /// <summary>How many results a page holds, 1 to 50.</summary>
    public int PageSize { get; init; } = 10;

    /// <summary>Whether the first page has a summary of its results, written and cited by Prism-RAG.</summary>
    public bool Summary { get; init; } = true;

    /// <summary>Whether the first page suggests related searches.</summary>
    public bool Related { get; init; } = true;

    /// <summary>Whether the first page has a mind map of the query and its results.</summary>
    public bool MindMap { get; init; } = true;

    /// <summary>The model of the related searches and the mind map, as the model plane resolves a target.</summary>
    public string Model { get; init; } = "default:chat";

    /// <summary>The settings of an app, with the defaults for what it leaves out.</summary>
    public static SearchSettings Of(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var s = app.Settings;
        if (s.ValueKind != JsonValueKind.Object)
        {
            return new SearchSettings();
        }

        return new SearchSettings
        {
            Retrieval = Text(s, "retrieval"),
            PageSize = s.TryGetProperty("pageSize", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt32(out var n) ? Math.Clamp(n, 1, MaximumPageSize) : 10,
            Summary = Flag(s, "summary", true),
            Related = Flag(s, "related", true),
            MindMap = Flag(s, "mindMap", true),
            Model = Text(s, "model") ?? "default:chat",
        };

        static string? Text(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } t ? t : null;

        static bool Flag(JsonElement e, string p, bool fallback) => e.TryGetProperty(p, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
    }
}

/// <summary>A context layer's version, as a search app searches it: its binding, its retrieval templates by name with the reference that pins each,
/// and its datasets.</summary>
/// <param name="Binding">The context binding.</param>
/// <param name="Retrievals">The retrieval templates, in the order they were stored: name and pinned reference.</param>
/// <param name="Datasets">The datasets, by Prism-RAG's identifiers.</param>
public sealed record SearchLayer(string Binding, IReadOnlyList<(string Name, string Reference)> Retrievals, IReadOnlyList<string> Datasets)
{
    /// <summary>The reference of the template a search uses: the one named, or the first; null when the layer has none.</summary>
    public string? Retrieval(string? name) =>
        (name is null ? (Retrievals.Count > 0 ? Retrievals[0] : default) : Retrievals.FirstOrDefault(r => r.Name == name)) is { Reference: { } reference } ? reference : null;

    /// <summary>A layer from a version's <c>artefacts</c> (T10.4: binding, templates and datasets); null when they are another kind's list.</summary>
    public static SearchLayer? Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("binding", out var binding) || binding.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var retrievals = new List<(string, string)>();
        if (root.TryGetProperty("templates", out var templates) && templates.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in templates.EnumerateArray())
            {
                if (Text(t, "kind") == "retrieval" && Text(t, "name") is { } name && Text(t, "identity") is { } identity)
                {
                    retrievals.Add((name, new TemplateIdentity("retrieval", name, identity).Reference));
                }
            }
        }

        var datasets = root.TryGetProperty("datasets", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Value.GetString()!).Order(StringComparer.Ordinal).ToList()
            : [];
        return new SearchLayer(binding.GetString()!, retrievals, datasets);

        static string? Text(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}

/// <summary>Reads the version of a context layer that a search app's live version names.</summary>
public interface ISearchLayers
{
    /// <summary>The layer at a version of its design; null when the design has no such version or it is not a context layer's.</summary>
    ValueTask<SearchLayer?> ReadAsync(WorkspaceId workspace, Guid design, int version, CancellationToken ct);
}

/// <summary>The versions of context layers in Studio's schema (<c>design_versions.artefacts</c>).</summary>
public sealed class PostgreSqlSearchLayers(StudioDataSource source) : ISearchLayers
{
    /// <inheritdoc />
    public async ValueTask<SearchLayer?> ReadAsync(WorkspaceId workspace, Guid design, int version, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT artefacts::text FROM prism_studio.design_versions WHERE design_id = @design AND number = @number");
        read.Parameters.AddWithValue("design", design);
        read.Parameters.AddWithValue("number", version);
        return await read.ExecuteScalarAsync(ct) is string json ? SearchLayer.Read(json) : null;
    }
}

/// <summary>A search app opened for a caller: the app, its layer at the live version, the template, who retrieval is made as, and its settings.</summary>
/// <param name="App">The app.</param>
/// <param name="Layer">Its layer at the live version.</param>
/// <param name="Retrieval">The pinned retrieval template the app searches with; the strategy's defaults when null.</param>
/// <param name="By">Who retrieval is made as: a member as a reader whose grants Prism-RAG applies, or the app for a visitor or a key.</param>
/// <param name="Settings">The app's settings.</param>
public sealed record SearchOpened(App App, SearchLayer Layer, string? Retrieval, Principal By, SearchSettings Settings);

/// <summary>
/// A search of a search app (T10.6; L07, section 11; design 06, section 7.5): no run. The results, a page of <c>POST /retrieval</c> with the app's
/// retrieval template, grouped by document, come first; on the first page each optional section follows as its own part of the stream: the summary
/// from <c>POST /answers</c>, streamed and cited by Prism-RAG with the same template; the related searches and the mind map, each one model call
/// through the model plane (features <c>studio.search.related</c> and <c>studio.search.mindmap</c>). A section that fails is told as failed and the next
/// goes on. Retrieval is made as the member, or as the app for a visitor or a key, and always within the app's layer.
/// </summary>
public sealed partial class SearchService(IAppStore apps, ISearchLayers layers, IContextPlane? contextPlane = null, IModelPlane? models = null, IPermissionService? permissions = null,
    ILogger<SearchService>? logger = null)
{
    // A host without a context layer registers no context plane, or the null one: either way a search app is not installed there.
    private readonly IContextPlane plane = contextPlane ?? NullContextPlane.Instance;

    /// <summary>The longest query.</summary>
    public const int MaximumQueryLength = 2000;

    /// <summary>The most results the summary is written from.</summary>
    public const int SummarySources = 8;

    /// <summary>How many related searches a search gives.</summary>
    public const int RelatedCount = 5;

    /// <summary>The deepest level of a mind map below its root.</summary>
    public const int MindMapDepth = 3;

    /// <summary>The feature of the related searches' model call.</summary>
    public const string RelatedFeature = "studio.search.related";

    /// <summary>The feature of the mind map's model call.</summary>
    public const string MindMapFeature = "studio.search.mindmap";

    private const string RelatedInstruction =
        "Suggest five searches a person who searched for the text below might make next, each different from it and from one another, each at most twelve words. Answer with JSON only: {\"queries\": [\"…\", …]}.";

    private const string MindMapInstruction =
        "Draw a mind map of the search below and of the topics of its results, whose documents and passages are listed. The root is the search; under it the main topics, and under each its subtopics, at most three levels deep and at most seven children to a node, each label a few words. Answer with JSON only: {\"label\": \"…\", \"children\": [{\"label\": \"…\", \"children\": […]}]}.";

    private readonly ILogger _logger = logger ?? NullLogger<SearchService>.Instance;

    /// <summary>The search app for a caller: refused as not found when it is not a search app, as not installed without a context layer, and as not
    /// live, disabled or forbidden as a chat app would be.</summary>
    public async Task<Result<SearchOpened>> OpenAsync(Caller caller, string app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var workspace = caller.Principal.Workspace;
        var found = Guid.TryParse(app, out var id) ? await apps.GetAsync(workspace, id, ct) : await apps.FindBySlugAsync(workspace, app ?? string.Empty, ct);
        if (found is not null && found.Kind != AppKind.Search)
        {
            // An app of another kind is not found here, with a context layer or without one.
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such search app.");
        }

        if (!plane.IsAvailable)
        {
            return StudioErrors.Create(StudioErrors.ContextNotInstalled, "This deployment has no context layer: a search app needs Prism-RAG.");
        }

        if (found is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such search app.");
        }

        var principal = await AppRunner.AuthoriseAsync(caller, found, permissions, ct);
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        if (found.Disabled)
        {
            return StudioErrors.Create(StudioErrors.AppDisabled, $"The app '{found.Slug}' is disabled.");
        }

        if (found.LiveVersion is not { } version || await layers.ReadAsync(workspace, found.DesignId, version, ct) is not { } layer)
        {
            return StudioErrors.Create(StudioErrors.AppNotLive, $"The app '{found.Slug}' has no live version.");
        }

        var settings = SearchSettings.Of(found);
        var by = principal.Value!.Kind == PrincipalKind.User
            ? new Principal(workspace, principal.Value.Subject, PrincipalKind.User).WithPermissions(RunIdentities.Reader)
            : new Principal(workspace, $"app:{found.Id}", PrincipalKind.App).WithPermissions(PermissionMap.ForApp(PermissionMap.Rag));
        return new SearchOpened(found, layer, layer.Retrieval(settings.Retrieval), by, settings);
    }

    /// <summary>The problem of a query, or null: a text of 1 to 2,000 characters and a page from 1.</summary>
    public static Error? Check(string? query, int page)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length > MaximumQueryLength)
        {
            return new Error("studio.validation", $"Say what to look for in q, in at most {MaximumQueryLength} characters.", ErrorKind.Validation)
            {
                Fields = [new FieldError("q", "invalid", $"1 to {MaximumQueryLength} characters")],
            };
        }

        return page < 1
            ? new Error("studio.validation", "The first page is 1.", ErrorKind.Validation) { Fields = [new FieldError("page", "invalid", "1 or more")] }
            : null;
    }

    /// <summary>The search's events, in order: <c>results</c>; on the first page <c>summary.delta</c> and <c>summary.completed</c>, <c>related</c>,
    /// <c>mindmap</c> for the sections the app has on, or <c>section.failed</c> for one that failed; and <c>done</c>.</summary>
    public async IAsyncEnumerable<StudioEvent> SearchAsync(SearchOpened opened, string query, int page, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var channel = Channel.CreateUnbounded<StudioEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var running = Task.Run(async () =>
        {
            try
            {
                await RunAsync(opened, query.Trim(), page, channel.Writer, ct);
                channel.Writer.TryComplete();
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                channel.Writer.TryComplete(failure);
            }
        }, CancellationToken.None);

        await foreach (var e in channel.Reader.ReadAllAsync(ct))
        {
            yield return e;
        }

        await running;
    }

    private async Task RunAsync(SearchOpened opened, string query, int page, ChannelWriter<StudioEvent> events, CancellationToken ct)
    {
        var sequence = 0;
        ValueTask Emit(string type, object data, bool transient = false) =>
            events.WriteAsync(new StudioEvent(transient ? string.Empty : (++sequence).ToString(CultureInfo.InvariantCulture), type, JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web)), ct);

        var (app, layer, template, by, settings) = opened;
        ContextRetrieval found;
        try
        {
            found = layer.Datasets.Count == 0
                ? new ContextRetrieval([])
                : await RetrieveAsync(by, layer, new ContextRetrievalRequest(query, layer.Datasets) { Template = template, TopN = settings.PageSize, Offset = (page - 1) * settings.PageSize }, ct);
        }
        catch (PlaneException failure)
        {
            await Emit("section.failed", new { section = "results", code = failure.Error.Code, detail = failure.Error.Message });
            await Emit("done", new { });
            return;
        }

        // Only the layer's datasets: a passage of another is never shown, whatever Prism-RAG answered.
        var passages = found.Passages.Where(p => layer.Datasets.Contains(p.Dataset, StringComparer.Ordinal)).ToList();
        await Emit("results", new { query, page, pageSize = settings.PageSize, documents = Group(passages) });
        if (page == 1 && passages.Count > 0)
        {
            if (settings.Summary)
            {
                await SectionAsync("summary", () => SummaryAsync(opened, query, Emit, ct), Emit, ct);
            }

            if (settings.Related)
            {
                await SectionAsync("related", () => RelatedAsync(app, settings, query, Emit, ct), Emit, ct);
            }

            if (settings.MindMap)
            {
                await SectionAsync("mindmap", () => MindMapAsync(app, settings, query, passages, Emit, ct), Emit, ct);
            }
        }

        await Emit("done", new { });
    }

    // A retrieval as the principal; one whose datasets the principal cannot all see asks each alone and keeps those it may read, best first.
    private async Task<ContextRetrieval> RetrieveAsync(Principal by, SearchLayer layer, ContextRetrievalRequest request, CancellationToken ct)
    {
        try
        {
            return await plane.RetrieveAsync(by, layer.Binding, request, ct);
        }
        catch (PlaneException failure) when (failure.Error.Code == StudioErrors.NotFound && request.Datasets.Count > 1)
        {
            var found = new List<ContextPassage>();
            foreach (var dataset in request.Datasets)
            {
                try
                {
                    found.AddRange((await plane.RetrieveAsync(by, layer.Binding, request with { Datasets = [dataset] }, ct)).Passages);
                }
                catch (PlaneException alone) when (alone.Error.Code == StudioErrors.NotFound)
                {
                    // A dataset this person may not read: left out.
                }
            }

            return new ContextRetrieval([.. found.OrderByDescending(p => p.Score).Take(request.TopN ?? int.MaxValue)]);
        }
    }

    /// <summary>The passages of a page grouped by document, the documents in the order of their best passage.</summary>
    public static IReadOnlyList<object> Group(IReadOnlyList<ContextPassage> passages)
    {
        ArgumentNullException.ThrowIfNull(passages);
        return [.. passages.GroupBy(p => (p.Dataset, p.Document)).Select(g => new
        {
            document = g.Key.Document,
            documentName = g.First().DocumentName ?? g.Key.Document,
            dataset = g.Key.Dataset,
            hits = g.Count(),
            bestScore = g.Max(p => p.Score),
            passages = g.Select(p => new { chunk = p.Chunk, text = p.Text, pages = p.Pages, positions = p.Positions, score = p.Score, url = p.Url?.ToString() }).ToList(),
        })];
    }

    /// <summary>The related searches of a model's answer: distinct, none the query itself, at most five.</summary>
    public static IReadOnlyList<string> Related(string? answer, string query)
    {
        if (Json(answer) is not { } root || !root.TryGetProperty("queries", out var queries) || queries.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("The model gave no related searches.");
        }

        return [.. queries.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!.Trim())
            .Where(i => i.Length > 0 && !string.Equals(i, query, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(RelatedCount)];
    }

    /// <summary>A node of a mind map.</summary>
    /// <param name="Label">Its label.</param>
    /// <param name="Children">Its children.</param>
    public sealed record MindMapNode(string Label, IReadOnlyList<MindMapNode> Children);

    /// <summary>The mind map of a model's answer, its root the query, at most three levels below it and seven children to a node.</summary>
    public static MindMapNode MindMap(string? answer, string query)
    {
        if (Json(answer) is not { ValueKind: JsonValueKind.Object } root)
        {
            throw new InvalidOperationException("The model gave no mind map.");
        }

        return new MindMapNode(query, Children(root, 1));

        static IReadOnlyList<MindMapNode> Children(JsonElement node, int depth) =>
            depth > MindMapDepth || !node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array
                ? []
                : [.. children.EnumerateArray()
                    .Where(c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String && l.GetString()!.Trim().Length > 0)
                    .Take(7)
                    .Select(c => new MindMapNode(c.GetProperty("label").GetString()!.Trim(), Children(c, depth + 1)))];
    }

    // A section that fails is told as failed; the search goes on.
    private async Task SectionAsync(string section, Func<Task> run, Func<string, object, bool, ValueTask> emit, CancellationToken ct)
    {
        try
        {
            await run();
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogSectionFailed(_logger, section, failure.GetType().Name);
            var code = failure is PlaneException plane ? plane.Error.Code : "studio.search.section_failed";
            await emit("section.failed", new { section, code, detail = $"The {section} could not be written." }, false);
        }
    }

    private async Task SummaryAsync(SearchOpened opened, string query, Func<string, object, bool, ValueTask> emit, CancellationToken ct)
    {
        var request = new ContextAnswerRequest(query, opened.Layer.Datasets) { Template = opened.Retrieval, TopN = SummarySources };
        await foreach (var e in plane.AnswerAsync(opened.By, opened.Layer.Binding, request, ct))
        {
            switch (e.Type)
            {
                case ContextAnswerEvents.ContentDelta when e.Text is { Length: > 0 } piece:
                    await emit("summary.delta", new { text = piece }, true);
                    break;
                case ContextAnswerEvents.Completed:
                    await emit("summary.completed", new
                    {
                        text = e.Text ?? string.Empty,
                        citations = Property(e.Data, "citations"),
                        sources = Property(e.Data, "sources"),
                    }, false);
                    return;
            }
        }
    }

    private async Task RelatedAsync(App app, SearchSettings settings, string query, Func<string, object, bool, ValueTask> emit, CancellationToken ct)
    {
        var client = await ClientAsync(app, settings, RelatedFeature, ct);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.System, RelatedInstruction), new ChatMessage(ChatRole.User, query)],
            new ChatOptions { ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = 256 }, ct);
        await emit("related", new { queries = Related(response.Text, query) }, false);
    }

    private async Task MindMapAsync(App app, SearchSettings settings, string query, IReadOnlyList<ContextPassage> passages, Func<string, object, bool, ValueTask> emit,
        CancellationToken ct)
    {
        var listed = passages.Select(p => $"{p.DocumentName ?? p.Document}: {Cut(p.Text, 160)}").Distinct(StringComparer.Ordinal).Take(40);
        var client = await ClientAsync(app, settings, MindMapFeature, ct);
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, MindMapInstruction), new ChatMessage(ChatRole.User, $"Search: {query}\n\nResults:\n- {string.Join("\n- ", listed)}")],
            new ChatOptions { ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = 1024 }, ct);
        await emit("mindmap", new { mindMap = MindMap(response.Text, query) }, false);
    }

    // The app's own principal pays for its model calls, tagged with the app (L06, section 5).
    private async Task<IChatClient> ClientAsync(App app, SearchSettings settings, string feature, CancellationToken ct) =>
        await (models ?? throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no model plane.")))
            .GetChatClientAsync(AppRunner.AppPrincipal(app), settings.Model, feature, new ModelTags { ResourceId = app.Id.ToString() }, ct);

    private static JsonElement Property(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) ? value.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length] + "…";

    // The JSON object in an answer, which may wrap it in a code fence; null when there is none.
    private static JsonElement? Json(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }

        var start = answer.IndexOf('{', StringComparison.Ordinal);
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonElement.Parse(answer[start..(end + 1)]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The {Section} of a search could not be written: {Failure}")]
    private static partial void LogSectionFailed(ILogger logger, string section, string failure);
}
