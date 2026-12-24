using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Internal;
using Prism.Agents.Knowledge;

namespace Prism.Agents.Runs;

/// <summary>What a run produced (design 04, section 7.3; AGT-10): its end and why, its output, the usage and cost of every model call, the
/// messages it added, and its stored events, read from the run host on demand. Built from the journal, so a result read later equals the one
/// returned when the run ended. A failed run keeps what it produced up to its end.</summary>
public sealed record RunResult
{
    private readonly IReadOnlyList<RunModelCall> _modelCalls = [];
    private readonly IReadOnlyList<ChatMessage> _messages = [];
    private readonly IReadOnlyList<SourceReference> _sources = [];
    private readonly IReadOnlyList<Citation> _citations = [];
    private readonly IReadOnlyList<int> _invalidCitations = [];

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The terminal status: completed, failed or cancelled.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>Why the run ended.</summary>
    public required RunEndReason EndReason { get; init; }

    /// <summary>The final answer's text, where there is one.</summary>
    public string? Output { get; init; }

    /// <summary>The structured output, where the agent declares one.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>The model calls, in order of their steps.</summary>
    public required IReadOnlyList<RunModelCall> ModelCalls { get => _modelCalls; init => _modelCalls = Frozen.List(value); }

    /// <summary>The tokens of the model calls, summed.</summary>
    public required UsageTotals Usage { get; init; }

    /// <summary>The cost of the model calls; null when a model had no price, so that one call's unknown cost makes the run's unknown.</summary>
    public decimal? EstimatedCost { get; init; }

    /// <summary>The currency of <see cref="EstimatedCost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>The steps the run committed.</summary>
    public int Steps { get; init; }

    /// <summary>The running time the run used, which its time limit counts.</summary>
    public TimeSpan ActiveTime { get; init; }

    /// <summary>The messages the run added to its session, in order.</summary>
    public IReadOnlyList<ChatMessage> Messages { get => _messages; init => _messages = Frozen.List(value); }

    /// <summary>Every passage that reached the model in the run, in order of number, with the step that first supplied it (design 07, section
    /// 6.6; CTX-7).</summary>
    public IReadOnlyList<SourceReference> Sources { get => _sources; init => _sources = Frozen.List(value); }

    /// <summary>The markers of <see cref="Output"/> that name a passage of <see cref="Sources"/>, each with the part of the answer it supports
    /// (design 07, section 6.6; CTX-8). None for a run that was given no passage.</summary>
    public IReadOnlyList<Citation> Citations { get => _citations; init => _citations = Frozen.List(value); }

    /// <summary>The numbers of the markers the model wrote that name no passage it was given in the run: each is reported here, never as a
    /// citation, and removed from <see cref="Output"/> (design 07, section 6.6).</summary>
    public IReadOnlyList<int> InvalidCitations { get => _invalidCitations; init => _invalidCitations = Frozen.List(value); }

    /// <summary>The error of a run that did not complete.</summary>
    public AgentError? Error { get; init; }

    /// <summary>Whether the run was a dry run, whose tools with side effects were not executed (design 04, section 9.5; AGT-17).</summary>
    public bool DryRun { get; init; }

    /// <summary>The run's stored events, read from the run host when enumerated. The in-process host holds them in a bounded log for a few
    /// minutes after the run ends; text deltas are never part of the history.</summary>
    public required IAsyncEnumerable<RunEvent> Events { get; init; }
}
