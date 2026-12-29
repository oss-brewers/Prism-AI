using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Apps;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>A case in the form of <c>PrismAI.Agents.Evaluation</c> (design 09, section 1.4): its identifier within its set, what the user says, the
/// conversation before it, its tags, and what is expected of its run, kept as the component writes it.</summary>
/// <param name="Key">The case's identifier, unique within its set: the component's <c>id</c>.</param>
/// <param name="Input">What the user says.</param>
public sealed record EvaluationCaseForm(string Key, string Input)
{
    /// <summary>The conversation before the input, oldest first.</summary>
    public IReadOnlyList<EvaluationTurn> History { get; init; } = [];

    /// <summary>Tags that group cases.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>What the run is expected to do, as the component's <c>expect</c> object; null when nothing is said, which expects the run to complete.</summary>
    public JsonElement? Expect { get; init; }
}

/// <summary>A set in the form of <c>PrismAI.Agents.Evaluation</c>: its name, the agent it names, the model-graded evaluators it asks for, its cases.</summary>
/// <param name="Name">The set's name.</param>
/// <param name="Cases">The cases, in order.</param>
public sealed record EvaluationSetForm(string Name, IReadOnlyList<EvaluationCaseForm> Cases)
{
    /// <summary>The agent the files name; null when they name none.</summary>
    public string? Agent { get; init; }

    /// <summary>The model-graded evaluators the set asks for, by name.</summary>
    public IReadOnlyList<string> Graders { get; init; } = [];
}

/// <summary>
/// Reads and writes the component's files (<c>PrismAI.Agents.Evaluation</c>'s <c>EvaluationSet</c>): a <c>.json</c> file holds a set
/// (<c>{"name", "agent", "graders", "cases"}</c>) or an array of cases; a <c>.jsonl</c> file one case on each line. A case is
/// <c>{"id", "input", "history", "tags", "expect"}</c>, and its expectations <c>status</c>, <c>endReason</c>, <c>tools</c> (<c>called</c>,
/// <c>notCalled</c>, <c>order</c>), <c>output</c> (<c>equals</c>, <c>contains</c>, <c>matches</c>, <c>schema</c>), <c>citations</c>
/// (<c>required</c>, <c>sources</c>), <c>maxCost</c>, <c>maxSteps</c> and <c>maxTokens</c>. A key that is none of these is an error, as the component
/// makes it, so that a misspelt expectation never passes unchecked. Studio's package may not reference the component's (design 01, rule 4): the form
/// is mirrored here, and a test reads what is written here with the component's own reader.
/// </summary>
public static class EvaluationForms
{
    /// <summary>The model-graded evaluators a set may name: the component's quality graders.</summary>
    public static IReadOnlyList<string> Graders { get; } = ["coherence", "fluency", "relevance"];

    /// <summary>The component's run statuses.</summary>
    public static IReadOnlyList<string> Statuses { get; } = ["Pending", "Running", "WaitingForApproval", "WaitingForInput", "Suspended", "Completed", "Failed", "Cancelled"];

    /// <summary>The component's end reasons.</summary>
    public static IReadOnlyList<string> EndReasons { get; } =
    [
        "Completed", "StepLimit", "TokenBudget", "CostBudget", "TimeLimit", "LoopDetected", "ModelFailed", "ToolFailed", "GuardrailBlocked", "OutputInvalid",
        "HookVetoed", "KnowledgeUnavailable", "QuotaExhausted", "AgentVersionUnavailable", "ApprovalExpired", "HostFailed", "Cancelled",
    ];

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads a set from the text of a file: a set or an array of cases as JSON, or one case as JSON on each line.</summary>
    /// <param name="name">The set's name, where the text gives none.</param>
    /// <param name="text">The text.</param>
    /// <exception cref="InvalidDataException">The text is not a valid set; the message names the line or case and the key.</exception>
    public static EvaluationSetForm Parse(string name, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') && IsJsonLines(text))
        {
            var cases = new List<EvaluationCaseForm>();
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                var where = string.Create(CultureInfo.InvariantCulture, $"line {i + 1}");
                using var document = Document(line, where);
                cases.Add(ReadCase(document.RootElement, where));
            }

            return Create(name, cases, null, []);
        }

        using var root = Document(text, "the set");
        switch (root.RootElement.ValueKind)
        {
            case JsonValueKind.Array:
                return Create(name, [.. root.RootElement.EnumerateArray().Select((c, i) => ReadCase(c, Where(i)))], null, []);
            case JsonValueKind.Object when root.RootElement.TryGetProperty("cases", out _) || !root.RootElement.TryGetProperty("id", out _):
                var set = root.RootElement;
                Known(set, "the set", "name", "agent", "graders", "cases");
                var cases = set.TryGetProperty("cases", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select((c, i) => ReadCase(c, Where(i))).ToList()
                    : throw new InvalidDataException("A set has 'cases', an array of cases.");
                return Create(OptionalString(set, "name", "the set") ?? name, cases, OptionalString(set, "agent", "the set"), Strings(set, "graders", "the set"));
            case JsonValueKind.Object:
                return Create(name, [ReadCase(root.RootElement, "line 1")], null, []);
            default:
                throw new InvalidDataException("An evaluation set is a JSON object, an array of cases, or one case on each line.");
        }
    }

    /// <summary>Reads one case from its JSON.</summary>
    /// <exception cref="InvalidDataException">The case is not valid.</exception>
    public static EvaluationCaseForm ParseCase(JsonElement element) => ReadCase(element, "the case");

    /// <summary>Checks an <c>expect</c> object, and gives it back as the component reads it.</summary>
    /// <exception cref="InvalidDataException">The object is not valid.</exception>
    public static JsonElement CheckExpect(JsonElement expect)
    {
        _ = Expectations.Read(expect, "expect");
        return expect.Clone();
    }

    /// <summary>The cases as JSON Lines, one case on each line, in order: what the component's reader reads back unchanged.</summary>
    public static string WriteJsonLines(IEnumerable<EvaluationCaseForm> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var text = new StringBuilder();
        foreach (var item in cases)
        {
            text.Append(WriteCase(item)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The set as one JSON object, with its name, its agent, its graders and its cases.</summary>
    public static string WriteJson(EvaluationSetForm set)
    {
        ArgumentNullException.ThrowIfNull(set);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions with { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", set.Name);
            if (set.Agent is { } agent)
            {
                writer.WriteString("agent", agent);
            }

            if (set.Graders.Count > 0)
            {
                writer.WriteStartArray("graders");
                foreach (var grader in set.Graders)
                {
                    writer.WriteStringValue(grader);
                }

                writer.WriteEndArray();
            }

            writer.WriteStartArray("cases");
            foreach (var item in set.Cases)
            {
                WriteCase(writer, item);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>One case as one line of JSON.</summary>
    public static string WriteCase(EvaluationCaseForm item)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteCase(writer, item);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteCase(Utf8JsonWriter writer, EvaluationCaseForm item)
    {
        writer.WriteStartObject();
        writer.WriteString("id", item.Key);
        writer.WriteString("input", item.Input);
        if (item.History.Count > 0)
        {
            writer.WriteStartArray("history");
            foreach (var turn in item.History)
            {
                writer.WriteStartObject();
                writer.WriteString("role", turn.Role);
                writer.WriteString("text", turn.Text);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (item.Tags.Count > 0)
        {
            writer.WriteStartArray("tags");
            foreach (var tag in item.Tags)
            {
                writer.WriteStringValue(tag);
            }

            writer.WriteEndArray();
        }

        if (item.Expect is { ValueKind: JsonValueKind.Object } expect)
        {
            writer.WritePropertyName("expect");
            expect.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    private static EvaluationSetForm Create(string name, List<EvaluationCaseForm> cases, string? agent, IReadOnlyList<string> graders)
    {
        if (cases.GroupBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new InvalidDataException($"The set '{name}' has two cases with the identifier '{duplicate.Key}'.");
        }

        var named = graders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (named.FirstOrDefault(g => !Graders.Contains(g, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new InvalidDataException($"The set '{name}' names the grader '{unknown}', which is not one of {string.Join(", ", Graders)}.");
        }

        return new EvaluationSetForm(name, cases) { Agent = string.IsNullOrWhiteSpace(agent) ? null : agent, Graders = named };
    }

    private static string Where(int index) => string.Create(CultureInfo.InvariantCulture, $"case {index + 1}");

    // A text of several lines that each hold a JSON object is a .jsonl file whatever its name.
    private static bool IsJsonLines(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return lines.Count > 1 && lines.All(l => l.StartsWith('{') && l.EndsWith('}'));
    }

    private static JsonDocument Document(string text, string where)
    {
        try
        {
            return JsonDocument.Parse(text, DocumentOptions);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{where}: not valid JSON: {e.Message}", e);
        }
    }

    private static EvaluationCaseForm ReadCase(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: a case is a JSON object.");
        }

        Known(element, where, "id", "input", "history", "tags", "expect");
        var id = OptionalString(element, "id", where) is { Length: > 0 } text ? text : throw new InvalidDataException($"{where}: a case has an 'id'.");
        if (id.Length > 200)
        {
            throw new InvalidDataException($"{where}: a case's 'id' has at most 200 characters.");
        }

        where = $"{where} ('{id}')";
        var input = OptionalString(element, "input", where) ?? throw new InvalidDataException($"{where}: a case has an 'input', what the user says.");
        var history = new List<EvaluationTurn>();
        if (element.TryGetProperty("history", out var turns))
        {
            if (turns.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"{where}: 'history' is an array of messages.");
            }

            foreach (var turn in turns.EnumerateArray())
            {
                Known(turn, where + " history", "role", "text");
                var role = OptionalString(turn, "role", where);
                if (role is not ("user" or "assistant" or "system"))
                {
                    throw new InvalidDataException($"{where}: a message of 'history' has the role 'user', 'assistant' or 'system', not '{role}'.");
                }

                history.Add(new EvaluationTurn(role, OptionalString(turn, "text", where) ?? throw new InvalidDataException($"{where}: a message of 'history' has a 'text'.")));
            }
        }

        JsonElement? expect = null;
        if (element.TryGetProperty("expect", out var given))
        {
            _ = Expectations.Read(given, where + " expect");
            expect = given.Clone();
        }

        return new EvaluationCaseForm(id, input) { History = history, Tags = Strings(element, "tags", where), Expect = expect };
    }

    internal static void Known(JsonElement element, string where, params string[] keys)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: a JSON object is expected.");
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!keys.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"{where}: '{property.Name}' is not a key here; the keys are {string.Join(", ", keys)}.");
            }
        }
    }

    internal static string? OptionalString(JsonElement element, string key, string where) =>
        !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString() : throw new InvalidDataException($"{where}: '{key}' is a string.");

    internal static string[] Strings(JsonElement element, string key, string where)
    {
        if (!element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
            ? [.. value.EnumerateArray().Select(v => v.GetString()!)]
            : throw new InvalidDataException($"{where}: '{key}' is an array of strings.");
    }

    internal static decimal? Number(JsonElement element, string key, string where) =>
        !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) && number >= 0
                ? number
                : throw new InvalidDataException($"{where}: '{key}' is a number of at least zero.");

    // A member of one of the component's enumerations by its name, without regard to case, '_' or '-'.
    internal static string Member(IReadOnlyList<string> members, string text, string key, string where)
    {
        var bare = text.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return members.FirstOrDefault(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{where}: '{key}' is one of {string.Join(", ", members)}, not '{text}'.");
    }

    internal static void CheckPattern(string pattern, string where)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            throw new InvalidDataException($"{where}.output: 'matches' is not a valid regular expression: {e.Message}", e);
        }
    }
}

/// <summary>What a case expects of its run, read from the component's <c>expect</c> object. Each rule reads its own part and checks nothing when the
/// part is not given; with neither a status nor an end reason, the run is expected to complete.</summary>
public sealed record Expectations
{
    /// <summary>The run's status, as one of the component's.</summary>
    public string? Status { get; init; }

    /// <summary>Why the run ends, as one of the component's end reasons.</summary>
    public string? EndReason { get; init; }

    /// <summary>Tools the run must call.</summary>
    public IReadOnlyList<string> ToolsCalled { get; init; } = [];

    /// <summary>Tools the run must not call.</summary>
    public IReadOnlyList<string> ToolsNotCalled { get; init; } = [];

    /// <summary>Tools in the order their first calls must come; not checked when null.</summary>
    public IReadOnlyList<string>? ToolOrder { get; init; }

    /// <summary>The answer exactly, after trimming white space at its ends.</summary>
    public string? OutputEquals { get; init; }

    /// <summary>Texts the answer contains, without regard to case.</summary>
    public IReadOnlyList<string> OutputContains { get; init; } = [];

    /// <summary>A regular expression the answer matches.</summary>
    public string? OutputMatches { get; init; }

    /// <summary>A JSON schema the structured output, or the answer read as JSON, matches: a structure's fields and their values.</summary>
    public JsonElement? OutputSchema { get; init; }

    /// <summary>Whether the answer must cite at least one source.</summary>
    public bool CitationsRequired { get; init; }

    /// <summary>The sources a citation may name; when empty, a citation must name a passage of the run.</summary>
    public IReadOnlyList<string> CitedSources { get; init; } = [];

    /// <summary>The most the run may cost.</summary>
    public decimal? MaxCost { get; init; }

    /// <summary>The most steps the run may take.</summary>
    public int? MaxSteps { get; init; }

    /// <summary>The most tokens the run's model calls may use.</summary>
    public long? MaxTokens { get; init; }

    /// <summary>Whether the case says anything of the answer's citations.</summary>
    public bool ExpectsCitations => CitationsRequired || CitedSources.Count > 0;

    /// <summary>Reads an <c>expect</c> object; nothing expected when it is null.</summary>
    /// <exception cref="InvalidDataException">The object is not valid.</exception>
    public static Expectations Read(JsonElement? expect, string where = "expect")
    {
        if (expect is not { } given || given.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return new Expectations();
        }

        if (given.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: 'expect' is a JSON object.");
        }

        EvaluationForms.Known(given, where, "status", "endReason", "tools", "output", "citations", "maxCost", "maxSteps", "maxTokens");
        var result = new Expectations
        {
            Status = EvaluationForms.OptionalString(given, "status", where) is { } status ? EvaluationForms.Member(EvaluationForms.Statuses, status, "status", where) : null,
            EndReason = EvaluationForms.OptionalString(given, "endReason", where) is { } reason ? EvaluationForms.Member(EvaluationForms.EndReasons, reason, "endReason", where) : null,
            MaxCost = EvaluationForms.Number(given, "maxCost", where),
            MaxSteps = EvaluationForms.Number(given, "maxSteps", where) is { } steps ? (int)steps : null,
            MaxTokens = EvaluationForms.Number(given, "maxTokens", where) is { } tokens ? (long)tokens : null,
        };
        if (given.TryGetProperty("tools", out var tools))
        {
            EvaluationForms.Known(tools, where + ".tools", "called", "notCalled", "order");
            result = result with
            {
                ToolsCalled = EvaluationForms.Strings(tools, "called", where),
                ToolsNotCalled = EvaluationForms.Strings(tools, "notCalled", where),
                ToolOrder = tools.TryGetProperty("order", out _) ? EvaluationForms.Strings(tools, "order", where) : null,
            };
        }

        if (given.TryGetProperty("output", out var output))
        {
            EvaluationForms.Known(output, where + ".output", "equals", "contains", "matches", "schema");
            var matches = EvaluationForms.OptionalString(output, "matches", where);
            if (matches is not null)
            {
                EvaluationForms.CheckPattern(matches, where);
            }

            result = result with
            {
                OutputEquals = EvaluationForms.OptionalString(output, "equals", where),
                OutputContains = EvaluationForms.Strings(output, "contains", where),
                OutputMatches = matches,
                OutputSchema = output.TryGetProperty("schema", out var schema)
                    ? schema.ValueKind == JsonValueKind.Object ? schema.Clone() : throw new InvalidDataException($"{where}.output: 'schema' is a JSON schema, an object.")
                    : null,
            };
        }

        if (given.TryGetProperty("citations", out var citations))
        {
            EvaluationForms.Known(citations, where + ".citations", "required", "sources");
            result = result with
            {
                CitationsRequired = citations.TryGetProperty("required", out var required) && (required.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? required.GetBoolean()
                    : throw new InvalidDataException($"{where}.citations: 'required' is true or false.")),
                CitedSources = EvaluationForms.Strings(citations, "sources", where),
            };
        }

        return result;
    }
}
