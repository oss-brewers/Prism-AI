using System.Text.Json;
using Prism.Agents.Runs;

namespace Prism.Agents.Hosting;

/// <summary>How a run ended, as <see cref="StepOutcome.Finished"/> reports it to the run host (design 08, section 1; design 04, section 6). A
/// run that ended in a step's commit has its end in its record already; one that ended before a step could be committed, such as on a failed
/// model call, has it written by the host's projection (<c>RunProjection.End</c>).</summary>
public sealed record RunCompletion
{
    /// <summary>The terminal status: completed, failed or cancelled.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>Why the run ended.</summary>
    public required RunEndReason Reason { get; init; }

    /// <summary>The final answer's text, where there is one.</summary>
    public string? Output { get; init; }

    /// <summary>The structured output, where the agent declares one.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>The error, for a run that did not complete.</summary>
    public AgentError? Error { get; init; }
}
