using System.Text.Json;

namespace Prism.Agents.Storage;

/// <summary>The model's response for a step, recorded before any call it requests is executed (design 02, section 6, T1; STA-13).</summary>
public sealed record ModelResponseRecord
{
    /// <summary>The agent that made the call.</summary>
    public required string AgentName { get; init; }

    /// <summary>The model that answered, <c>connection/model</c>, where known.</summary>
    public string? Model { get; init; }

    /// <summary>The response, as JSON.</summary>
    public required JsonElement Response { get; init; }

    /// <summary>Why the model stopped.</summary>
    public string? FinishReason { get; init; }

    /// <summary>The usage and cost of the call.</summary>
    public StepUsage Usage { get; init; } = StepUsage.Unknown;

    /// <summary>The attempts the gateway made.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Whether a fallback model answered.</summary>
    public bool FailedOver { get; init; }

    /// <summary>What the model was sent, in order, so that a step can be reconstructed (OBS-6).</summary>
    public JsonElement? RequestManifest { get; init; }

    /// <summary>When the call started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the response was complete.</summary>
    public required DateTimeOffset RespondedAt { get; init; }
}
