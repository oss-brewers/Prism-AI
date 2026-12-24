using Prism.Agents.Tools;

namespace Prism.Agents.Mcp;

/// <summary>The operator's settings of one tool of an MCP server (design 06, section 7). A tool with no settings takes the server's
/// <see cref="McpServerRegistration.DefaultRisk"/>, the deployment's tool timeout and the descriptor's result limits. Whether a call waits for
/// approval is a rule of the agent's approval policy, which names the tool as it is offered (<c>&lt;server&gt;__&lt;tool&gt;</c>) or its risk
/// class (ADR-007): it is not a setting of the tool.</summary>
/// <param name="Risk">The tool's risk class, in place of the server's default; an annotation of the server's may raise it and never lowers it.</param>
/// <param name="Timeout">How long a call may take; the deployment's <c>Prism:Agents:Tools:DefaultTimeout</c> when null.</param>
/// <param name="Enabled">Whether the tool is offered at all. Default: true.</param>
public sealed record McpToolSettings(ToolRisk? Risk = null, TimeSpan? Timeout = null, bool Enabled = true)
{
    /// <summary>The largest result the model receives, in bytes; the descriptor's default (64 KiB) when null.</summary>
    public int? MaxResultBytes { get; init; }

    /// <summary>What happens to a larger result; the descriptor's default (<see cref="ResultOverflow.Truncate"/>) when null.</summary>
    public ResultOverflow? OnOverflow { get; init; }
}
