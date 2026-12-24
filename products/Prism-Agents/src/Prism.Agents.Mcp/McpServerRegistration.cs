using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Prism.Agents.Tools;

namespace Prism.Agents.Mcp;

/// <summary>An MCP server whose tools an agent may be given (design 06, section 7; TOOL-5): its name, how it is reached, the secret references of
/// the headers its requests carry and of a process's environment, the risk class of a tool its settings do not classify, the settings of its tools, and the hash of the tool
/// list an operator reviewed. Settings hold references to secrets, never secrets (SEC-4).</summary>
public sealed record McpServerRegistration
{
    /// <summary>The server's name: a lower-case letter, then up to 31 lower-case letters, digits and single underscores. Its tools are offered as
    /// <c>&lt;name&gt;__&lt;tool&gt;</c>, so that two servers' tools cannot collide.</summary>
    public required string Name { get; init; }

    /// <summary>How the server is reached.</summary>
    public required McpTransportKind Transport { get; init; }

    /// <summary>The server's address, for <see cref="McpTransportKind.StreamableHttp"/>: an absolute http or https address, which the outbound
    /// guard checks when the server is registered and at every connection.</summary>
    public Uri? Url { get; init; }

    /// <summary>The command, for <see cref="McpTransportKind.Stdio"/>: one the operator lists in <c>Prism:Agents:Mcp:StdioCommands</c>.</summary>
    public string? Command { get; init; }

    /// <summary>The command's arguments.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The headers each request carries, by header name, each the name of a secret that is fetched through the host's secret provider
    /// when a connection is made (SEC-4, SEC-12). Never a value.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The variables of a <see cref="McpTransportKind.Stdio"/> server's environment beyond the minimum it starts with (<c>PATH</c> and
    /// <c>HOME</c>, and on Windows what a process needs to start), by variable name, each the name of a secret that is fetched through the host's
    /// secret provider when the process is started. Never a value: the server inherits nothing else of the host's environment (WP-9.4, R-17).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Lets this server, alone, be reached over plain <c>http</c> where <c>Prism:Agents:Http:Outbound:RequireTls</c> requires TLS
    /// (NFR-SEC-1: a plain-text connection needs a setting on that connection). Plain http is then allowed to the host of <see cref="Url"/> only,
    /// never on a redirect from https, and the host's log names the server when its provider is made. Off by default.</summary>
    public bool AllowPlainHttp { get; init; }

    /// <summary>Where the header secrets are resolved: in the tenant's scope (the default) or the deployment's.</summary>
    public McpCredentialScope CredentialScope { get; init; }

    /// <summary>The risk class of a tool that its settings do not classify. Required: an MCP tool must have one (TOOL-6).</summary>
    public required ToolRisk DefaultRisk { get; init; }

    /// <summary>The settings of the server's tools, by the name the server gives each.</summary>
    public IReadOnlyDictionary<string, McpToolSettings> Tools { get; init; } = new Dictionary<string, McpToolSettings>();

    /// <summary>The tools that may be offered, by the server's names; every tool the server lists when null.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The hash of the tool list an operator reviewed (<c>sha256:</c> and 64 hexadecimal digits): when the server lists anything else, its tools
    /// are withheld until the pin is renewed. No pin when null.</summary>
    public string? PinnedToolsHash { get; init; }

    /// <summary>A stamp of every member, which changes whenever one does: a connection made for another stamp is never reused.</summary>
    internal string Stamp
    {
        get
        {
            var text = new StringBuilder();
            void Add(string? value) => text.Append(value?.Length.ToString(CultureInfo.InvariantCulture) ?? "-").Append(':').Append(value).Append('|');
            Add(Name);
            Add(Transport.ToString());
            Add(Url?.AbsoluteUri);
            Add(Command);
            foreach (var argument in Arguments)
            {
                Add(argument);
            }

            Add("headers");
            foreach (var (header, secret) in Headers.OrderBy(h => h.Key, StringComparer.Ordinal))
            {
                Add(header);
                Add(secret);
            }

            Add("environment");
            foreach (var (variable, secret) in Environment.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                Add(variable);
                Add(secret);
            }

            Add(AllowPlainHttp ? "plain" : "tls");
            Add(CredentialScope.ToString());
            Add(DefaultRisk.ToString());
            Add("tools");
            foreach (var (tool, settings) in Tools.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                Add(tool);
                Add(string.Create(CultureInfo.InvariantCulture, $"{settings.Risk}/{settings.Timeout?.Ticks}/{settings.Enabled}/{settings.MaxResultBytes}/{settings.OnOverflow}"));
            }

            Add("allowed");
            foreach (var tool in AllowedTools ?? ["*"])
            {
                Add(tool);
            }

            Add(PinnedToolsHash);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
        }
    }
}
