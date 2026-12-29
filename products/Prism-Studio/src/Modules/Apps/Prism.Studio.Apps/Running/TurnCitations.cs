using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Running;

/// <summary>A statement of an answer that could not be attributed to a source, or citations that could not be checked (L07, section 5).</summary>
/// <param name="Code"><c>studio.citations.unattributed</c> or <c>studio.citations.unchecked</c>.</param>
/// <param name="Message">What happened, for the person the run answers.</param>
public sealed record CitationWarning(string Code, string Message)
{
    /// <summary>Where the statement starts in the answer without markers.</summary>
    public int? Start { get; init; }

    /// <summary>Where it ends.</summary>
    public int? End { get; init; }
}

/// <summary>What the knowledge of one step retrieved: the step, what supplied the passages and their numbers.</summary>
/// <param name="Step">The step.</param>
/// <param name="Origin">The provider's key or the tool's name.</param>
/// <param name="Sources">The numbers of the passages.</param>
public sealed record RetrievalGroup(int Step, string Origin, IReadOnlyList<int> Sources);

/// <summary>The end of a turn's citations (L07, section 5): the answer without markers, its citations and sources, what could not be attributed, and
/// what each step retrieved.</summary>
/// <param name="Text">The answer without markers, which the citations' offsets count characters of.</param>
/// <param name="Citations">The citations and their sources: <c>{ "citations": [ { start, end, sources } ], "sources": [ … ] }</c>.</param>
public sealed record TurnCitation(string Text, JsonElement Citations)
{
    /// <summary>What could not be attributed or checked.</summary>
    public IReadOnlyList<CitationWarning> Warnings { get; init; } = [];

    /// <summary>What the run's knowledge retrieved, step by step.</summary>
    public IReadOnlyList<RetrievalGroup> Retrievals { get; init; } = [];
}

/// <summary>The citations of a turn (T10.5; L07, section 5). When a run's knowledge retrieved passages, Prism-RAG attributes the answer's statements to
/// them by their handles (<c>AttributeCitationsAsync</c>): the markers the model wrote, and the sentences it left unmarked by similarity. A sentence
/// that no source supports is a warning, never an invented source. When Prism-RAG cannot attribute, the markers that name a passage the run was given
/// are kept, checked here, with a warning. The result is kept for the run in this process, so that the follower and a client's stream do not ask
/// twice.</summary>
public sealed partial class TurnCitations(IRunPassages passages, IContextPlane context, IAgentPlane agents, IRunIdentities? identities = null)
{
    private const int Kept = 512;
    private readonly ConcurrentDictionary<(string Workspace, string Run), Lazy<Task<TurnCitation?>>> _turns = new();

    /// <summary>The turn's citations; null for a run that retrieved nothing or answered nothing.</summary>
    public async ValueTask<TurnCitation?> ForAsync(Principal by, RunId run, string? text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (_turns.Count > Kept)
        {
            _turns.Clear();
        }

        var turn = _turns.GetOrAdd((by.Workspace.Value, run.Value), _ => new Lazy<Task<TurnCitation?>>(() => AttributeAsync(by, run, text, CancellationToken.None)));
        try
        {
            return await turn.Value.WaitAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _turns.TryRemove((by.Workspace.Value, run.Value), out _);
            throw;
        }
    }

    private async Task<TurnCitation?> AttributeAsync(Principal by, RunId run, string text, CancellationToken ct)
    {
        var retrieved = await passages.ListAsync(by.Workspace, run, ct);
        if (retrieved.Count == 0)
        {
            return null;
        }

        var record = await agents.GetRunRecordAsync(by, run, ct);
        var sources = record?.Sources ?? [];
        var retrievals = sources.GroupBy(s => (s.Step, Origin: s.Origin ?? "knowledge"))
            .Select(g => new RetrievalGroup(g.Key.Step, g.Key.Origin, [.. g.Select(s => s.Number).Order()]))
            .ToList();
        var numbers = retrieved.Select(p => p.Number).ToHashSet();
        var binding = retrieved[0].Binding;
        var principal = identities is not null && await identities.FindAsync(by.Workspace, run, ct) is { } identity ? identity.Principal : by;
        try
        {
            var handles = retrieved.Where(p => p.Binding == binding && p.Ref is not null)
                .Select(p => JsonSerializer.SerializeToElement(new { id = p.Number, @ref = p.Ref }))
                .ToList();
            var cited = await context.AttributeCitationsAsync(principal, binding, new CitationRequest(Markers().Replace(text, m => numbers.Contains(Number(m)) ? $"[ID:{Number(m)}]" : m.Value), handles), ct);
            var plain = cited.Text ?? Strip(text, numbers);
            var spans = cited.Citations.ValueKind == JsonValueKind.Array ? cited.Citations : JsonSerializer.SerializeToElement(Array.Empty<object>());
            var given = Sources(cited.Sources, sources, binding);
            return new TurnCitation(plain, JsonSerializer.SerializeToElement(new { citations = spans, sources = given }))
            {
                Warnings = Unattributed(plain, spans),
                Retrievals = retrievals,
            };
        }
        catch (PlaneException failure)
        {
            // Prism-RAG could not attribute: the markers that name a passage the run was given stand, each over its sentence, and nothing else.
            var (plain, spans) = Local(text, numbers);
            var given = new JsonArray([.. sources.Where(s => numbers.Contains(s.Number)).Select(s => (JsonNode?)Source(s, binding))]);
            return new TurnCitation(plain, JsonSerializer.SerializeToElement(new { citations = spans, sources = given }))
            {
                Warnings = [new CitationWarning("studio.citations.unchecked", $"The citations could not be checked against the documents ({failure.Error.Code}); only the passages the answer names are shown.")],
                Retrievals = retrievals,
            };
        }
    }

    // Prism-RAG's sources, with what the run's record knows of each by number where Prism-RAG left it out, and the binding the viewer opens it through.
    private static JsonArray Sources(JsonElement cited, IReadOnlyList<AgentSourceRecord> known, string binding)
    {
        var result = new JsonArray();
        if (cited.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var source in cited.EnumerateArray())
        {
            if (JsonNode.Parse(source.GetRawText()) is not JsonObject node)
            {
                continue;
            }

            node.Remove("ref");
            node["binding"] = binding;
            if (node["id"]?.GetValue<JsonElement>() is { ValueKind: JsonValueKind.Number } id && known.FirstOrDefault(k => k.Number == id.GetInt32()) is { } record)
            {
                node["documentName"] ??= record.DocumentName ?? record.Document;
                node["document"] ??= record.Document;
                node["dataset"] ??= record.Dataset;
                node["chunkId"] ??= record.Chunk;
                if (node["pages"] is not JsonArray { Count: > 0 })
                {
                    node["pages"] = new JsonArray([.. record.Pages.Select(p => (JsonNode)p)]);
                }
            }

            result.Add(node);
        }

        return result;
    }

    private static JsonObject Source(AgentSourceRecord s, string binding) => new()
    {
        ["id"] = s.Number,
        ["kind"] = "corpus",
        ["chunkId"] = s.Chunk,
        ["document"] = s.Document,
        ["documentName"] = s.DocumentName ?? s.Document,
        ["dataset"] = s.Dataset,
        ["pages"] = new JsonArray([.. s.Pages.Select(p => (JsonNode)p)]),
        ["positions"] = s.Positions is { } positions ? JsonNode.Parse(positions.GetRawText()) : null,
        ["score"] = s.Score,
        ["binding"] = binding,
    };

    // Each sentence of the answer that no citation covers, as a warning: a statement the documents were not shown to support.
    internal static IReadOnlyList<CitationWarning> Unattributed(string text, JsonElement spans)
    {
        var covered = spans.ValueKind == JsonValueKind.Array
            ? spans.EnumerateArray().Select(s => (Start: Int(s, "start"), End: Int(s, "end"))).ToList()
            : [];
        var warnings = new List<CitationWarning>();
        foreach (Match sentence in Sentences().Matches(text))
        {
            var start = sentence.Index;
            var end = sentence.Index + sentence.Length;
            if (sentence.Value.Count(char.IsLetter) < 12 || covered.Any(c => c.Start < end && c.End > start))
            {
                continue;
            }

            warnings.Add(new CitationWarning("studio.citations.unattributed", "A statement of the answer could not be attributed to a source.") { Start = start, End = end });
        }

        return warnings;
    }

    // The answer without the markers of passages the run was given, and a citation for each over its sentence up to the marker.
    internal static (string Text, JsonArray Spans) Local(string text, IReadOnlySet<int> numbers)
    {
        var plain = new StringBuilder();
        var cites = new List<(int End, int Number)>();
        var last = 0;
        foreach (Match marker in Spaced().Matches(text))
        {
            plain.Append(text, last, marker.Index - last);
            last = marker.Index + marker.Length;
            var number = Number(marker);
            if (numbers.Contains(number))
            {
                cites.Add((plain.Length, number));
            }
            else
            {
                plain.Append(marker.Value);
            }
        }

        plain.Append(text, last, text.Length - last);
        var result = plain.ToString();
        var spans = new JsonArray();
        foreach (var group in cites.GroupBy(c => c.End))
        {
            var end = group.Key;
            var stop = end < 2 ? -1 : result.LastIndexOfAny(['.', '!', '?', '\n'], end - 2);
            var begin = stop + 1;
            while (begin < end && char.IsWhiteSpace(result[begin]))
            {
                begin++;
            }

            if (end > begin)
            {
                spans.Add(new JsonObject { ["start"] = begin, ["end"] = end, ["sources"] = new JsonArray([.. group.Select(c => (JsonNode)c.Number).Distinct()]) });
            }
        }

        return (result, spans);
    }

    internal static string Strip(string text, IReadOnlySet<int> numbers) =>
        Spaced().Replace(text, m => numbers.Contains(Number(m)) ? string.Empty : m.Value);

    private static int Number(Match marker) => int.Parse(marker.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    // A marker the model writes, [n], or the form Prism-RAG reads, [ID:n].
    [GeneratedRegex(@"\[(?:ID:)?(\d{1,4})\]")]
    private static partial Regex Markers();

    // A marker with the spaces before it, which go with it.
    [GeneratedRegex(@"[ \t]*\[(?:ID:)?(\d{1,4})\]")]
    private static partial Regex Spaced();

    [GeneratedRegex(@"[^.!?\n]+[.!?]?")]
    private static partial Regex Sentences();
}
