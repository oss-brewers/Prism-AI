using System.Text.Json;
using Prism.Agents.Runs;

namespace Prism.Agents.Storage;

/// <summary>How a run ended, as its record keeps it (design 02, section 4.4).</summary>
public sealed record RunEnd
{
    /// <summary>Why the run ended.</summary>
    public required RunEndReason Reason { get; init; }

    /// <summary>The terminal status: completed, failed or cancelled.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>The final answer's text, where there is one.</summary>
    public string? Output { get; init; }

    /// <summary>The structured output, where the agent declares one.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>The error, for a run that did not complete.</summary>
    public AgentError? Error { get; init; }
}
