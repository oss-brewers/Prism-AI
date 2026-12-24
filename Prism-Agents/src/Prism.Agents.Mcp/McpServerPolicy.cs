using System.Net;
using System.Net.Sockets;
using Prism.Agents.Security;

namespace Prism.Agents.Mcp;

/// <summary>What an MCP server may be (design 06, sections 7 and 8): a name its tools can be offered under, a known transport, a risk class for
/// its tools; an http or https address that the outbound guard would let through; a stdio command only when the operator allows stdio and
/// lists the command.</summary>
internal static class McpServerPolicy
{
    /// <summary>Why the command may not be started, or null.</summary>
    public static string? StdioProblem(string? command, McpOptions options)
    {
        if (!options.AllowStdio)
        {
            return $"MCP servers started as processes are not allowed on this host: the operator sets {McpOptions.SectionName}:AllowStdio.";
        }

        return string.IsNullOrWhiteSpace(command) || !options.StdioCommands.Contains(command, StringComparer.Ordinal)
            ? $"The command '{command}' is not one the operator lists in {McpOptions.SectionName}:StdioCommands."
            : null;
    }

    /// <summary>Every problem of a registration that can be seen without connecting, each with its setting.</summary>
    public static IReadOnlyList<ConfigurationError> Problems(McpServerRegistration server, McpOptions options)
    {
        var problems = new List<ConfigurationError>();
        var setting = $"{McpOptions.SectionName}:Servers:{server.Name}";
        void Add(string member, string message, string fix) => problems.Add(new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, $"{setting}:{member}", message, fix));
        if (!McpToolNames.IsServerName(server.Name))
        {
            Add("Name", $"'{server.Name}' is not a name an MCP server's tools can be offered under.", "Use a lower-case letter, then up to 31 lower-case letters, digits and single underscores.");
        }

        if (!Enum.IsDefined(server.Transport))
        {
            Add("Transport", $"'{server.Transport}' is not a transport.", "Use Stdio or StreamableHttp.");
        }

        if (!Enum.IsDefined(server.DefaultRisk))
        {
            Add("DefaultRisk", $"'{server.DefaultRisk}' is not a risk class.", "Use ReadOnly, StateChanging or Destructive.");
        }

        if (server.Transport == McpTransportKind.Stdio && StdioProblem(server.Command, options) is { } stdio)
        {
            Add("Command", stdio, "Allow stdio and list the command, or reach the server over Streamable HTTP.");
        }

        if (server.Transport == McpTransportKind.StreamableHttp && (server.Url is not { IsAbsoluteUri: true } url || url.Scheme is not ("http" or "https")))
        {
            Add("Url", "An MCP server over Streamable HTTP has an absolute http or https address.", "Set the server's address, such as https://mcp.example.com/mcp.");
        }

        foreach (var (header, reference) in server.Headers)
        {
            if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(reference))
            {
                Add($"Headers:{header}", "A header names the secret that holds its value.", "Give each header the name of a secret of the host's secret provider; never a value.");
            }
        }

        foreach (var (variable, reference) in server.Environment)
        {
            if (server.Transport != McpTransportKind.Stdio)
            {
                Add($"Environment:{variable}", "Only a server started as a process has an environment.", "Remove the variable, or start the server over stdio.");
            }
            else if (!IsVariableName(variable) || string.IsNullOrWhiteSpace(reference))
            {
                Add($"Environment:{variable}", "A variable has a name of letters, digits and underscores, and names the secret that holds its value.",
                    "Give each variable the name of a secret of the host's secret provider; never a value.");
            }
        }

        if (server.AllowPlainHttp && server.Transport != McpTransportKind.StreamableHttp)
        {
            Add("AllowPlainHttp", "Only a server over Streamable HTTP has a connection that could be plain text.", "Remove the setting.");
        }

        foreach (var (tool, settings) in server.Tools)
        {
            if (settings.Timeout is { } timeout && timeout <= TimeSpan.Zero)
            {
                Add($"Tools:{tool}:Timeout", "A tool's timeout is positive.", "Remove the timeout, or give a positive one.");
            }

            if (settings.MaxResultBytes is <= 0)
            {
                Add($"Tools:{tool}:MaxResultBytes", "A tool's result limit is positive.", "Remove the limit, or give a positive one.");
            }
        }

        return problems;
    }

    // A portable environment variable's name.
    private static bool IsVariableName(string name) =>
        name.Length is > 0 and <= 128 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Checks an HTTP server's address as the outbound guard would when the server is registered: the host is allowed by name, or
    /// every address it resolves to is public, or the deployment allows private networks. The guard checks it again at every connection.</summary>
    /// <exception cref="OutboundBlockedException">The guard would refuse the address.</exception>
    public static async Task CheckAddressAsync(McpServerRegistration server, OutboundHttpOptions outbound, CancellationToken ct)
    {
        if (server.Transport != McpTransportKind.StreamableHttp || server.Url is not { } url)
        {
            return;
        }

        if (outbound.RequireTls && !server.AllowPlainHttp && url.Scheme != "https")
        {
            throw new OutboundBlockedException(OutboundBlockReason.TlsRequired, url.Host,
                $"The MCP server '{server.Name}' is reached over http where TLS is required; the operator may set the registration's AllowPlainHttp.");
        }

        if (outbound.AllowPrivateNetworks || outbound.AllowedHostsFor(McpClientConnector.Purpose(server)).Any(h => string.Equals(h.TrimEnd('.'), url.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(url.Host.Trim('[', ']'), out var literal) ? [literal] : await Dns.GetHostAddressesAsync(url.DnsSafeHost, ct);
        }
        catch (SocketException)
        {
            // A name that does not resolve now is checked again by the guard when a connection is made.
            return;
        }

        if (addresses.Length > 0 && !addresses.All(PublicAddress.IsPublic))
        {
            throw new OutboundBlockedException(OutboundBlockReason.Address, url.Host,
                $"The MCP server '{server.Name}' is at an address that is not public; the operator may add its host to {OutboundHttpOptions.Section}:AllowedHostsByPurpose:mcp.");
        }
    }
}
