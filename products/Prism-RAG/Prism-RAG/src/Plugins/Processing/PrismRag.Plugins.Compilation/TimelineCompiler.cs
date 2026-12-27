using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>The timeline prompt (design document 05, section 13.2).</summary>
public static class TimelinePrompts
{
    /// <summary>The dated events of the numbered passages, as JSON.</summary>
    public const string Events = """
        List the dated events the numbered passages below report: what happened, the date as the passage writes it, and that passage's number. Leave out an event whose date the passage does not give.
        {{ rules }}
        Answer with only a JSON object such as {"events": [{"date": "12 March 2021", "event": "The plant opened.", "passage": 1}]}.

        Passages:
        {{ passages }}
        """;
}

/// <summary>
/// The timeline of a document (design document 05, section 13.2; FR-KC-014). Map: the dated events of its chunks, a
/// batch at a time. Normalise: each date to an ISO range with its granularity by the <see cref="DateNormalizer"/>; an
/// event whose date does not normalise is dropped with a warning. Reduce: events on the same date that say the same are
/// one, with the chunks of each; then all in chronological order. Each event is an artifact with its date and its place
/// in the order.
/// </summary>
public sealed class TimelineCompiler : IKnowledgeCompiler
{
    /// <summary>The extraction template the compiler runs where the host gives extraction (C4.8).</summary>
    public const string EventsTemplate = "builtin/timeline-events@1";

    /// <summary>The code of the warning for an event whose date is not one the normaliser reads.</summary>
    public const string UndatedWarning = "compilation.event-undated";

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.timeline",
        DisplayName = "Timeline",
        ArtifactKind = "timeline",
        Scope = CompilationScope.Document,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "batch":{"type":"integer","minimum":1,"maximum":100,"default":20,"title":"Chunks per call"},
              "prompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The event prompt, with {{ passages }} and {{ rules }}"},
              "globalRules":{"type":"string"}
            },"additionalProperties":false}
            """)),
    };

    /// <inheritdoc />
    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var chunks = await CompilerCalls.ChunksAsync(context, cancellationToken).ConfigureAwait(false);
        if (chunks.Count == 0)
        {
            return new CompilationOutcome(0);
        }

        var chat = CompilerCalls.Chat(context, "timeline");
        var batch = CompilerCalls.Number(context.Settings, "batch", 20, 1, 100);
        var prompt = CompilerCalls.Prompt(context.Settings, "prompt", TimelinePrompts.Events);
        var warnings = new List<StageWarning>();
        var events = new List<Event>();
        // A prompt of the dataset's own wins over the extraction template, which runs where the host gives one (C4.8).
        var extraction = CompilerCalls.Text(context.Settings, "prompt") is null ? context.Extraction : null;
        foreach (var part in chunks.OrderBy(chunk => chunk.Ordinal).Chunk(batch))
        {
            var found = new List<(JsonElement Item, IReadOnlyList<string> Sources)>();
            if (extraction is not null)
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["rules"] = CompilerCalls.Text(context.Settings, "globalRules") ?? string.Empty };
                foreach (var answer in await extraction.ExtractAsync(EventsTemplate, part, values, null, cancellationToken).ConfigureAwait(false) ?? [])
                {
                    found.AddRange(Events(answer.Value).Select(item => (item, answer.Sources)));
                }
            }
            else
            {
                var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["passages"] = CompilerCalls.Passages(part.Select(CompilerCalls.TextOf)) });
                if (await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false) is { } json && json.TryGetProperty("events", out var listed) && listed.ValueKind == JsonValueKind.Array)
                {
                    found.AddRange(Events(json).Select(item => (item, (IReadOnlyList<string>)[])));
                }
            }

            if (found.Count == 0)
            {
                warnings.Add(new StageWarning(CompilerCalls.MalformedWarning, "The model gave no events for a group of passages."));
                continue;
            }

            foreach (var (item, sources) in found)
            {
                var text = Text(item, "event") is { Length: > 0 } named ? named : Text(item, "title");
                var passage = item.TryGetProperty("passage", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var index) ? index : 0;
                var chunk = Text(item, "chunk");
                IReadOnlyList<string> cited = passage >= 1 && passage <= part.Length ? [part[passage - 1].Id]
                    : chunk.Length > 0 && part.Any(candidate => candidate.Id == chunk) ? [chunk]
                    : sources;
                if (text.Length == 0 || cited.Count == 0)
                {
                    continue;
                }

                var (date, written) = DateOf(item);
                if (date is null)
                {
                    warnings.Add(new StageWarning(UndatedWarning, $"An event was left out: its date, \"{written}\", is not one the timeline reads."));
                    continue;
                }

                if (events.Find(other => other.Date == date && EntityResolver.Normalise(other.Text) == EntityResolver.Normalise(text)) is { } same)
                {
                    same.Sources.AddRange(cited.Where(chunk => !same.Sources.Contains(chunk)));
                }
                else
                {
                    events.Add(new Event(date, written, text, [.. cited]));
                }
            }
        }

        var ordered = events.OrderBy(item => item.Date, NormalisedDate.Chronological).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var item = ordered[index];
            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = "event/" + CompilerCalls.KeyOf(item.Date.Iso + "|" + EntityResolver.Normalise(item.Text)),
                Title = $"{item.Date.Iso}: {(item.Text.Length <= 120 ? item.Text : item.Text[..120] + "…")}",
                Body = item.Text,
                SourceChunkIds = item.Sources,
                Fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["date"] = item.Date.Iso,
                    ["start"] = item.Date.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["end"] = item.Date.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["granularity"] = item.Date.Granularity.ToString().ToUpperInvariant(),
                    ["written"] = item.Written,
                    ["order"] = index.ToString("D6", CultureInfo.InvariantCulture),
                },
            }, cancellationToken).ConfigureAwait(false);
        }

        return new CompilationOutcome(ordered.Count, 0, warnings);
    }

    private static IEnumerable<JsonElement> Events(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty("events", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : [];

    // The date as written, or as the template's dates.normalise@1 mapping left it: from, to and granularity.
    private static (NormalisedDate? Date, string Written) DateOf(JsonElement item)
    {
        if (item.TryGetProperty("date", out var value) && value.ValueKind == JsonValueKind.Object)
        {
            var from = Text(value, "from");
            var to = Text(value, "to");
            if (DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                && DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
                && Enum.TryParse<DateGranularity>(Text(value, "granularity"), ignoreCase: true, out var granularity))
            {
                var date = new NormalisedDate(start, end, granularity);
                return (date, date.Iso);
            }

            return (null, from);
        }

        var written = Text(item, "date");
        return (DateNormalizer.Normalise(written), written);
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    private sealed record Event(NormalisedDate Date, string Written, string Text, List<string> Sources);
}
