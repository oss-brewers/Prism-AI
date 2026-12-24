namespace Prism.Agents.Security;

/// <summary>The limits of every outbound call to a destination that a model, a tool's argument or a tenant's settings chose, under
/// <c>Prism:Agents:Http:Outbound</c> (design 06, section 8; SEC-11, NFR-REL-3, NFR-SEC-1). No member turns certificate validation off.</summary>
public sealed class OutboundHttpOptions
{
    /// <summary>The configuration section: <c>Prism:Agents:Http:Outbound</c>.</summary>
    public const string Section = PrismAgentsOptions.SectionName + ":Http:Outbound";

    /// <summary>Lets calls reach private, loopback, link-local and other non-public addresses; for a closed deployment only. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Host names, compared without regard to case, that may be reached although they resolve to an address that is not public, such as
    /// a service of the deployment's own network. A tenant can add nothing to it.</summary>
    public IList<string> AllowedHosts { get; set; } = [];

    /// <summary>Whether only <c>https</c> is allowed (NFR-SEC-1). Default: true.</summary>
    public bool RequireTls { get; set; } = true;

    /// <summary>How long a call may take, its redirects included (NFR-REL-3). Positive, at most 10 minutes. Default: 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long opening one connection may take. Positive, at most <see cref="Timeout"/>. Default: 10 seconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The most redirects a call follows, each checked as a new destination; 0 returns a redirect as it is. From 0 to 20. Default: 5.</summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>The most bytes of an answer a client buffers; a larger answer fails. A caller that reads a stream reads it through
    /// <see cref="CappedContent"/>. Positive. Default: 10 MiB.</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;
}
