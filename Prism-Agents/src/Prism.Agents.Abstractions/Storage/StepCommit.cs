using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents.Storage;

/// <summary>Everything a step writes when it completes, in one transaction (design 02, section 6, T5; STO-5).</summary>
public sealed record StepCommit
{
    private readonly IReadOnlyList<NewMessage> _messages = [];

    /// <summary>The segment that commits: the same writer repeating its commit learns <see cref="StepCommitResult.AlreadyCommitted"/>, another
    /// learns <see cref="StepCommitResult.Superseded"/>.</summary>
    public required string Writer { get; init; }

    /// <summary>The messages of the step, appended to the session in order.</summary>
    public IReadOnlyList<NewMessage> Messages { get => _messages; init => _messages = Frozen.List(value); }

    /// <summary>The session's state as the framework serialises it; unchanged when null.</summary>
    public JsonElement? SessionState { get; init; }

    /// <summary>The agent that holds the conversation after the step; unchanged when null.</summary>
    public string? ActiveAgent { get; init; }

    /// <summary>The version of <see cref="ActiveAgent"/> the run is pinned to after the step (STA-16); written with it, and ignored when
    /// <see cref="ActiveAgent"/> is null.</summary>
    public string? ActiveAgentVersion { get; init; }

    /// <summary>The usage of the step's model call, added to the run's totals.</summary>
    public StepUsage Usage { get; init; } = StepUsage.Unknown;

    /// <summary>The running time the step took, added to the run's.</summary>
    public TimeSpan ActiveTime { get; init; }

    /// <summary>How the run ended, when the step ends it.</summary>
    public RunEnd? End { get; init; }

    /// <summary>When the step was committed.</summary>
    public required DateTimeOffset CommittedAt { get; init; }
}
