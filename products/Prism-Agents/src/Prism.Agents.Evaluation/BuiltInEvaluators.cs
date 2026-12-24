using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Prism.Agents.Definition;
using Prism.Agents.Knowledge;
using Prism.Agents.Runs;

namespace Prism.Agents.Evaluation;

/// <summary>The code-based evaluators of the harness (design 13, section 7; WP-8.7), each an <see cref="IEvaluator"/> of the library that reads the
/// run from its <see cref="AgentRunContext"/> and scores only what the case expects of it: the end, the tools called and their order, the
/// structured output against a schema, the text of the answer, its citations, and cost, steps and tokens within bounds.</summary>
public static class BuiltInEvaluators
{
    /// <summary>A new instance of every built-in evaluator.</summary>
    /// <returns>The evaluators.</returns>
    public static IReadOnlyList<IEvaluator> Create() =>
        [new EndReasonEvaluator(), new ToolCallsEvaluator(), new OutputSchemaEvaluator(), new OutputTextEvaluator(), new CitationsEvaluator(), new BudgetEvaluator()];
}

/// <summary>The base of the built-in evaluators: finds the run, and makes each metric a boolean with an interpretation, so that a report and the
/// library's tools read a pass or a failure the same way.</summary>
public abstract class AgentRunEvaluator : IEvaluator
{
    /// <inheritdoc />
    public abstract IReadOnlyCollection<string> EvaluationMetricNames { get; }

    /// <inheritdoc />
    public ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse, ChatConfiguration? chatConfiguration = null,
        IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
    {
        if (AgentRunContext.Find(additionalContext) is not { } run)
        {
            var metric = new BooleanMetric(EvaluationMetricNames.First(), null, "No run to score: the evaluator scores a run of the evaluation harness.");
            metric.AddDiagnostics(EvaluationDiagnostic.Error($"{GetType().Name} needs an {nameof(AgentRunContext)} in the additional context."));
            return ValueTask.FromResult(new EvaluationResult(metric));
        }

        return ValueTask.FromResult(new EvaluationResult(Score(run)));
    }

    /// <summary>The metrics of a run; none when the case expects nothing of this evaluator.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The metrics.</returns>
    protected abstract IEnumerable<EvaluationMetric> Score(AgentRunContext run);

    /// <summary>A metric that passed or failed, with its reason.</summary>
    /// <param name="name">The metric's name.</param>
    /// <param name="passed">Whether it passed.</param>
    /// <param name="reason">Why, in words that say what differed.</param>
    /// <returns>The metric.</returns>
    protected static BooleanMetric Outcome(string name, bool passed, string reason) =>
        new(name, passed, reason) { Interpretation = new EvaluationMetricInterpretation(passed ? EvaluationRating.Good : EvaluationRating.Unacceptable, !passed, reason) };
}

/// <summary>Scores how the run ended against the case's status and end reason; a case that expects neither expects the run to complete.</summary>
public sealed class EndReasonEvaluator : AgentRunEvaluator
{
    /// <summary>The metric's name.</summary>
    public const string MetricName = "End reason";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        var expect = run.Case.Expect;
        var status = expect.Status ?? (expect.EndReason is null ? RunStatus.Completed : null);
        var result = run.Result;
        var passed = (status is null || result.Status == status) && (expect.EndReason is null || result.EndReason == expect.EndReason);
        var expected = string.Join(" ", new[] { status?.ToString(), expect.EndReason is { } reason ? $"({reason})" : null }.OfType<string>());
        var actual = $"{result.Status} ({result.EndReason}){(result.Error is { } error ? $": {error.Code} {error.Message.TrimEnd('.')}" : string.Empty)}";
        yield return Outcome(MetricName, passed, passed ? $"Ended {actual}." : $"Expected {expected}; ended {actual}.");
    }
}

/// <summary>Scores the tool calls: the tools that must and must not be called, and the order of their first calls.</summary>
public sealed class ToolCallsEvaluator : AgentRunEvaluator
{
    /// <summary>The name of the metric of the tools called and not called.</summary>
    public const string CalledMetricName = "Tools called";

    /// <summary>The name of the metric of the order of the calls.</summary>
    public const string OrderMetricName = "Tool order";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [CalledMetricName, OrderMetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        var expect = run.Case.Expect;
        var called = run.ToolCalls.Select(c => c.Tool).ToList();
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

            yield return Outcome(CalledMetricName, faults.Count == 0, faults.Count == 0 ? $"As expected; {account}." : $"{Capitalised(string.Join("; ", faults))}; {account}.");
        }

        if (expect.ToolOrder is { Count: > 0 } order)
        {
            var firsts = order.Select(t => called.IndexOf(t)).ToList();
            var passed = firsts.All(i => i >= 0) && firsts.Zip(firsts.Skip(1)).All(p => p.First < p.Second);
            yield return Outcome(OrderMetricName, passed, passed
                ? $"First calls in the order {string.Join(", ", order)}."
                : $"Expected first calls in the order {string.Join(", ", order)}; {account}.");
        }
    }

    private static string Capitalised(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}

/// <summary>Scores the structured output, or the final answer read as JSON, against the case's JSON schema, with the checker the runtime applies to
/// structured output (<see cref="JsonSchemaCheck"/>).</summary>
public sealed class OutputSchemaEvaluator : AgentRunEvaluator
{
    /// <summary>The metric's name.</summary>
    public const string MetricName = "Output schema";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        if (run.Case.Expect.OutputSchema is { } schema)
        {
            yield return Check(schema, run.Result);
        }
    }

    private static BooleanMetric Check(JsonElement schema, RunResult result)
    {
        JsonElement value;
        if (result.StructuredOutput is { } structured)
        {
            value = structured;
        }
        else
        {
            var text = Unfenced(result.Output);
            if (text.Length == 0)
            {
                return Outcome(MetricName, false, "The run gave no answer to check against the schema.");
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                value = document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                return Outcome(MetricName, false, $"The answer is not JSON: {e.Message}");
            }
        }

        var faults = JsonSchemaCheck.Faults(schema, value);
        return Outcome(MetricName, faults.Count == 0, faults.Count == 0 ? "The output matches the schema." : $"The output does not match the schema: {string.Join(" ", faults)}");
    }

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

/// <summary>Scores the text of the final answer: exactly, by the texts it must contain, and by a regular expression it must match.</summary>
public sealed class OutputTextEvaluator : AgentRunEvaluator
{
    /// <summary>The name of the metric of the exact answer.</summary>
    public const string EqualsMetricName = "Output equals";

    /// <summary>The name of the metric of the texts the answer contains.</summary>
    public const string ContainsMetricName = "Output contains";

    /// <summary>The name of the metric of the pattern the answer matches.</summary>
    public const string MatchesMetricName = "Output matches";

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [EqualsMetricName, ContainsMetricName, MatchesMetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        var expect = run.Case.Expect;
        var output = run.Result.Output ?? string.Empty;
        if (expect.OutputEquals is { } exact)
        {
            var passed = string.Equals(output.Trim(), exact.Trim(), StringComparison.Ordinal);
            yield return Outcome(EqualsMetricName, passed, passed ? "The answer is as expected." : $"Expected the answer \"{exact.Trim()}\"; it was \"{Shortened(output.Trim())}\".");
        }

        if (expect.OutputContains.Count > 0)
        {
            var missing = expect.OutputContains.Where(t => !output.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
            yield return Outcome(ContainsMetricName, missing.Count == 0, missing.Count == 0
                ? $"The answer contains {string.Join(", ", expect.OutputContains.Select(t => $"\"{t}\""))}."
                : $"The answer does not contain {string.Join(", ", missing.Select(t => $"\"{t}\""))}; it was \"{Shortened(output.Trim())}\".");
        }

        if (expect.OutputMatches is { } pattern)
        {
            yield return Match(pattern, output);
        }
    }

    private static BooleanMetric Match(string pattern, string output)
    {
        try
        {
            var passed = Regex.IsMatch(output, pattern, RegexOptions.None, PatternTimeout);
            return Outcome(MatchesMetricName, passed, passed ? $"The answer matches /{pattern}/." : $"The answer does not match /{pattern}/; it was \"{Shortened(output.Trim())}\".");
        }
        catch (RegexMatchTimeoutException)
        {
            return Outcome(MatchesMetricName, false, $"The pattern /{pattern}/ took too long to match.");
        }
    }

    private static string Shortened(string text) => text.Length <= 200 ? text : string.Concat(text.AsSpan(0, 200), "…");
}

/// <summary>Scores the citations of the final answer: the run's own (<see cref="RunResult.Citations"/>, the markers <c>[n]</c> that name a passage
/// the model was given, CTX-8), the markers that named none (<see cref="RunResult.InvalidCitations"/>), and a provider's
/// <see cref="CitationAnnotation"/>s on the answer's contents. Every citation must resolve: a marker to a passage of the run, an annotation to a
/// passage or to what the run's tools returned; where the case names the sources it allows, to one of them. A case may require at least one.</summary>
public sealed class CitationsEvaluator : AgentRunEvaluator
{
    /// <summary>The metric's name.</summary>
    public const string MetricName = "Citations resolve";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        var expect = run.Case.Expect;
        if (!expect.ExpectsCitations)
        {
            yield break;
        }

        var result = run.Result;
        var allowed = expect.CitedSources;
        var cited = new List<(string Name, bool Resolves)>();
        foreach (var citation in result.Citations)
        {
            var identifiers = Identifiers(citation.Source).ToList();
            cited.Add((string.Create(CultureInfo.InvariantCulture, $"[{citation.Number}] {identifiers.FirstOrDefault()}").Trim(),
                allowed.Count == 0 || identifiers.Any(i => allowed.Contains(i, StringComparer.OrdinalIgnoreCase))));
        }

        cited.AddRange(result.InvalidCitations.Select(n => (string.Create(CultureInfo.InvariantCulture, $"[{n}], which names no passage of the run"), false)));
        var answer = result.Messages.LastOrDefault(m => m.Role == ChatRole.Assistant);
        var known = string.Join("\n", run.ToolCalls.Select(c => Text(c.Result)).Concat(result.Sources.SelectMany(Identifiers)));
        foreach (var annotation in (answer?.Contents ?? []).SelectMany(c => c.Annotations ?? []).OfType<CitationAnnotation>())
        {
            var identifiers = new[] { annotation.Url?.ToString(), annotation.FileId, annotation.Title }.OfType<string>().Where(s => s.Length > 0).ToList();
            var resolves = identifiers.Count > 0 && (allowed.Count > 0
                ? identifiers.Any(i => allowed.Contains(i, StringComparer.OrdinalIgnoreCase))
                : identifiers.Any(i => known.Contains(i, StringComparison.OrdinalIgnoreCase)));
            cited.Add((identifiers.FirstOrDefault() ?? "(a citation that names no source)", resolves));
        }

        var unresolved = cited.Where(c => !c.Resolves).Select(c => c.Name).ToList();
        if (cited.Count == 0)
        {
            var passed = !expect.CitationsRequired;
            yield return Outcome(MetricName, passed, passed ? "The answer cites nothing, and nothing had to be cited." : "The answer cites no source; at least one is required.");
        }
        else
        {
            yield return Outcome(MetricName, unresolved.Count == 0, unresolved.Count == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{cited.Count} citation(s), each to a known source.")
                : $"Citations that do not resolve: {string.Join("; ", unresolved)}.");
        }
    }

    private static IEnumerable<string> Identifiers(SourceReference source) =>
        new[] { source.Url?.ToString(), source.Document, source.DocumentName }.OfType<string>().Where(s => s.Length > 0);

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        JsonElement json => json.ToString(),
        var other => JsonSerializer.Serialize(other, AIJsonUtilities.DefaultOptions),
    };
}

/// <summary>Scores the run's cost, steps and tokens against the case's bounds. An unknown cost, from a model with no price, does not meet a bound on
/// cost.</summary>
public sealed class BudgetEvaluator : AgentRunEvaluator
{
    /// <summary>The name of the metric of the cost.</summary>
    public const string CostMetricName = "Cost within bound";

    /// <summary>The name of the metric of the steps.</summary>
    public const string StepsMetricName = "Steps within bound";

    /// <summary>The name of the metric of the tokens.</summary>
    public const string TokensMetricName = "Tokens within bound";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> EvaluationMetricNames { get; } = [CostMetricName, StepsMetricName, TokensMetricName];

    /// <inheritdoc />
    protected override IEnumerable<EvaluationMetric> Score(AgentRunContext run)
    {
        var expect = run.Case.Expect;
        var result = run.Result;
        if (expect.MaxCost is { } maxCost)
        {
            yield return result.EstimatedCost is { } cost
                ? Outcome(CostMetricName, cost <= maxCost, string.Create(CultureInfo.InvariantCulture, $"Cost {cost} {result.Currency}; at most {maxCost} allowed."))
                : Outcome(CostMetricName, false, string.Create(CultureInfo.InvariantCulture, $"The cost is unknown, since a model had no price; at most {maxCost} allowed."));
        }

        if (expect.MaxSteps is { } maxSteps)
        {
            yield return Outcome(StepsMetricName, result.Steps <= maxSteps, string.Create(CultureInfo.InvariantCulture, $"{result.Steps} step(s); at most {maxSteps} allowed."));
        }

        if (expect.MaxTokens is { } maxTokens)
        {
            var tokens = result.Usage.TotalTokens;
            yield return Outcome(TokensMetricName, tokens <= maxTokens, string.Create(CultureInfo.InvariantCulture, $"{tokens} token(s); at most {maxTokens} allowed."));
        }
    }
}
