using System.Globalization;
using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>A context layer's draft over one document (the sample pane): each stage of the route the document takes, in order.</summary>
/// <param name="Document">The sample's name.</param>
/// <param name="Stages">The stages, in the order they ran; a failed stage is the last that ran.</param>
public sealed record DraftSampleView(string Document, IReadOnlyList<DraftSampleStageView> Stages)
{
    /// <summary>The ingestion template tried, as the draft compiles to it.</summary>
    public string? Template { get; init; }

    /// <summary>The node of the route the sample took.</summary>
    public string? Route { get; init; }
}

/// <summary>One stage's result, for the canvas to show on its node.</summary>
/// <param name="NodeId">The stage's node; the route's when no node of the draft is the stage.</param>
/// <param name="Stage">The stage's place in the order of stages, 1 for parse to 7 for index; 0 for one Studio does not know.</param>
/// <param name="Label">The stage's name.</param>
/// <param name="Summary">What it counted, or why it failed.</param>
/// <param name="Items">What it made: the parsed blocks, the chunks, the extracted items, the findings of validation functions; at most 50.</param>
public sealed record DraftSampleStageView(string NodeId, string Stage, string Label, string Summary, IReadOnlyList<string> Items)
{
    /// <summary><c>succeeded</c>, <c>failed</c> or <c>skipped</c>.</summary>
    public string Status { get; init; } = "succeeded";

    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }

    /// <summary>How long it took.</summary>
    public long DurationMs { get; init; }

    /// <summary>What it warned of.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The body of <c>POST …/draft:try-retrieval</c>: a question, the strategy node to try (the first when none is named), and another to try
/// beside it on the same question.</summary>
/// <param name="Question">The question.</param>
public sealed record TryRetrievalBody(string? Question)
{
    /// <summary>The <c>strategy</c> node whose retrieval template is tried; the first in node id order when null.</summary>
    public string? Node { get; init; }

    /// <summary>A second <c>strategy</c> node, tried side by side on the same question.</summary>
    public string? Compare { get; init; }
}

/// <summary>Retrieval templates of a draft tried on one question.</summary>
/// <param name="Question">The question.</param>
/// <param name="Trials">One for each template tried, in the order asked.</param>
public sealed record RetrievalTrialsView(string Question, IReadOnlyList<RetrievalTrialView> Trials);

/// <summary>One retrieval template tried: what each of its steps did.</summary>
/// <param name="NodeId">The strategy node.</param>
/// <param name="Template">The template's name.</param>
/// <param name="Steps">Its steps, with the passages found and the trace.</param>
public sealed record RetrievalTrialView(string NodeId, string Template, IReadOnlyList<RetrievalStepView> Steps);

/// <summary>A step of a retrieval trial.</summary>
/// <param name="Stage">The step.</param>
/// <param name="Status"><c>succeeded</c>, <c>failed</c> or <c>skipped</c>.</param>
/// <param name="Output">What it gave: the passages, the trace.</param>
public sealed record RetrievalStepView(string Stage, string Status, JsonElement Output)
{
    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }

    /// <summary>How long it took.</summary>
    public long DurationMs { get; init; }
}

/// <summary>A context layer's draft tried before it is published (T10.3; design 08, section 2.2): a sample document through the ingestion template
/// of the route it takes, and a question through a retrieval template, each by <see cref="IContextPlane.TestTemplateAsync"/>. Prism-RAG keeps nothing
/// of a trial. A caller who may run the design's tests may try it; without Prism-RAG it is <c>studio.context.not_installed</c>.</summary>
public sealed class ContextTrials(StudioDataSource source, IWorkspaceContext context, SolutionService solutions, INodeCatalogueProvider nodes, IEnumerable<IContextPlane> planes)
{
    /// <summary>The largest sample, as the client's drop zone allows.</summary>
    public const long MaxSampleBytes = 50L * 1024 * 1024;

    private const int MaxItems = 50;
    private const int MaxItemLength = 500;

    private static readonly IReadOnlyDictionary<string, string> MediaTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".html"] = "text/html",
        [".htm"] = "text/html",
    };

    private readonly IContextPlane? _plane = planes.FirstOrDefault(p => p.IsAvailable);

    /// <summary>True when the deployment has Prism-RAG to try a draft in.</summary>
    public bool Installed => _plane is not null;

    /// <summary>What a trial answers without Prism-RAG.</summary>
    public static Error NotInstalled { get; } = StudioErrors.Create(StudioErrors.ContextNotInstalled, "A context layer is tried in Prism-RAG, which this deployment does not have.");

    /// <summary>The draft's ingestion template for the route a sample takes, tried on it: the route of <paramref name="node"/> (the route, one of
    /// its stages, or a dataset with no route) when named, otherwise the first route of the first dataset whose media types take the sample.</summary>
    public async Task<Result<DraftSampleView>> SampleAsync(string solution, string design, string fileName, string? mediaType, ReadOnlyMemory<byte> content, string? node,
        CancellationToken ct)
    {
        var layer = await LayerAsync(solution, design, ct);
        if (!layer.IsSuccess)
        {
            return layer.Error;
        }

        var (compiled, binding) = layer.Value;
        var type = mediaType is { Length: > 0 } given && given != "application/octet-stream" ? given
            : MediaTypes.GetValueOrDefault(Path.GetExtension(fileName)) ?? "application/octet-stream";
        var plan = compiled.Plan;
        var ingestion = Enumerable.Range(0, plan.Templates.Count).Where(i => plan.Templates[i].Kind == "ingestion").ToList();
        int? chosen;
        if (node is { Length: > 0 })
        {
            chosen = ingestion.Cast<int?>().FirstOrDefault(i => compiled.Origins.Any(o => o.Template == i && o.NodeId == node));
            if (chosen is null)
            {
                return Field("node", $"The node '{node}' is on no route of the draft.");
            }
        }
        else
        {
            var ordered = plan.Pins.SelectMany(p => p.Templates).Select(n => ingestion.Cast<int?>().FirstOrDefault(i => plan.Templates[i!.Value].Name == n)).OfType<int>()
                .Concat(ingestion).Distinct().ToList();
            chosen = ordered.Cast<int?>().FirstOrDefault(i => Takes(plan.Templates[i!.Value].Body, type)) ?? ordered.Cast<int?>().FirstOrDefault();
            if (chosen is null)
            {
                return Field("node", "The draft has no route to try a document on.");
            }
        }

        var template = plan.Templates[chosen.Value];
        var route = compiled.Origins.First(o => o.Template == chosen.Value && o.TemplatePointer.Length == 0).NodeId;

        // An extract stage names its extraction templates, which Prism-RAG resolves among the published ones: those this draft defines itself
        // are not published yet. The route is tried without them, and each is tried on the sample beside it, its extract stage put in its place.
        var drafted = plan.Templates.Where(t => t.Kind == "extraction").ToDictionary(t => t.Name, StringComparer.Ordinal);
        var (tried, own) = WithoutDraftedExtractions(template, drafted);
        IReadOnlyList<StageResult> results;
        try
        {
            var principal = context.RequirePrincipal();
            var result = await _plane!.TestTemplateAsync(principal, binding, new TemplateTestRequest(tried)
            {
                SampleContent = content,
                SampleName = fileName,
                SampleMediaType = type,
            }, ct);
            var all = result.Stages.ToList();
            foreach (var name in own)
            {
                all.Add(await ExtractionStageAsync(principal, binding, drafted[name], fileName, type, content, ct));
            }

            results = [.. all.Select((stage, i) => (stage, i)).OrderBy(x => ContextCompiler.StageOrder(x.stage.Stage) is var at && at > 0 ? at : int.MaxValue).ThenBy(x => x.i).Select(x => x.stage)];
        }
        catch (PlaneException exception)
        {
            return exception.Error;
        }

        var stages = results.Select(stage =>
        {
            var at = ContextCompiler.StageOrder(stage.Stage);
            var stageNode = compiled.Origins.FirstOrDefault(o => o.Template == chosen.Value && o.TemplatePointer == "/stages/" + stage.Stage)?.NodeId ?? route;
            var label = nodes.Catalogue.Find(stage.Stage, CanvasKind.Context)?.DisplayName ?? stage.Stage;
            return new DraftSampleStageView(stageNode, at.ToString(CultureInfo.InvariantCulture), label, Summary(stage), Items(stage.Output))
            {
                Status = stage.Error is null ? stage.Status : "failed",
                Error = stage.Error,
                DurationMs = stage.DurationMs,
                Warnings = stage.Warnings,
            };
        }).ToList();
        return new DraftSampleView(fileName, stages) { Template = template.Name, Route = route };
    }

    /// <summary>The draft's retrieval templates tried on a question, against the datasets each names, or the layer's when it names none.</summary>
    public async Task<Result<RetrievalTrialsView>> TryRetrievalAsync(string solution, string design, TryRetrievalBody? body, CancellationToken ct)
    {
        if (_plane is null)
        {
            return NotInstalled;
        }

        if (body?.Question is not { } question || string.IsNullOrWhiteSpace(question))
        {
            return Field("question", "Ask a question.");
        }

        var layer = await LayerAsync(solution, design, ct);
        if (!layer.IsSuccess)
        {
            return layer.Error;
        }

        var (compiled, binding) = layer.Value;
        var plan = compiled.Plan;
        var retrieval = Enumerable.Range(0, plan.Templates.Count).Where(i => plan.Templates[i].Kind == "retrieval")
            .Select(i => (Index: i, Node: compiled.Origins.First(o => o.Template == i && o.TemplatePointer.Length == 0).NodeId)).ToList();
        if (retrieval.Count == 0)
        {
            return Field("node", "The draft has no strategy to try.");
        }

        var asked = new List<(int Index, string Node)>();
        foreach (var (name, wanted) in new[] { ("node", body.Node), ("compare", body.Compare) })
        {
            if (wanted is null)
            {
                continue;
            }

            if (retrieval.FirstOrDefault(r => r.Node == wanted) is not { Node: not null } found)
            {
                return Field(name, $"The node '{wanted}' is no strategy of the draft.");
            }

            asked.Add(found);
        }

        if (body.Node is null)
        {
            asked.Insert(0, retrieval[0]);
        }

        var datasets = plan.Datasets.Select(d => d.Existing ?? d.Name).ToList();
        var trials = new List<RetrievalTrialView>();
        foreach (var (index, node) in asked.Distinct())
        {
            var template = plan.Templates[index];
            TemplateTestResult result;
            try
            {
                result = await _plane!.TestTemplateAsync(context.RequirePrincipal(), binding, new TemplateTestRequest(template)
                {
                    SampleText = question,
                    Datasets = template.Body.TryGetProperty("datasets", out _) ? [] : datasets,
                }, ct);
            }
            catch (PlaneException exception)
            {
                return exception.Error;
            }

            trials.Add(new RetrievalTrialView(node, template.Name, [.. result.Stages.Select(s => new RetrievalStepView(s.Stage, s.Error is null ? s.Status : "failed", s.Output)
            {
                Error = s.Error,
                DurationMs = s.DurationMs,
            })]));
        }

        return new RetrievalTrialsView(question, trials);
    }

    // The draft of a context layer the caller may try, compiled, with its binding.
    private async Task<Result<(ContextCompilation Compiled, string Binding)>> LayerAsync(string solution, string design, CancellationToken ct)
    {
        if (_plane is null)
        {
            return NotInstalled;
        }

        var found = await solutions.FindDesignAsync(solution, design, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        if (found.Value.Kind != CanvasKind.Context)
        {
            return Field("design", "Only a context layer is tried on a sample or a question.");
        }

        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        if (await DraftService.ReadAsync(tx, found.Value.Id, forUpdate: false, ct) is not { } draft)
        {
            return SolutionService.NotFound();
        }

        var reading = CanvasReader.Read(draft.Document);
        if (!reading.IsReadable)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, reading.Problem.Message);
        }

        var compiled = ContextCompiler.Draft(reading.Document, found.Value.Slug);
        return compiled.Plan.Binding.Length == 0 ? Field("settings.binding", "The context layer names no binding.") : (compiled, compiled.Plan.Binding);
    }

    // Whether a template's match takes a document of a media type, as far as the media type tells: a match of a path or metadata is not judged here.
    /// <summary>The ingestion template without the extraction templates of this draft its extract stage names, and those names in order.</summary>
    private static (TemplateDocument Tried, IReadOnlyList<string> Own) WithoutDraftedExtractions(TemplateDocument template, Dictionary<string, TemplateDocument> drafted)
    {
        if (drafted.Count == 0 || System.Text.Json.Nodes.JsonNode.Parse(template.Body.GetRawText()) is not System.Text.Json.Nodes.JsonObject body
            || body["stages"] is not System.Text.Json.Nodes.JsonObject stages || stages["extract"] is not System.Text.Json.Nodes.JsonArray extract)
        {
            return (template, []);
        }

        var own = extract.Select(e => e?.GetValueKind() == JsonValueKind.String ? e.GetValue<string>() : null).OfType<string>().Where(drafted.ContainsKey).ToList();
        if (own.Count == 0)
        {
            return (template, []);
        }

        foreach (var item in extract.Where(e => e?.GetValueKind() == JsonValueKind.String && own.Contains(e.GetValue<string>())).ToList())
        {
            extract.Remove(item);
        }

        if (extract.Count == 0)
        {
            stages.Remove("extract");
        }

        return (template with { Body = JsonSerializer.SerializeToElement(body) }, own);
    }

    /// <summary>A draft's extraction template tried on the sample, as the extract stage of the route. Prism-RAG tries an extraction template on a
    /// text alone: on another file the stage is skipped, and runs on it once the layer is published.</summary>
    private async Task<StageResult> ExtractionStageAsync(Principal principal, string binding, TemplateDocument extraction, string fileName, string type,
        ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        if (!type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            return new StageResult("extract", default)
            {
                Status = "skipped",
                Warnings = [$"The extraction '{extraction.Name}' is tried on a text sample before it is published; on {fileName} it runs once the layer is published."],
            };
        }

        var tried = await _plane!.TestTemplateAsync(principal, binding, new TemplateTestRequest(extraction)
        {
            SampleContent = content,
            SampleName = fileName,
            SampleMediaType = type,
        }, ct);
        return tried.Stages.LastOrDefault(s => s.Stage == "extract")
            ?? new StageResult("extract", default) { Status = "skipped", Warnings = [$"The extraction '{extraction.Name}' gave no extract stage."] };
    }

    private static bool Takes(JsonElement template, string mediaType)
    {
        if (!template.TryGetProperty("match", out var match) || match.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        if (match.TryGetProperty("path", out _) || match.TryGetProperty("metadata", out _))
        {
            return false;
        }

        return !match.TryGetProperty("mediaTypes", out var types) || (types.ValueKind == JsonValueKind.Array && types.EnumerateArray().Any(t =>
            t.ValueKind == JsonValueKind.String && t.GetString() is { } pattern
            && (pattern.EndsWith("/*", StringComparison.Ordinal) ? mediaType.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) : string.Equals(pattern, mediaType, StringComparison.OrdinalIgnoreCase))));
    }

    private static string Summary(StageResult stage) =>
        stage.Error ?? (stage.Counters.Count == 0 ? stage.Status : string.Join(", ", stage.Counters.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Value} {c.Key}"))));

    // What a stage made, as lines: each item of its blocks, chunks, items and findings, as its text where it has one.
    private static List<string> Items(JsonElement output)
    {
        var items = new List<string>();
        if (output.ValueKind != JsonValueKind.Object)
        {
            return items;
        }

        foreach (var part in new[] { "blocks", "chunks", "items", "findings" })
        {
            if (!output.TryGetProperty(part, out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (items.Count == MaxItems)
                {
                    return items;
                }

                var text = item.ValueKind switch
                {
                    JsonValueKind.String => item.GetString()!,
                    JsonValueKind.Object when item.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String => t.GetString()!,
                    JsonValueKind.Object when item.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString()!,
                    JsonValueKind.Object when item.TryGetProperty("value", out var v) => v.GetRawText(),
                    _ => item.GetRawText(),
                };
                items.Add(text.Length <= MaxItemLength ? text : text[..MaxItemLength] + "…");
            }
        }

        return items;
    }

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}
