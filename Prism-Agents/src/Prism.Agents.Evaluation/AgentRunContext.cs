using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Testing;

namespace Prism.Agents.Evaluation;

/// <summary>The run of a case, given to every evaluator as additional context (design 13, section 7): the case with its expectations, the run's
/// result, its events and its tool calls. A code-based evaluator of the library's <see cref="IEvaluator"/> finds it with
/// <see cref="Find"/>; a model-graded one ignores it and judges the conversation.</summary>
public sealed class AgentRunContext : EvaluationContext
{
    /// <summary>The context's name.</summary>
    public const string ContextName = "Prism-Agents run";

    /// <summary>Creates the context.</summary>
    /// <param name="evaluationCase">The case.</param>
    /// <param name="result">The run's result.</param>
    /// <param name="events">The run's events, in order.</param>
    public AgentRunContext(EvaluationCase evaluationCase, RunResult result, IReadOnlyList<RunEvent> events)
        : base(ContextName, Summary(evaluationCase, result))
    {
        ArgumentNullException.ThrowIfNull(events);
        Case = evaluationCase;
        Result = result;
        Events = [.. events];
        var results = result.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .GroupBy(r => r.CallId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Result, StringComparer.Ordinal);
        ToolCalls = [.. result.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Select(c => new AgentTestToolCall(c.Name, c.CallId, c.Arguments is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(c.Arguments, StringComparer.Ordinal),
                results.GetValueOrDefault(c.CallId)))];
    }

    /// <summary>The case.</summary>
    public EvaluationCase Case { get; }

    /// <summary>The run's result: its end, output, usage, cost, steps and messages.</summary>
    public RunResult Result { get; }

    /// <summary>The run's events, in order.</summary>
    public IReadOnlyList<RunEvent> Events { get; }

    /// <summary>The tool calls the model asked for, in order, each with the result it was given.</summary>
    public IReadOnlyList<AgentTestToolCall> ToolCalls { get; }

    /// <summary>The run's context among the additional context an evaluator was given.</summary>
    /// <param name="additionalContext">The additional context.</param>
    /// <returns>The run's context; null when the evaluation is not of a run.</returns>
    public static AgentRunContext? Find(IEnumerable<EvaluationContext>? additionalContext) => additionalContext?.OfType<AgentRunContext>().FirstOrDefault();

    private static string Summary(EvaluationCase evaluationCase, RunResult result)
    {
        ArgumentNullException.ThrowIfNull(evaluationCase);
        ArgumentNullException.ThrowIfNull(result);
        return string.Create(CultureInfo.InvariantCulture, $"Case {evaluationCase.Id}: run {result.Run} ended {result.Status} ({result.EndReason}) after {result.Steps} step(s).");
    }
}
