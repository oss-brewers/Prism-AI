using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>A kind of tool that a model's provider runs itself (design 05, section 10; design 10, section 14; SBX-15). Such a tool runs outside
/// the tool pipeline, the sandbox port, the outbound guard and approval, so each kind is refused unless an agent's definition enables it and
/// the tenant's settings permit it.</summary>
public enum HostedToolKind
{
    /// <summary>The provider's code interpreter (<see cref="HostedCodeInterpreterTool"/>).</summary>
    CodeInterpreter,

    /// <summary>The provider's web search (<see cref="HostedWebSearchTool"/>).</summary>
    WebSearch,

    /// <summary>An MCP server that the provider connects to itself (<see cref="HostedMcpServerTool"/>).</summary>
    McpServer,
}

/// <summary>What Prism-Agents knows of a tool a provider runs (design 05, section 10): its kind, and the key by which two of them are the same
/// tool in a definition's equality and configuration hash. Only the three kinds of <see cref="HostedToolKind"/> are known; any other tool that is
/// not a function is not one an agent can enable.</summary>
public static class HostedTools
{
    /// <summary>The kind of a tool a provider runs.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>Its kind; null for a function or a tool of another kind.</returns>
    public static HostedToolKind? KindOf(AITool tool) => tool switch
    {
        HostedCodeInterpreterTool => HostedToolKind.CodeInterpreter,
        HostedWebSearchTool => HostedToolKind.WebSearch,
        HostedMcpServerTool => HostedToolKind.McpServer,
        _ => null,
    };

    /// <summary>The key of a tool a provider runs: its kind, and for an MCP server its name, its address and the tools it allows. Headers, which
    /// can carry a credential, are not part of it.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(AITool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return tool switch
        {
            HostedMcpServerTool mcp => string.Join('\u001f', "McpServer", mcp.ServerName, mcp.ServerAddress,
                string.Join('\u001e', (mcp.AllowedTools ?? []).Order(StringComparer.Ordinal))),
            _ => KindOf(tool)?.ToString() ?? (tool.GetType().FullName + '\u001f' + tool.Name),
        };
    }

    /// <summary>Whether two lists of tools a provider runs are the same tools, in the same order.</summary>
    /// <param name="left">One list.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether their keys are equal.</returns>
    public static bool SequenceEqual(IReadOnlyList<AITool> left, IReadOnlyList<AITool> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return left.Select(KeyOf).SequenceEqual(right.Select(KeyOf), StringComparer.Ordinal);
    }
}
