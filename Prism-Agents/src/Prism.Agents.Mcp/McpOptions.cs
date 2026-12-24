using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Prism.Agents.Mcp;

/// <summary>The operator's settings of the MCP client, under <c>Prism:Agents:Mcp</c> (design 06, section 7; design 11, section 8).</summary>
public sealed class McpOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Prism:Agents:Mcp";

    /// <summary>Whether an MCP server may be a process the host starts. Off by default: a stdio server runs on the host, with its rights.</summary>
    public bool AllowStdio { get; set; }

    /// <summary>The commands such a server may be started with, when <see cref="AllowStdio"/> is on; compared exactly.</summary>
    public IList<string> StdioCommands { get; set; } = [];

    /// <summary>How long an unused connection is kept before the reaper closes it. Positive. Default: 5 minutes.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a server's tool list is used before it is listed again, for a server that does not announce a change. Positive.
    /// Default: 1 minute.</summary>
    public TimeSpan ToolListRefresh { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long a connection, its handshake included, may take to be made. Positive, at most 5 minutes. Default: 30 seconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many connections to MCP servers one tenant may hold at once. At least 1. Default: 16.</summary>
    public int MaxConnectionsPerTenant { get; set; } = 16;

    /// <summary>The longest description of a server's tool that the model is shown, in characters; a longer one is cut. 64 to 8192. Default: 1024.</summary>
    public int MaxDescriptionLength { get; set; } = 1024;

    /// <summary>How often the reaper looks for idle and aged connections. Positive. Default: 30 seconds.</summary>
    public TimeSpan ReaperInterval { get; set; } = TimeSpan.FromSeconds(30);

    // Reads the section by hand: the package references the configuration abstractions alone (implementation plan 00, section 3.1). A value
    // that does not parse is left as it was, and the validator reports what is then out of range.
    internal void Bind(IConfiguration section)
    {
        if (bool.TryParse(section[nameof(AllowStdio)], out var allow))
        {
            AllowStdio = allow;
        }

        var commands = section.GetSection(nameof(StdioCommands)).GetChildren().Select(c => c.Value).OfType<string>().ToList();
        if (commands.Count > 0)
        {
            StdioCommands = commands;
        }

        IdleTimeout = Time(section[nameof(IdleTimeout)], IdleTimeout);
        ToolListRefresh = Time(section[nameof(ToolListRefresh)], ToolListRefresh);
        ConnectTimeout = Time(section[nameof(ConnectTimeout)], ConnectTimeout);
        ReaperInterval = Time(section[nameof(ReaperInterval)], ReaperInterval);
        MaxConnectionsPerTenant = Number(section[nameof(MaxConnectionsPerTenant)], MaxConnectionsPerTenant);
        MaxDescriptionLength = Number(section[nameof(MaxDescriptionLength)], MaxDescriptionLength);
    }

    private static TimeSpan Time(string? value, TimeSpan fallback) => TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static int Number(string? value, int fallback) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
}
