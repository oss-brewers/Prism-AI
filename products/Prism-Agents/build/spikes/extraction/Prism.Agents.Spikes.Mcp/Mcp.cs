using Microsoft.Extensions.AI;
using Prism.Agents.Spikes.Net;
using Prism.Agents.Spikes.Tools;
using Prism.Agents.Tenancy;
using ToolDescriptor = Prism.Agents.Tools.ToolDescriptor;
using ToolRisk = Prism.Agents.Tools.ToolRisk;

// Lifted from Prism-RAG src/BuildingBlocks/PrismRag.AI/Agents/Mcp.cs. What changed is marked "Spike:".
namespace Prism.Agents.Spikes.Mcp;

/// <summary>The transports an MCP server is reached by (FR-TOOL-010).</summary>
public static class McpTransports
{
    /// <summary>Streamable HTTP, falling back to SSE.</summary>
    public const string Http = "http";

    /// <summary>HTTP with server-sent events only.</summary>
    public const string Sse = "sse";

    /// <summary>A process the host starts, when the operator allows it.</summary>
    public const string Stdio = "stdio";

    /// <summary>Every transport.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Http, Sse, Stdio };
}

/// <summary>The operator's settings of MCP servers, under <see cref="Section"/>.</summary>
public sealed class McpOptions
{
    /// <summary>The configuration section.</summary>
    // Spike: PrismRag:Agents:Mcp became Prism:Agents:Mcp (design 06 section 7).
    public const string Section = "Prism:Agents:Mcp";

    /// <summary>Whether a workspace may register a server the host starts as a process; off by default.</summary>
    public bool AllowStdio { get; set; }

    /// <summary>The commands such a server may be started with, when stdio is allowed.</summary>
    public IList<string> StdioCommands { get; } = [];

    /// <summary>How long an unused connection is kept.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a tool call may take unless the server's settings say otherwise.</summary>
    public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a server's tool list is used before it is listed again. A server with sessions also announces a change,
    /// which clears the list at once; a stateless one cannot, so this bounds how stale its list gets.
    /// </summary>
    public TimeSpan ToolListRefresh { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>The settings of one tool of an MCP server.</summary>
/// <param name="TimeoutMs">How long a call may take; the operator's default when none is given.</param>
/// <param name="RequireApproval">Whether a call waits for a person's approval.</param>
/// <param name="Enabled">Whether agents may use the tool.</param>
public sealed record McpToolSettings(int? TimeoutMs = null, bool RequireApproval = false, bool Enabled = true);

/// <summary>
/// An MCP server of a workspace, as a connection needs it: its transport and address or command, its headers with their
/// secrets revealed, and its tools' settings. <see cref="Version"/> changes with any of them, so a connection made with
/// an earlier version is not reused.
/// </summary>
// Spike: "WorkspaceId Workspace" became "TenantId Tenant": the pool keys a connection by it, so one tenant's connection never serves another
// (TEN-7).
public sealed record McpServerSettings(Guid Id, TenantId Tenant, string Name, string Transport)
{
    /// <summary>The risk class of a tool of the server that its settings give none.</summary>
    // Spike: added. WP-1.1's ToolDescriptor requires a risk class, which Prism-RAG's descriptor did not have; design 06 section 7 makes
    // it a required member of the registration. The spike defaults it to the most restrictive class so that the lifted tests need no change.
    public ToolRisk DefaultRisk { get; init; } = ToolRisk.Destructive;

    /// <summary>The address, for an HTTP transport.</summary>
    public Uri? Url { get; init; }

    /// <summary>The command, for stdio.</summary>
    public string? Command { get; init; }

    /// <summary>The command's arguments.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The headers sent with each request, their values revealed.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The settings of the server's tools, by name.</summary>
    public IReadOnlyDictionary<string, McpToolSettings> Tools { get; init; } = new Dictionary<string, McpToolSettings>();

    /// <summary>A stamp of the settings, which changes whenever they do.</summary>
    public string Version { get; init; } = string.Empty;
}

/// <summary>Finds a workspace's MCP server by its name or id, its secrets revealed for a connection. The Agents module implements it.</summary>
public interface IMcpServerDirectory
{
    /// <summary>The server, or null when the workspace has none of that name or id.</summary>
    Task<McpServerSettings?> FindAsync(string server, CancellationToken cancellationToken);
}

/// <summary>Connects to MCP servers and makes their tools (FR-TOOL-010, FR-TOOL-011). The MCP plugin implements it.</summary>
public interface IMcpToolSource
{
    /// <summary>The server's tools as the model may call them, those named or all that are enabled, each with its timeout and approval.</summary>
    ValueTask<IReadOnlyList<AITool>> CreateAsync(McpServerSettings server, IReadOnlyCollection<string>? tools, CancellationToken cancellationToken);

    /// <summary>What the server's tools are, as the server lists them.</summary>
    Task<IReadOnlyList<ToolDescriptor>> ListAsync(McpServerSettings server, CancellationToken cancellationToken);
}

/// <summary>
/// What an MCP server may be (NFR-SEC-010): an http or https address that does not resolve to a private address unless
/// the operator allowed the host; a stdio command only when the operator allows stdio and lists the command.
/// </summary>
public static class McpUrlPolicy
{
    /// <summary>Why the command may not be started, or null.</summary>
    public static string? StdioProblem(string? command, McpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.AllowStdio)
        {
            return $"MCP servers started as processes are not allowed on this host: the operator sets {McpOptions.Section}:AllowStdio.";
        }

        return string.IsNullOrWhiteSpace(command) || !options.StdioCommands.Contains(command, StringComparer.Ordinal)
            ? $"The command '{command}' is not one the operator lists in {McpOptions.Section}:StdioCommands."
            : null;
    }

    /// <summary>Why the address may not be used, or null; private addresses are refused unless allowed.</summary>
    public static async Task<string?> UrlProblemAsync(Uri? url, OutboundHttpOptions outbound, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outbound);
        if (url is null || !url.IsAbsoluteUri || url.Scheme is not ("http" or "https"))
        {
            return "An MCP server's address is an absolute http or https address.";
        }

        if (outbound.AllowPrivateNetworks || outbound.AllowedHosts.Any(host => string.Equals(host, url.Host, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        System.Net.IPAddress[] addresses;
        try
        {
            addresses = System.Net.IPAddress.TryParse(url.Host, out var literal) ? [literal] : await System.Net.Dns.GetHostAddressesAsync(url.Host, cancellationToken).ConfigureAwait(false);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return $"The host '{url.Host}' cannot be resolved.";
        }

        return addresses.Any(SsrfGuard.IsPrivate) // Spike: PrismRag.Infrastructure.Resilience.SsrfGuard became the outbound guard spike's.

            ? $"'{url.Host}' is a private address, which an MCP server may not be at unless the operator adds it to {OutboundHttpOptions.Section}:AllowedHosts."
            : null;
    }
}
