using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Studio.Apps;
using Prism.Studio.Planes;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>One check of a case's result: a rule's or the model grader's, whether it passed, and why. A check that could not be made, such as a
/// model grader whose call failed, is not graded: <see cref="Passed"/> is null, and the case is never passed for it.</summary>
/// <param name="Name">What was checked, such as <c>Output contains</c> or <c>relevance</c>.</param>
/// <param name="By"><c>rule</c> or <c>model</c>.</param>
/// <param name="Passed">Whether it passed; null when it could not be graded.</param>
/// <param name="Reason">Why, in words that say what differed.</param>
public sealed record EvaluationCheck(string Name, string By, bool? Passed, string Reason)
{
    /// <summary>A rule's check.</summary>
    public const string Rule = "rule";

    /// <summary>The model grader's check.</summary>
    public const string Model = "model";

    /// <summary>The model's score, 1 to 5.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Score { get; init; }

    /// <summary>The model's verdict as it gave it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Verdict { get; init; }

    /// <summary>The version of the fixed prompt the model grader judged with.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PromptVersion { get; init; }
}

/// <summary>The outcomes of a case.</summary>
public static class CaseOutcomes
{
    /// <summary>Every check passed.</summary>
    public const string Passed = "passed";

    /// <summary>A check failed.</summary>
    public const string Failed = "failed";

    /// <summary>No check failed, and one could not be graded.</summary>
    public const string NotGraded = "not_graded";

    /// <summary>The case's run could not be made.</summary>
    public const string Error = "error";

    /// <summary>The outcome of a case's checks: failed when one failed, not graded when none failed and one could not be graded, passed otherwise.</summary>
    public static string Of(IReadOnlyCollection<EvaluationCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return checks.Any(c => c.Passed == false) ? Failed : checks.Any(c => c.Passed is null) ? NotGraded : Passed;
    }
}

/// <summary>
/// The rules that grade a case where a rule decides (design 09, section 1.4), as the component's built-in evaluators score them: how the run ended
/// (its status and end reason, completion when the case says neither), the tools called and not called and the order of their first calls, the answer
/// exactly, by the texts it contains and by a pattern, the structured output or the answer read as JSON against a schema (a structure's fields), the
/// citations of the answer, and the run's cost, steps and tokens within their bounds. An unknown cost does not meet a bound on cost.
/// </summary>
public static class RuleGrader
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The checks of an observation against what is expected.</summary>
    public static IReadOnlyList<EvaluationCheck> Grade(Expectations expect, EvaluationObservation run)
    {
        ArgumentNullException.ThrowIfNull(expect);
        ArgumentNullException.ThrowIfNull(run);
        var checks = new List<EvaluationCheck> { End(expect, run) };
        checks.AddRange(Tools(expect, run));
        if (expect.OutputSchema is { } schema)
        {
            checks.Add(Schema(schema, run));
        }

        checks.AddRange(Text(expect, run));
        if (expect.ExpectsCitations)
        {
            checks.Add(Citations(expect, run));
        }

        checks.AddRange(Budget(expect, run));
        return checks;
    }

    private static EvaluationCheck Pass(string name, bool passed, string reason) => new(name, EvaluationCheck.Rule, passed, reason);

    private static EvaluationCheck End(Expectations expect, EvaluationObservation run)
    {
        var status = expect.Status ?? (expect.EndReason is null ? "Completed" : null);
        var passed = (status is null || string.Equals(run.Status, status, StringComparison.OrdinalIgnoreCase))
            && (expect.EndReason is null || string.Equals(run.EndReason, expect.EndReason, StringComparison.OrdinalIgnoreCase));
        var expected = string.Join(" ", new[] { status, expect.EndReason is { } reason ? $"({reason})" : null }.OfType<string>());
        var actual = $"{run.Status} ({run.EndReason ?? "unknown"}){(run.ErrorCode is { } code ? $": {code}{(run.ErrorMessage is { } message ? " " + message.TrimEnd('.') : string.Empty)}" : string.Empty)}";
        return Pass("End reason", passed, passed ? $"Ended {actual}." : $"Expected {expected}; ended {actual}.");
    }

    private static IEnumerable<EvaluationCheck> Tools(Expectations expect, EvaluationObservation run)
    {
        var called = run.ToolsCalled.ToList();
        var account = called.Count == 0 ? "no tool was called" : $"called: {string.Join(", ", called)}";
        if (expect.ToolsCalled.Count > 0 || expect.ToolsNotCalled.Count > 0)
        {
            var missing = expect.ToolsCalled.Where(t => !called.Contains(t, StringComparer.Ordinal)).ToList();
            var forbidden = expect.ToolsNotCalled.Where(t => called.Contains(t, StringComparer.Ordinal)).ToList();
            var faults = new List<string>();
            if (missing.Count > 0)
            {
                faults.Add($"expected {string.Join(", ", missing.Select(t => $"'{t}'"))} to be called");
            }

            if (forbidden.Count > 0)
            {
                faults.Add($"expected {string.Join(", ", forbidden.Select(t => $"'{t}'"))} not to be called");
            }

            yield return Pass("Tools called", faults.Count == 0, faults.Count == 0 ? $"As expected; {account}." : $"{Capitalised(string.Join("; ", faults))}; {account}.");
        }

        if (expect.ToolOrder is { Count: > 0 } order)
        {
            var firsts = order.Select(t => called.IndexOf(t)).ToList();
            var passed = firsts.All(i => i >= 0) && firsts.Zip(firsts.Skip(1)).All(p => p.First < p.Second);
            yield return Pass("Tool order", passed, passed ? $"First calls in the order {string.Join(", ", order)}." : $"Expected first calls in the order {string.Join(", ", order)}; {account}.");
        }
    }

    private static EvaluationCheck Schema(JsonElement schema, EvaluationObservation run)
    {
        JsonElement value;
        if (run.StructuredOutput is { } structured)
        {
            value = structured;
        }
        else
        {
            var text = Unfenced(run.Output);
            if (text.Length == 0)
            {
                return Pass("Output schema", false, "The run gave no answer to check against the schema.");
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                value = document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                return Pass("Output schema", false, $"The answer is not JSON: {e.Message}");
            }
        }

        var faults = JsonSchemaCheck.Faults(schema, value);
        return Pass("Output schema", faults.Count == 0, faults.Count == 0 ? "The output matches the schema." : $"The output does not match the schema: {string.Join(" ", faults)}");
    }

    private static IEnumerable<EvaluationCheck> Text(Expectations expect, EvaluationObservation run)
    {
        var output = run.Output ?? string.Empty;
        if (expect.OutputEquals is { } exact)
        {
            var passed = string.Equals(output.Trim(), exact.Trim(), StringComparison.Ordinal);
            yield return Pass("Output equals", passed, passed ? "The answer is as expected." : $"Expected the answer \"{exact.Trim()}\"; it was \"{Shortened(output.Trim())}\".");
        }

        if (expect.OutputContains.Count > 0)
        {
            var missing = expect.OutputContains.Where(t => !output.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
            yield return Pass("Output contains", missing.Count == 0, missing.Count == 0
                ? $"The answer contains {string.Join(", ", expect.OutputContains.Select(t => $"\"{t}\""))}."
                : $"The answer does not contain {string.Join(", ", missing.Select(t => $"\"{t}\""))}; it was \"{Shortened(output.Trim())}\".");
        }

        if (expect.OutputMatches is { } pattern)
        {
            EvaluationCheck check;
            try
            {
                var passed = Regex.IsMatch(output, pattern, RegexOptions.None, PatternTimeout);
                check = Pass("Output matches", passed, passed ? $"The answer matches /{pattern}/." : $"The answer does not match /{pattern}/; it was \"{Shortened(output.Trim())}\".");
            }
            catch (RegexMatchTimeoutException)
            {
                check = Pass("Output matches", false, $"The pattern /{pattern}/ took too long to match.");
            }

            yield return check;
        }
    }

    private static EvaluationCheck Citations(Expectations expect, EvaluationObservation run)
    {
        var allowed = expect.CitedSources;
        var cited = new List<(string Name, bool Resolves)>();
        foreach (var number in run.Cited)
        {
            var source = run.Sources.FirstOrDefault(s => s.Number == number);
            if (source is null)
            {
                cited.Add((string.Create(CultureInfo.InvariantCulture, $"[{number}], which names no passage of the run"), false));
                continue;
            }

            cited.Add((string.Create(CultureInfo.InvariantCulture, $"[{number}] {(source.Identifiers.Count > 0 ? source.Identifiers[0] : null)}").Trim(),
                allowed.Count == 0 || source.Identifiers.Any(i => allowed.Contains(i, StringComparer.OrdinalIgnoreCase))));
        }

        var unresolved = cited.Where(c => !c.Resolves).Select(c => c.Name).ToList();
        if (cited.Count == 0)
        {
            var passed = !expect.CitationsRequired;
            return Pass("Citations resolve", passed, passed ? "The answer cites nothing, and nothing had to be cited." : "The answer cites no source; at least one is required.");
        }

        return Pass("Citations resolve", unresolved.Count == 0, unresolved.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{cited.Count} citation(s), each to a known source.")
            : $"Citations that do not resolve: {string.Join("; ", unresolved)}.");
    }

    private static IEnumerable<EvaluationCheck> Budget(Expectations expect, EvaluationObservation run)
    {
        if (expect.MaxCost is { } maxCost)
        {
            yield return run.Cost is { } cost
                ? Pass("Cost within bound", cost <= maxCost, string.Create(CultureInfo.InvariantCulture, $"Cost {cost} {run.Currency}; at most {maxCost} allowed.").Replace("  ", " ", StringComparison.Ordinal))
                : Pass("Cost within bound", false, string.Create(CultureInfo.InvariantCulture, $"The cost is unknown, since a model had no price; at most {maxCost} allowed."));
        }

        if (expect.MaxSteps is { } maxSteps)
        {
            yield return Pass("Steps within bound", run.Steps <= maxSteps, string.Create(CultureInfo.InvariantCulture, $"{run.Steps} step(s); at most {maxSteps} allowed."));
        }

        if (expect.MaxTokens is { } maxTokens)
        {
            yield return Pass("Tokens within bound", run.Tokens <= maxTokens, string.Create(CultureInfo.InvariantCulture, $"{run.Tokens} token(s); at most {maxTokens} allowed."));
        }
    }

    private static string Capitalised(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Shortened(string text) => text.Length <= 200 ? text : string.Concat(text.AsSpan(0, 200), "…");

    // The answer without a Markdown code fence around it, as models often write JSON.
    private static string Unfenced(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var start = trimmed.IndexOf('\n', StringComparison.Ordinal);
        var end = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return start < 0 || end <= start ? trimmed.Trim('`').Trim() : trimmed[(start + 1)..end].Trim();
    }
}

/// <summary>A JSON schema's checks that an answer's structure needs: <c>type</c>, <c>enum</c>, <c>const</c>, <c>required</c>, <c>properties</c>,
/// <c>additionalProperties: false</c>, <c>items</c>, <c>minItems</c>, <c>maxItems</c>, <c>minLength</c>, <c>maxLength</c>, <c>pattern</c>,
/// <c>minimum</c> and <c>maximum</c>. A keyword outside these is not checked.</summary>
public static class JsonSchemaCheck
{
    /// <summary>What in the value does not match the schema, each at its path; none when it matches.</summary>
    public static IReadOnlyList<string> Faults(JsonElement schema, JsonElement value)
    {
        var faults = new List<string>();
        Check(schema, value, "$", faults);
        return faults;
    }

    private static void Check(JsonElement schema, JsonElement value, string path, List<string> faults)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("type", out var type))
        {
            var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(Named).ToList() : [Named(type)];
            if (!types.Any(t => IsType(value, t)))
            {
                faults.Add($"{path} is {Kind(value)}, not {string.Join(" or ", types)}.");
                return;
            }
        }

        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, value))
        {
            faults.Add($"{path} is {Shown(value)}, not {Shown(constant)}.");
        }

        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array && !options.EnumerateArray().Any(o => JsonElement.DeepEquals(o, value)))
        {
            faults.Add($"{path} is {Shown(value)}, which is none of {string.Join(", ", options.EnumerateArray().Select(Shown))}.");
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
                {
                    foreach (var name in required.EnumerateArray().Select(r => r.GetString()).OfType<string>().Where(n => !value.TryGetProperty(n, out _)))
                    {
                        faults.Add($"{path} has no '{name}'.");
                    }
                }

                var properties = schema.TryGetProperty("properties", out var declared) && declared.ValueKind == JsonValueKind.Object ? declared : default;
                foreach (var property in value.EnumerateObject())
                {
                    if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out var inner))
                    {
                        Check(inner, property.Value, $"{path}.{property.Name}", faults);
                    }
                    else if (schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False)
                    {
                        faults.Add($"{path} has '{property.Name}', which the schema does not allow.");
                    }
                }

                break;
            case JsonValueKind.Array:
                var length = value.GetArrayLength();
                if (schema.TryGetProperty("minItems", out var minItems) && minItems.ValueKind == JsonValueKind.Number && minItems.TryGetInt32(out var least) && length < least)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} has {length} item(s), fewer than {least}."));
                }

                if (schema.TryGetProperty("maxItems", out var maxItems) && maxItems.ValueKind == JsonValueKind.Number && maxItems.TryGetInt32(out var most) && length > most)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} has {length} item(s), more than {most}."));
                }

                if (schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
                {
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        Check(items, item, string.Create(CultureInfo.InvariantCulture, $"{path}[{index++}]"), faults);
                    }
                }

                break;
            case JsonValueKind.String:
                var text = value.GetString()!;
                if (schema.TryGetProperty("minLength", out var minLength) && minLength.ValueKind == JsonValueKind.Number && minLength.TryGetInt32(out var shortest) && text.Length < shortest)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} has {text.Length} character(s), fewer than {shortest}."));
                }

                if (schema.TryGetProperty("maxLength", out var maxLength) && maxLength.ValueKind == JsonValueKind.Number && maxLength.TryGetInt32(out var longest) && text.Length > longest)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} has {text.Length} character(s), more than {longest}."));
                }

                if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String && pattern.GetString() is { } expression)
                {
                    try
                    {
                        if (!Regex.IsMatch(text, expression, RegexOptions.None, TimeSpan.FromSeconds(1)))
                        {
                            faults.Add($"{path} does not match /{expression}/.");
                        }
                    }
                    catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
                    {
                        faults.Add($"{path} could not be matched against /{expression}/.");
                    }
                }

                break;
            case JsonValueKind.Number:
                var number = value.GetDouble();
                if (schema.TryGetProperty("minimum", out var minimum) && minimum.ValueKind == JsonValueKind.Number && minimum.TryGetDouble(out var low) && number < low)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} is {number}, less than {low}."));
                }

                if (schema.TryGetProperty("maximum", out var maximum) && maximum.ValueKind == JsonValueKind.Number && maximum.TryGetDouble(out var high) && number > high)
                {
                    faults.Add(string.Create(CultureInfo.InvariantCulture, $"{path} is {number}, more than {high}."));
                }

                break;
        }
    }

    // A type's name; a value that is not a name is not checked.
    private static string Named(JsonElement type) => type.ValueKind == JsonValueKind.String ? type.GetString()! : string.Empty;

    private static bool IsType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };

    private static string Kind(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        _ => "a " + value.ValueKind.ToString().ToLowerInvariant(),
    };

    private static string Shown(JsonElement value) => value.GetRawText() is { Length: <= 60 } raw ? raw : string.Concat(value.GetRawText().AsSpan(0, 60), "…");
}

/// <summary>
/// The model grader (design 09, section 1.4): judges what no rule decides, the quality graders a set names (relevance, coherence, fluency), through
/// the model plane with the feature <c>studio.evaluation.grade</c>, with a fixed prompt whose version is kept with each verdict. A score of 4 or 5 of 5
/// passes. A call that fails, or an answer that is not the verdict asked for, is "not graded" and never "passed".
/// </summary>
/// <param name="models">The model plane.</param>
public sealed class ModelGrader(IModelPlane? models)
{
    /// <summary>The feature its calls are made under, for the gateway's ledger.</summary>
    public const string Feature = "studio.evaluation.grade";

    /// <summary>The version of the fixed prompt.</summary>
    public const string PromptVersion = "studio.evaluation.grade/1";

    /// <summary>The model it asks: the workspace's default chat model.</summary>
    public const string Target = "default:chat";

    /// <summary>The least score that passes.</summary>
    public const int PassingScore = 4;

    private static readonly Dictionary<string, string> Criteria = new(StringComparer.OrdinalIgnoreCase)
    {
        ["relevance"] = "Relevance: the answer addresses what the user asked, and stays on its subject.",
        ["coherence"] = "Coherence: the answer is ordered and consistent, and each part follows from what comes before it.",
        ["fluency"] = "Fluency: the answer is well-formed, grammatical language that reads naturally.",
    };

    /// <summary>The fixed prompt's instruction for a criterion.</summary>
    public static string Instruction(string criterion) =>
        "You grade one answer of an AI application against one criterion. " + criterion + " Score it from 1 (unacceptable) to 5 (excellent). "
        + "Answer with a JSON object of the form {\"score\": 1, \"reason\": \"one or two sentences\"} and nothing else.";

    /// <summary>The checks of the graders a set names, for a case and its run's answer.</summary>
    public async Task<IReadOnlyList<EvaluationCheck>> GradeAsync(Principal by, IReadOnlyList<string> graders, EvaluationCaseForm evaluationCase, EvaluationObservation run,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(graders);
        ArgumentNullException.ThrowIfNull(evaluationCase);
        ArgumentNullException.ThrowIfNull(run);
        var checks = new List<EvaluationCheck>();
        foreach (var grader in graders)
        {
            checks.Add(await GradeOneAsync(by, grader, evaluationCase, run, ct));
        }

        return checks;
    }

    private async Task<EvaluationCheck> GradeOneAsync(Principal by, string grader, EvaluationCaseForm evaluationCase, EvaluationObservation run, CancellationToken ct)
    {
        if (!Criteria.TryGetValue(grader, out var criterion))
        {
            return NotGraded(grader, $"'{grader}' is not a grader Studio knows.");
        }

        if (models is null)
        {
            return NotGraded(grader, "This host has no model plane to grade with.");
        }

        if (string.IsNullOrWhiteSpace(run.Output))
        {
            return new EvaluationCheck(grader, EvaluationCheck.Model, false, "The run gave no answer to grade.") { PromptVersion = PromptVersion };
        }

        string text;
        try
        {
            var client = await models.GetChatClientAsync(by, Target, Feature, new ModelTags
            {
                RunId = run.Run?.Value,
                UserId = by.Kind == PrincipalKind.User ? by.Subject : null,
                ResourceId = evaluationCase.Key,
                Background = true,
            }, ct);
            var conversation = string.Concat(evaluationCase.History.Select(t => $"{t.Role}: {t.Text}\n"));
            var response = await client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, Instruction(criterion)),
                new ChatMessage(ChatRole.User, $"{(conversation.Length > 0 ? "Conversation before the request:\n" + conversation + "\n" : string.Empty)}Request:\n{evaluationCase.Input}\n\nAnswer:\n{run.Output}"),
            ], new ChatOptions { MaxOutputTokens = 300, Temperature = 0 }, ct);
            text = response.Text;
        }
        catch (Exception exception) when (exception is PlaneException or HttpRequestException or InvalidOperationException or NotSupportedException or JsonException or TimeoutException)
        {
            return NotGraded(grader, $"The grader's call failed ({(exception is PlaneException plane ? plane.Error.Code : exception.GetType().Name)}).");
        }

        return Parse(grader, text);
    }

    /// <summary>A model's verdict, read: its score and reason; not graded when the text is not the verdict asked for.</summary>
    public static EvaluationCheck Parse(string grader, string? text)
    {
        var json = Unfenced(text);
        var start = json.IndexOf('{', StringComparison.Ordinal);
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return NotGraded(grader, "The grader's answer held no verdict.") with { Verdict = Cut(text) };
        }

        try
        {
            using var document = JsonDocument.Parse(json[start..(end + 1)]);
            var root = document.RootElement;
            if (!root.TryGetProperty("score", out var scored) || scored.ValueKind != JsonValueKind.Number || !scored.TryGetDouble(out var value) || value < 1 || value > 5)
            {
                return NotGraded(grader, "The grader's answer held no score from 1 to 5.") with { Verdict = Cut(text) };
            }

            var score = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            var reason = root.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString()! : "The grader gave no reason.";
            return new EvaluationCheck(grader, EvaluationCheck.Model, score >= PassingScore,
                string.Create(CultureInfo.InvariantCulture, $"Scored {score} of 5 ({PassingScore} passes): {reason}"))
            {
                Score = score,
                Verdict = Cut(json[start..(end + 1)]),
                PromptVersion = PromptVersion,
            };
        }
        catch (JsonException)
        {
            return NotGraded(grader, "The grader's answer was not the JSON verdict asked for.") with { Verdict = Cut(text) };
        }
    }

    private static EvaluationCheck NotGraded(string grader, string reason) => new(grader, EvaluationCheck.Model, null, reason) { PromptVersion = PromptVersion };

    private static string? Cut(string? text) => text is null ? null : text.Length <= 1000 ? text : text[..1000];

    private static string Unfenced(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        return trimmed.StartsWith("```", StringComparison.Ordinal) ? trimmed.Trim('`').Trim() : trimmed;
    }
}
