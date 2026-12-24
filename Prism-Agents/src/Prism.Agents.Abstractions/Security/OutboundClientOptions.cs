namespace Prism.Agents.Security;

/// <summary>What one guarded client allows beyond <see cref="OutboundHttpOptions"/>, for a connection that the operator's configuration sets up
/// (NFR-SEC-1; WP-9.4, finding R-16): plain <c>http</c> to the connection's own hosts, such as a sandbox executor with
/// <c>AllowPlainHttp</c>, while every other client of the guard still needs TLS.</summary>
public sealed class OutboundClientOptions
{
    /// <summary>The hosts this client may reach over plain <c>http</c>, compared without regard to case. Never on a redirect from https, and a
    /// redirect to another host needs TLS. Empty by default.</summary>
    public IReadOnlyCollection<string> PlainHttpHosts { get; init; } = [];
}
