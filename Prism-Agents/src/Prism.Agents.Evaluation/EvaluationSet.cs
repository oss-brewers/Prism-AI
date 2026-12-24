using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Agents.Runs;

namespace Prism.Agents.Evaluation;

/// <summary>A set of evaluation cases, as files (design 13, section 7; EVL-3): its name, the agent it evaluates where the files name one, the
/// model-graded evaluators it asks for by name, and its cases in order.</summary>
/// <remarks>
/// <para>A set is read from a <c>.json</c> file, which holds a set (<c>{"name", "agent", "graders", "cases": [...]}</c>) or an array of cases;
/// from a <c>.jsonl</c> file, one case on each line; or from a folder of such files, read in the order of their names. A case is
/// <c>{"id", "input", "history": [{"role", "text"}], "tags": [...], "expect": {...}}</c>, and its expectations are
/// <c>"status"</c>, <c>"endReason"</c>, <c>"tools": {"called", "notCalled", "order"}</c>, <c>"output": {"equals", "contains", "matches",
/// "schema"}</c>, <c>"citations": {"required", "sources"}</c>, <c>"maxCost"</c>, <c>"maxSteps"</c> and <c>"maxTokens"</c>.</para>
/// <para>A key that is not one of these is an error, as is a case without an identifier or input, or two cases with one identifier: a misspelt
/// expectation would otherwise pass unchecked.</para>
/// </remarks>
public sealed class EvaluationSet
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Creates a set.</summary>
    /// <param name="name">The set's name.</param>
    /// <param name="cases">The cases, in order, with unique identifiers.</param>
    /// <param name="agent">The agent the set evaluates; given to the runner when null.</param>
    /// <param name="graders">The model-graded evaluators the set asks for, by name (<see cref="QualityGraders.Names"/>).</param>
    /// <exception cref="ArgumentException">Two cases have one identifier, or a grader is unknown.</exception>
    public EvaluationSet(string name, IEnumerable<EvaluationCase> cases, string? agent = null, IEnumerable<string>? graders = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(cases);
        Name = name;
        Agent = string.IsNullOrWhiteSpace(agent) ? null : agent;
        Cases = [.. cases];
        if (Cases.GroupBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new ArgumentException($"The set '{name}' has two cases with the identifier '{duplicate.Key}'.", nameof(cases));
        }

        Graders = [.. (graders ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (Graders.FirstOrDefault(g => !QualityGraders.IsKnown(g)) is { } unknown)
        {
            throw new ArgumentException($"The set '{name}' names the grader '{unknown}', which is not one of {string.Join(", ", QualityGraders.Names)}.", nameof(graders));
        }
    }

    /// <summary>The set's name: the file's or folder's name, or the name the file gives.</summary>
    public string Name { get; }

    /// <summary>The agent the set evaluates; null when the files name none.</summary>
    public string? Agent { get; }

    /// <summary>The model-graded evaluators the set asks for, by name; they need a judging model.</summary>
    public IReadOnlyList<string> Graders { get; }

    /// <summary>The cases, in order.</summary>
    public IReadOnlyList<EvaluationCase> Cases { get; }

    /// <summary>The set with only the cases that carry at least one of the tags; the whole set when none is given.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The set.</returns>
    public EvaluationSet WithTags(params string[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return tags.Length == 0 ? this : new EvaluationSet(Name, Cases.Where(c => c.Tags.Any(t => tags.Contains(t, StringComparer.Ordinal))), Agent, Graders);
    }

    /// <summary>Reads a set from a file or a folder.</summary>
    /// <param name="path">A <c>.json</c> or <c>.jsonl</c> file, or a folder of them.</param>
    /// <param name="ct">Cancels the reading.</param>
    /// <returns>The set.</returns>
    /// <exception cref="FileNotFoundException">There is no such file or folder.</exception>
    /// <exception cref="InvalidDataException">A file is not a valid set; the message names the file, the case and the key.</exception>
    public static async Task<EvaluationSet> LoadAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Directory.Exists(path))
        {
            var files = Directory.EnumerateFiles(path)
                .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (files.Count == 0)
            {
                throw new InvalidDataException($"The folder '{path}' holds no .json or .jsonl file of cases.");
            }

            var parts = new List<EvaluationSet>();
            foreach (var file in files)
            {
                parts.Add(Parse(Path.GetFileNameWithoutExtension(file), file, await File.ReadAllTextAsync(file, ct)));
            }

            var agents = parts.Select(p => p.Agent).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (agents.Count > 1)
            {
                throw new InvalidDataException($"The files of '{path}' name different agents: {string.Join(", ", agents)}.");
            }

            return Create(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))), path, parts.SelectMany(p => p.Cases), agents.SingleOrDefault(),
                parts.SelectMany(p => p.Graders));
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"The evaluation set '{path}' does not exist.", path);
        }

        return Parse(Path.GetFileNameWithoutExtension(path), path, await File.ReadAllTextAsync(path, ct));
    }

    /// <summary>Reads a set from the text of a file.</summary>
    /// <param name="name">The set's name, where the text gives none.</param>
    /// <param name="text">A set or an array of cases as JSON, or one case as JSON on each line.</param>
    /// <returns>The set.</returns>
    /// <exception cref="InvalidDataException">The text is not a valid set.</exception>
    public static EvaluationSet Parse(string name, string text) => Parse(name, name, text);

    private static EvaluationSet Parse(string name, string source, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        if (source.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || (trimmed.StartsWith('{') && IsJsonLines(text)))
        {
            var cases = new List<EvaluationCase>();
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                var where = string.Create(CultureInfo.InvariantCulture, $"{source}, line {i + 1}");
                using var document = Document(line, where);
                cases.Add(ReadCase(document.RootElement, where));
            }

            return Create(name, source, cases, null, []);
        }

        using var root = Document(text, source);
        switch (root.RootElement.ValueKind)
        {
            case JsonValueKind.Array:
                return Create(name, source, root.RootElement.EnumerateArray().Select((c, i) => ReadCase(c, Where(source, i))).ToList(), null, []);
            case JsonValueKind.Object:
                var set = root.RootElement;
                Known(set, source, "name", "agent", "graders", "cases");
                var cases = set.TryGetProperty("cases", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select((c, i) => ReadCase(c, Where(source, i))).ToList()
                    : throw new InvalidDataException($"{source}: a set has 'cases', an array of cases.");
                return Create(OptionalString(set, "name", source) ?? name, source, cases, OptionalString(set, "agent", source), Strings(set, "graders", source));
            default:
                throw new InvalidDataException($"{source}: an evaluation set is a JSON object, an array of cases, or one case on each line.");
        }
    }

    private static EvaluationSet Create(string name, string source, IEnumerable<EvaluationCase> cases, string? agent, IEnumerable<string> graders)
    {
        try
        {
            return new EvaluationSet(name, cases, agent, graders);
        }
        catch (ArgumentException e)
        {
            throw new InvalidDataException($"{source}: {e.Message.Split(" (Parameter", 2)[0]}", e);
        }
    }

    private static string Where(string source, int index) => string.Create(CultureInfo.InvariantCulture, $"{source}, case {index + 1}");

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

    private static EvaluationCase ReadCase(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: a case is a JSON object.");
        }

        Known(element, where, "id", "input", "history", "tags", "expect");
        var id = OptionalString(element, "id", where) is { Length: > 0 } text ? text : throw new InvalidDataException($"{where}: a case has an 'id'.");
        where = $"{where} ('{id}')";
        var input = OptionalString(element, "input", where) ?? throw new InvalidDataException($"{where}: a case has an 'input', what the user says.");
        var history = new List<ChatMessage>();
        if (element.TryGetProperty("history", out var turns))
        {
            if (turns.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"{where}: 'history' is an array of messages.");
            }

            foreach (var turn in turns.EnumerateArray())
            {
                Known(turn, where + " history", "role", "text");
                var role = OptionalString(turn, "role", where) switch
                {
                    "user" => ChatRole.User,
                    "assistant" => ChatRole.Assistant,
                    "system" => ChatRole.System,
                    var other => throw new InvalidDataException($"{where}: a message of 'history' has the role 'user', 'assistant' or 'system', not '{other}'."),
                };
                history.Add(new ChatMessage(role, OptionalString(turn, "text", where) ?? throw new InvalidDataException($"{where}: a message of 'history' has a 'text'.")));
            }
        }

        return new EvaluationCase
        {
            Id = id,
            Input = input,
            History = history,
            Tags = Strings(element, "tags", where),
            Expect = element.TryGetProperty("expect", out var expect) ? ReadExpectations(expect, where) : new(),
        };
    }

    private static EvaluationExpectations ReadExpectations(JsonElement expect, string where)
    {
        where += " expect";
        if (expect.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: 'expect' is a JSON object.");
        }

        Known(expect, where, "status", "endReason", "tools", "output", "citations", "maxCost", "maxSteps", "maxTokens");
        var result = new EvaluationExpectations
        {
            Status = OptionalString(expect, "status", where) is { } status ? Enum<RunStatus>(status, "status", where) : null,
            EndReason = OptionalString(expect, "endReason", where) is { } reason ? Enum<RunEndReason>(reason, "endReason", where) : null,
            MaxCost = Number(expect, "maxCost", where) is { } cost ? cost : null,
            MaxSteps = Number(expect, "maxSteps", where) is { } steps ? (int)steps : null,
            MaxTokens = Number(expect, "maxTokens", where) is { } tokens ? (long)tokens : null,
        };
        if (expect.TryGetProperty("tools", out var tools))
        {
            Known(tools, where + ".tools", "called", "notCalled", "order");
            result = result with
            {
                ToolsCalled = Strings(tools, "called", where),
                ToolsNotCalled = Strings(tools, "notCalled", where),
                ToolOrder = tools.TryGetProperty("order", out _) ? Strings(tools, "order", where) : null,
            };
        }

        if (expect.TryGetProperty("output", out var output))
        {
            Known(output, where + ".output", "equals", "contains", "matches", "schema");
            var matches = OptionalString(output, "matches", where);
            if (matches is not null)
            {
                try
                {
                    _ = new Regex(matches, RegexOptions.None, TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException e)
                {
                    throw new InvalidDataException($"{where}.output: 'matches' is not a valid regular expression: {e.Message}", e);
                }
            }

            result = result with
            {
                OutputEquals = OptionalString(output, "equals", where),
                OutputContains = Strings(output, "contains", where),
                OutputMatches = matches,
                OutputSchema = output.TryGetProperty("schema", out var schema)
                    ? schema.ValueKind == JsonValueKind.Object ? schema.Clone() : throw new InvalidDataException($"{where}.output: 'schema' is a JSON schema, an object.")
                    : null,
            };
        }

        if (expect.TryGetProperty("citations", out var citations))
        {
            Known(citations, where + ".citations", "required", "sources");
            result = result with
            {
                CitationsRequired = citations.TryGetProperty("required", out var required) && (required.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? required.GetBoolean()
                    : throw new InvalidDataException($"{where}.citations: 'required' is true or false.")),
                CitedSources = Strings(citations, "sources", where),
            };
        }

        return result;
    }

    private static void Known(JsonElement element, string where, params string[] keys)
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

    private static string? OptionalString(JsonElement element, string key, string where) =>
        !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString() : throw new InvalidDataException($"{where}: '{key}' is a string.");

    private static string[] Strings(JsonElement element, string key, string where)
    {
        if (!element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
            ? [.. value.EnumerateArray().Select(v => v.GetString()!)]
            : throw new InvalidDataException($"{where}: '{key}' is an array of strings.");
    }

    private static decimal? Number(JsonElement element, string key, string where) =>
        !element.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) && number >= 0
                ? number
                : throw new InvalidDataException($"{where}: '{key}' is a number of at least zero.");

    // An enumeration's member by its name, without regard to case, '_' or '-': "end_reason" style and "EndReason" style both read.
    private static TEnum Enum<TEnum>(string text, string key, string where)
        where TEnum : struct, Enum
    {
        var bare = text.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return System.Enum.TryParse<TEnum>(bare, ignoreCase: true, out var value) && System.Enum.IsDefined(value) && !int.TryParse(bare, CultureInfo.InvariantCulture, out _)
            ? value
            : throw new InvalidDataException($"{where}: '{key}' is one of {string.Join(", ", System.Enum.GetNames<TEnum>())}, not '{text}'.");
    }
}
