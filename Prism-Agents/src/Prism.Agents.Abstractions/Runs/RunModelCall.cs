using Prism.Agents.Storage;

namespace Prism.Agents.Runs;

/// <summary>One model call of a run, as its step's journal keeps it (design 04, section 7.3): the model that answered, the attempts, and the
/// tokens and cost.</summary>
public sealed record RunModelCall
{
    /// <summary>The step of the call.</summary>
    public required int Step { get; init; }

    /// <summary>The agent that made the call.</summary>
    public required string Agent { get; init; }

    /// <summary>The model that answered, <c>connection/model</c>, where known.</summary>
    public string? Model { get; init; }

    /// <summary>The attempts the gateway made.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Whether a fallback model answered.</summary>
    public bool FailedOver { get; init; }

    /// <summary>Why the model stopped.</summary>
    public string? FinishReason { get; init; }

    /// <summary>The tokens and cost; null values are unknown, not zero.</summary>
    public required StepUsage Usage { get; init; }

    /// <summary>When the call started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the response was complete.</summary>
    public required DateTimeOffset RespondedAt { get; init; }
}
