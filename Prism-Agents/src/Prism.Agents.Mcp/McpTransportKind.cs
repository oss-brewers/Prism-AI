namespace Prism.Agents.Mcp;

/// <summary>How an MCP server is reached (design 06, section 7).</summary>
public enum McpTransportKind
{
    /// <summary>A process on the host, over its standard input and output; the operator's alone, allowed by <c>Prism:Agents:Mcp:AllowStdio</c>
    /// and <c>StdioCommands</c>.</summary>
    Stdio = 0,

    /// <summary>Streamable HTTP, through the outbound guard.</summary>
    StreamableHttp = 1,
}
