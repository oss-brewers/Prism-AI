namespace Prism.Agents.Security;

/// <summary>The limits of every outbound call to a destination that a model, a tool's argument or a tenant's settings chose, under
/// <c>Prism:Agents:Http:Outbound</c> (design 06, section 8; SEC-11, NFR-REL-3, NFR-SEC-1). No member turns certificate validation off.</summary>
public sealed class OutboundHttpOptions
{
    /// <summary>The configuration section: <c>Prism:Agents:Http:Outbound</c>.</summary>
    public const string Section = PrismAgentsOptions.SectionName + ":Http:Outbound";

    /// <summary>Lets calls reach private, loopback, link-local and other non-public addresses; for a closed deployment only. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Host names, compared without regard to case, that may be reached although they resolve to an address that is not public, by a
    /// client of every purpose: <c>http_fetch</c> and a tenant's model endpoint as much as the operator's own services. A destination of the
    /// operator's, such as a sandbox executor or an MCP server on the deployment's network, belongs in <see cref="AllowedHostsByPurpose"/>
    /// instead, so that a destination a model or a tenant chose cannot reach it (WP-9.4, finding R-18). A tenant can add nothing to it.</summary>
    public IList<string> AllowedHosts { get; set; } = [];

    /// <summary>Host names that may be reached although their address is not public, by the clients of one purpose alone, keyed by the purpose
    /// or by its family, the part before its first <c>:</c> (so <c>mcp</c> serves <c>mcp:orders</c>; configuration can name only a family, since
    /// it separates sections with <c>:</c>). The families of the framework are <c>sandbox</c> (the remote executor), <c>mcp</c>, <c>prism-rag</c>,
    /// <c>a2a</c>, <c>model</c> (a tenant's model endpoint, through <c>OutboundEndpointGuard</c>) and each tool's name, such as
    /// <c>http_fetch</c>. Compared without regard to case. A tenant can add nothing to it.</summary>
    public IDictionary<string, IList<string>> AllowedHostsByPurpose { get; set; } = new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether only <c>https</c> is allowed (NFR-SEC-1). Default: true. False turns plain http on for every client of the guard, which
    /// the start-up log says; a connection of the operator's that needs plain http has a setting of its own instead, such as
    /// <c>Prism:Agents:Sandbox:Remote:AllowPlainHttp</c> or an MCP registration's <c>AllowPlainHttp</c> (WP-9.4, finding R-16).</summary>
    public bool RequireTls { get; set; } = true;

    /// <summary>How long a call may take, its redirects included (NFR-REL-3). Positive, at most 10 minutes. Default: 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long opening one connection may take. Positive, at most <see cref="Timeout"/>. Default: 10 seconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The most redirects a call follows, each checked as a new destination; 0 returns a redirect as it is. From 0 to 20. Default: 5.</summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>The hosts a client of a purpose may reach although their address is not public: <see cref="AllowedHosts"/>, and the hosts that
    /// <see cref="AllowedHostsByPurpose"/> lists for the purpose and for its family.</summary>
    /// <param name="purpose">The purpose the client was made for, such as <c>mcp:orders</c>.</param>
    /// <returns>The hosts, trimmed, without a final dot, each once.</returns>
    public IReadOnlyCollection<string> AllowedHostsFor(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var family = purpose.Split(':', 2)[0];
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(IEnumerable<string>? names)
        {
            foreach (var name in names ?? [])
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    hosts.Add(name.Trim().TrimEnd('.'));
                }
            }
        }

        Add(AllowedHosts);
        foreach (var (key, names) in AllowedHostsByPurpose ?? new Dictionary<string, IList<string>>())
        {
            if (string.Equals(key, purpose, StringComparison.OrdinalIgnoreCase) || string.Equals(key, family, StringComparison.OrdinalIgnoreCase))
            {
                Add(names);
            }
        }

        return hosts;
    }

    /// <summary>The most bytes of an answer a client buffers; a larger answer fails. A caller that reads a stream reads it through
    /// <see cref="CappedContent"/>. Positive. Default: 10 MiB.</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;
}
