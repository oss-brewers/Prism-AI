using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Prism.Agents.Runs;

namespace Prism.Agents.Evaluation;

/// <summary>What one case of an evaluation produced: its run's end, usage and cost, and the score of every metric of every evaluator.</summary>
public sealed record EvaluationCaseResult
{
    private readonly IReadOnlyList<string> _tags = [];
    private readonly IReadOnlyList<EvaluationMetricResult> _metrics = [];
    private readonly IReadOnlyList<ChatMessage> _messages = [];

    /// <summary>The case's identifier.</summary>
    public required string Case { get; init; }

    /// <summary>The case's tags.</summary>
    public IReadOnlyList<string> Tags { get => _tags; init => _tags = [.. value]; }

    /// <summary>The run; null when the run was refused or did not end in time.</summary>
    public RunId? Run { get; init; }

    /// <summary>How the run ended; null without a run.</summary>
    public RunStatus? Status { get; init; }

    /// <summary>Why the run ended; null without a run.</summary>
    public RunEndReason? EndReason { get; init; }

    /// <summary>The final answer.</summary>
    public string? Output { get; init; }

    /// <summary>Why the case has no run, or the run's error: its code and message.</summary>
    public string? Error { get; init; }

    /// <summary>The metrics, in the order of the evaluators.</summary>
    public IReadOnlyList<EvaluationMetricResult> Metrics { get => _metrics; init => _metrics = [.. value]; }

    /// <summary>The steps the run committed.</summary>
    public int Steps { get; init; }

    /// <summary>The input tokens of the run's model calls.</summary>
    public long InputTokens { get; init; }

    /// <summary>The output tokens of the run's model calls.</summary>
    public long OutputTokens { get; init; }

    /// <summary>The run's cost; null when a model had no price or there is no run.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>The share of the metrics that passed, from 0 to 1; 0 when the case has no run.</summary>
    public double Score => Metrics.Count == 0 ? 0 : (double)Metrics.Count(m => m.Passed) / Metrics.Count;

    /// <summary>Whether every metric passed.</summary>
    public bool Passed => Metrics.Count > 0 && Metrics.All(m => m.Passed);

    /// <summary>The conversation the run was given: the history and the input.</summary>
    public IReadOnlyList<ChatMessage> Messages { get => _messages; init => _messages = [.. value]; }

    /// <summary>What the run answered, as the library's evaluators saw it.</summary>
    public ChatResponse Response { get; init; } = new();

    /// <summary>The library's result of every evaluator, for its reporting store.</summary>
    public EvaluationResult Evaluation { get; init; } = new();
}

/// <summary>One metric of one case: whether it passed, its value and the evaluator's reason.</summary>
/// <param name="Name">The metric's name.</param>
/// <param name="Passed">Whether it passed: its interpretation did not fail it, a boolean metric is true, and the evaluator reported no error.</param>
/// <param name="Value">The metric's value as text; null when it has none.</param>
/// <param name="Reason">The evaluator's reason, or the error it reported.</param>
public sealed record EvaluationMetricResult(string Name, bool Passed, string? Value, string? Reason)
{
    /// <summary>The result of a metric of the library.</summary>
    /// <param name="metric">The metric.</param>
    /// <returns>The result.</returns>
    public static EvaluationMetricResult From(EvaluationMetric metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        var errors = metric.Diagnostics?.Where(d => d.Severity == EvaluationDiagnosticSeverity.Error).Select(d => d.Message).ToList() ?? [];
        var passed = errors.Count == 0 && metric switch
        {
            { Interpretation: { } interpretation } => !interpretation.Failed,
            BooleanMetric boolean => boolean.Value == true,
            _ => true,
        };
        var value = metric switch
        {
            BooleanMetric { Value: { } b } => b ? "true" : "false",
            NumericMetric { Value: { } n } => n.ToString("0.####", CultureInfo.InvariantCulture),
            StringMetric { Value: { } s } => s,
            _ => null,
        };
        var reason = errors.Count > 0 ? string.Join(" ", errors) : metric.Reason ?? metric.Interpretation?.Reason;
        return new EvaluationMetricResult(metric.Name, passed, value, reason);
    }
}
