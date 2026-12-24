using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Events;

/// <summary><c>run.started</c>: the run host began the run.</summary>
public sealed record RunStartedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "run.started";

    /// <summary>The version of the agent the run started with.</summary>
    public required string AgentVersion { get; init; }

    /// <summary>The run's session.</summary>
    public required SessionId Session { get; init; }
}

/// <summary><c>run.resumed</c>: a suspended or parked run goes on.</summary>
public sealed record RunResumedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "run.resumed";

    /// <summary>Why, where the resumption said.</summary>
    public string? Reason { get; init; }
}

/// <summary><c>run.suspended</c>: the run stopped at a step boundary and waits.</summary>
public sealed record RunSuspendedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "run.suspended";

    /// <summary>The status the run waits in.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>Why, as a code of the error catalogue or an operator's words.</summary>
    public string? Reason { get; init; }
}

/// <summary><c>run.completed</c>, <c>run.failed</c> or <c>run.cancelled</c>: the run ended, with its reason, its usage and its cost (design 04,
/// section 6). The last event of a run.</summary>
public sealed record RunEndedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => Status switch
    {
        RunStatus.Completed => "run.completed",
        RunStatus.Cancelled => "run.cancelled",
        _ => "run.failed",
    };

    /// <summary>The terminal status.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>Why the run ended.</summary>
    public required RunEndReason Reason { get; init; }

    /// <summary>The error of a run that did not complete.</summary>
    public AgentError? Error { get; init; }

    /// <summary>The tokens of the run's model calls.</summary>
    public required UsageTotals Usage { get; init; }

    /// <summary>The cost of the run's model calls; null when a model had no price.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }
}

/// <summary><c>step.started</c>: a step began, and will call the model.</summary>
public sealed record StepStartedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "step.started";
}

/// <summary><c>step.completed</c>: a step was committed.</summary>
public sealed record StepCompletedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "step.completed";

    /// <summary>The usage of the step's model call; null values are unknown, not zero.</summary>
    public required StepUsage Usage { get; init; }

    /// <summary>The running time the step added to the run's.</summary>
    public TimeSpan ActiveTime { get; init; }
}

/// <summary><c>model.completed</c>: a step's model call answered, and its response is recorded.</summary>
public sealed record ModelCompletedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "model.completed";

    /// <summary>The model that answered, <c>connection/model</c>, where known.</summary>
    public string? Model { get; init; }

    /// <summary>The tokens and cost of the call; null values are unknown, not zero.</summary>
    public required StepUsage Usage { get; init; }

    /// <summary>How long the call took.</summary>
    public TimeSpan Latency { get; init; }

    /// <summary>Why the model stopped.</summary>
    public string? FinishReason { get; init; }

    /// <summary>The attempts the gateway made.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Whether a fallback model answered.</summary>
    public bool FailedOver { get; init; }
}
