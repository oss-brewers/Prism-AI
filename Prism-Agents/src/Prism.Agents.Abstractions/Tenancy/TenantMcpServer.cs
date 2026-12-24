using Prism.Agents.Internal;
using Prism.Agents.Tools;

namespace Prism.Agents.Tenancy;

/// <summary>An MCP server a tenant registers in its own settings (design 09, section 2; design 06, section 7; TOOL-5): over Streamable HTTP only,
/// since a stdio server is a process on the host and the operator's alone. Its address passes the outbound guard when it is registered and at
/// every connection, and its host must be one the deployment lists (<c>Prism:Agents:Tools:McpServerHosts</c>): a tenant's servers are the
/// intersection of its list and the deployment's. Its header values are references to secrets, read in the tenant's own scope. Equal by value.</summary>
public sealed record TenantMcpServer
{
    private readonly IReadOnlyDictionary<string, string> _headers = Frozen.Headers(new Dictionary<string, string>());
    private readonly IReadOnlyList<string>? _allowedTools;

    /// <summary>The server's name, by which an agent's tools from it are named <c>&lt;name&gt;__&lt;tool&gt;</c>.</summary>
    public required string Name { get; init; }

    /// <summary>The server's absolute address.</summary>
    public required Uri Url { get; init; }

    /// <summary>Request headers: each value is a reference to a secret, never the secret.</summary>
    public IReadOnlyDictionary<string, string> Headers { get => _headers; init => _headers = Frozen.Headers(value); }

    /// <summary>The risk class of the server's tools; a server's own annotation may raise a tool's class, never lower it. Default: destructive.</summary>
    public ToolRisk DefaultRisk { get; init; } = ToolRisk.Destructive;

    /// <summary>The tools of the server that are offered, by the server's names; every tool it lists when null.</summary>
    public IReadOnlyList<string>? AllowedTools { get => _allowedTools; init => _allowedTools = value is null ? null : Frozen.List(value); }

    /// <summary>The pin of the reviewed tool list (<c>sha256:</c>…); a server that later lists something else has its tools withheld.</summary>
    public string? PinnedToolsHash { get; init; }

    /// <inheritdoc />
    public bool Equals(TenantMcpServer? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && Url == other.Url && DefaultRisk == other.DefaultRisk
        && string.Equals(PinnedToolsHash, other.PinnedToolsHash, StringComparison.Ordinal) && Frozen.SameMap(Headers, other.Headers)
        && (AllowedTools is null ? other.AllowedTools is null : other.AllowedTools is not null && AllowedTools.SequenceEqual(other.AllowedTools, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Url, DefaultRisk);
}
