using System.Text.Json;
using Prism.Agents.Storage;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>One call as screening sees it (design 06, section 3): the run and its agent, the step and the call, the tool it names, the
/// arguments as the stages so far have left them, and the tools the step offered. A stage that changes the arguments hands the next stage a
/// copy with the new ones.</summary>
internal sealed record ToolScreeningCall
{
    /// <summary>The run, with its tenant, its user, its settings version and whether it is a dry run.</summary>
    public required RunRecord Run { get; init; }

    /// <summary>The agent whose step requested the call, at the run's version.</summary>
    public required AgentDefinition Agent { get; init; }

    /// <summary>The step.</summary>
    public required int Step { get; init; }

    /// <summary>The provider's identifier of the call.</summary>
    public required string CallId { get; init; }

    /// <summary>The call's place in the response.</summary>
    public int Ordinal { get; init; }

    /// <summary>The tool the call names.</summary>
    public required string Tool { get; init; }

    /// <summary>The agent's tool of that name; null when the agent has none.</summary>
    public ToolBinding? Binding { get; init; }

    /// <summary>The arguments the model gave.</summary>
    public required JsonElement ModelArguments { get; init; }

    /// <summary>The arguments as the stages so far have left them.</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>Where the call came from.</summary>
    public ToolCallOrigin Origin { get; init; }

    /// <summary>The tools the step offered the model, by name; every tool of the agent when null (design 06, section 6).</summary>
    public IReadOnlySet<string>? Offered { get; init; }

    /// <summary>The host's services.</summary>
    public required IServiceProvider Services { get; init; }
}

/// <summary>A stage of screening (design 06, section 3): it judges one call and answers with a verdict. A stage that throws, or does not answer
/// within the stage's time, denies the call (SEC-9).</summary>
internal interface IToolScreeningStage
{
    /// <summary>The stage's name, which a denial for its failure names.</summary>
    string Name { get; }

    /// <summary>The code of a denial when the stage fails or does not answer: <c>policy.unavailable</c>, or <c>guardrail.unavailable</c> for a
    /// guardrail (design 06, sections 3 and 9).</summary>
    string FailureCode => AgentErrorCodes.PolicyUnavailable;

    /// <summary>How long the stage may take for a call: the standard time of a stage, unless the stage runs checks of its own, each with that time
    /// (the tool-call guardrails, WP-2.8).</summary>
    /// <param name="call">The call.</param>
    /// <param name="standard">The standard time of a stage.</param>
    /// <returns>The stage's time for the call.</returns>
    TimeSpan TimeLimit(ToolScreeningCall call, TimeSpan standard) => standard;

    /// <summary>Judges a call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="ct">Cancelled when the stage's time is up, or the step is cancelled.</param>
    /// <returns>The verdict.</returns>
    ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct);
}
