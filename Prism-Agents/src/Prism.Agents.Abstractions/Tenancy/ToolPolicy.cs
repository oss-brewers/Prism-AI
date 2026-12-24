using Prism.Agents.Internal;
using Prism.Agents.Tools;

namespace Prism.Agents.Tenancy;

/// <summary>Which tools a tenant permits (design 09, section 2): an allow-list and the highest risk class; the provider-run tools it permits; its
/// own MCP servers; and the hosts its agents' <c>http_fetch</c> may reach. Equal by value.</summary>
public sealed record ToolPolicy
{
    private readonly IReadOnlyList<string>? _allowed;
    private readonly IReadOnlyList<HostedToolKind> _hostedTools = [];
    private readonly IReadOnlyList<TenantMcpServer> _mcpServers = [];
    private readonly IReadOnlyList<string>? _httpFetchHosts;

    /// <summary>The tools the tenant permits, by name; every tool when null.</summary>
    public IReadOnlyList<string>? Allowed { get => _allowed; init => _allowed = value is null ? null : Frozen.List(value); }

    /// <summary>The highest risk class the tenant permits. Default: <see cref="ToolRisk.Destructive"/>, every class, which sets no limit of the
    /// tenant's own: the deployment's applies.</summary>
    public ToolRisk MaxRisk { get; init; } = ToolRisk.Destructive;

    /// <summary>The kinds of tool a model's provider runs itself that the tenant permits (design 05, section 10; SBX-15): none by default, since
    /// such a tool runs outside the tool pipeline, the sandbox, the outbound guard and approval. An agent offers one only where its definition
    /// enables it as well (WP-6.10).</summary>
    public IReadOnlyList<HostedToolKind> HostedTools { get => _hostedTools; init => _hostedTools = Frozen.List(value); }

    /// <summary>The tenant's own MCP servers (design 09, section 2; design 06, section 7), over Streamable HTTP, each named once: none by default.
    /// A server whose host the deployment does not list (<c>Prism:Agents:Tools:McpServerHosts</c>) is refused when written and left out when read.
    /// An agent takes a server's tools through the MCP package's directory of tenant servers, for the run's tenant.</summary>
    public IReadOnlyList<TenantMcpServer> McpServers { get => _mcpServers; init => _mcpServers = Frozen.List(value); }

    /// <summary>The hosts the tenant's agents' <c>http_fetch</c> may reach, among those the tool was added with (design 09, section 2: an
    /// allow-list of outbound hosts is the intersection of the deployment's and the tenant's); every host the tool was added with when null. A
    /// host is compared as <c>http_fetch</c> compares its own: exactly, ignoring case, or under a <c>*.</c> entry of the tool's.</summary>
    public IReadOnlyList<string>? HttpFetchHosts { get => _httpFetchHosts; init => _httpFetchHosts = value is null ? null : Frozen.List(value); }

    /// <summary>Whether the policy permits a tool.</summary>
    /// <param name="tool">The tool's descriptor.</param>
    /// <returns>Whether the tenant may use it.</returns>
    public bool Permits(ToolDescriptor tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return tool.Risk <= MaxRisk && (Allowed is null || Allowed.Contains(tool.Name, StringComparer.Ordinal));
    }

    /// <inheritdoc />
    public bool Equals(ToolPolicy? other) =>
        other is not null && MaxRisk == other.MaxRisk && HostedTools.SequenceEqual(other.HostedTools)
        && (Allowed is null ? other.Allowed is null : other.Allowed is not null && Allowed.SequenceEqual(other.Allowed, StringComparer.Ordinal))
        && McpServers.SequenceEqual(other.McpServers)
        && (HttpFetchHosts is null ? other.HttpFetchHosts is null : other.HttpFetchHosts is not null && HttpFetchHosts.SequenceEqual(other.HttpFetchHosts, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(MaxRisk, Allowed?.Count);
}
