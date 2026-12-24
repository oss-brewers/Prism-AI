using Microsoft.Extensions.AI;
using Prism.Agents.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools;

/// <summary>Chooses, before each step, which of an agent's tools the model is offered (design 06, section 6; TOOL-9). A selector narrows and
/// never adds: a tool outside the agent's set cannot be selected, and a call to a tool that was not offered is denied at screening. The
/// selection is recorded with the step's response, so that a replayed step never asks the selector again.</summary>
public interface IToolSelector
{
    /// <summary>Selects the tools of a step.</summary>
    /// <param name="context">The run, the step, its messages and the agent's tools.</param>
    /// <param name="ct">Cancels the selection.</param>
    /// <returns>The selection.</returns>
    ValueTask<ToolSelection> SelectAsync(ToolSelectionContext context, CancellationToken ct);
}

/// <summary>What a selector is told about a step (design 06, section 6).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent.</param>
/// <param name="Step">The step.</param>
/// <param name="Messages">The messages the model is about to be sent, in order.</param>
/// <param name="Tools">The agent's tools, from which the selection is made.</param>
public sealed record ToolSelectionContext(TenantId Tenant, RunId Run, string Agent, int Step, IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ToolDescriptor> Tools);

/// <summary>The tools a selector chose for a step: every tool of the agent, or those named. A name outside the agent's set is ignored, so a
/// selection never adds a tool. Equal by value.</summary>
public sealed record ToolSelection
{
    private readonly IReadOnlyList<string>? _tools;

    private ToolSelection(IReadOnlyList<string>? tools) => _tools = tools;

    /// <summary>Every tool of the agent.</summary>
    public static ToolSelection All { get; } = new((IReadOnlyList<string>?)null);

    /// <summary>No tool: the model answers from what it has.</summary>
    public static ToolSelection None { get; } = new([]);

    /// <summary>The tools chosen, by name; every tool of the agent when null.</summary>
    public IReadOnlyList<string>? Tools => _tools;

    /// <summary>Only the tools named.</summary>
    /// <param name="tools">The tools' names.</param>
    /// <returns>The selection.</returns>
    public static ToolSelection Only(params IEnumerable<string> tools) => new(Frozen.List(tools));

    /// <summary>Whether the selection offers a tool.</summary>
    /// <param name="tool">The tool's name.</param>
    /// <returns>Whether it is offered.</returns>
    public bool Offers(string tool) => _tools is null || _tools.Contains(tool, StringComparer.Ordinal);

    /// <inheritdoc />
    public bool Equals(ToolSelection? other) =>
        other is not null && (_tools is null ? other._tools is null : other._tools is not null && _tools.SequenceEqual(other._tools, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => _tools?.Count ?? -1;
}

/// <summary>What a step offers when its agent's selector fails (design 06, section 6): screening never lets a failure widen what it allows, so
/// the choice is between the agent's whole set, which it was built and approved with, and no tool.</summary>
public enum ToolSelectorFailure
{
    /// <summary>No tool is offered for the step.</summary>
    OfferNone,

    /// <summary>Every tool of the agent is offered for the step.</summary>
    OfferAll,
}
