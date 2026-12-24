using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;

namespace Prism.Agents.Runs;

/// <summary>What a model was sent at one step of a run, rebuilt from the run's journal and stores (design 11, section 6; OBS-6): the agent
/// version's instructions, the history as the context strategy left it, the context items, the tools offered, the parameters, and the response
/// received. A part that could not be rebuilt exactly is named in <see cref="Gaps"/> with the reason; nothing is invented in its place.</summary>
public sealed record StepReconstruction
{
    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The step's index, from 0.</summary>
    public required int Step { get; init; }

    /// <summary>The agent that made the step's model call.</summary>
    public required string AgentName { get; init; }

    /// <summary>The agent's version, as the run started with it.</summary>
    public required string AgentVersion { get; init; }

    /// <summary>The instructions the model was given; null when the agent's version is gone and the stores do not hold them.</summary>
    public string? Instructions { get; init; }

    /// <summary>The messages the model was sent, in order: the history as the context strategy left it, each tool result in its data block,
    /// then each context provider's block.</summary>
    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    /// <summary>The tools the model was offered, in the agent's order.</summary>
    public required IReadOnlyList<StepToolDeclaration> Tools { get; init; }

    /// <summary>The parameters of the call as Prism-Agents set them (temperature, the output limit and the others), as JSON; null when the step
    /// recorded none.</summary>
    public JsonElement? Parameters { get; init; }

    /// <summary>The model's response, as the journal holds it.</summary>
    public required ModelResponseRecord Response { get; init; }

    /// <summary>The step's request manifest, as recorded.</summary>
    public JsonElement? Manifest { get; init; }

    /// <summary>The parts that could not be rebuilt exactly, each with its reason; empty when the reconstruction is exact.</summary>
    public required IReadOnlyList<ReconstructionGap> Gaps { get; init; }

    /// <summary>Whether every part was rebuilt exactly.</summary>
    public bool IsExact => Gaps.Count == 0;
}

/// <summary>A tool a step offered the model.</summary>
/// <param name="Name">The tool's name.</param>
/// <param name="Description">Its description; null when the agent's version is gone.</param>
/// <param name="ParameterSchema">The JSON schema of its arguments; null when the agent's version is gone.</param>
public sealed record StepToolDeclaration(string Name, string? Description, JsonElement? ParameterSchema);

/// <summary>A part of a reconstructed step that could not be rebuilt exactly.</summary>
/// <param name="Part">The part.</param>
/// <param name="Reason">Why, such as content deleted by retention, content stored redacted, or a version that is gone.</param>
public sealed record ReconstructionGap(ReconstructedPart Part, string Reason);

/// <summary>The parts of a reconstructed step.</summary>
public enum ReconstructedPart
{
    /// <summary>The agent version's instructions.</summary>
    Instructions = 0,

    /// <summary>The history, as the context strategy left it.</summary>
    History = 1,

    /// <summary>What the context providers supplied.</summary>
    Context = 2,

    /// <summary>The tools offered.</summary>
    Tools = 3,

    /// <summary>The parameters of the call.</summary>
    Parameters = 4,

    /// <summary>The response received.</summary>
    Response = 5,
}
