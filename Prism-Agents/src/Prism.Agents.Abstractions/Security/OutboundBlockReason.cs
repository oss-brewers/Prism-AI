namespace Prism.Agents.Security;

/// <summary>Why the outbound guard refused a destination (design 06, section 8).</summary>
public enum OutboundBlockReason
{
    /// <summary>The address is not absolute.</summary>
    NotAbsolute = 0,

    /// <summary>The scheme is neither <c>http</c> nor <c>https</c>.</summary>
    Scheme = 1,

    /// <summary>The scheme is <c>http</c> where TLS is required, or a redirect leaves <c>https</c> for <c>http</c> (NFR-SEC-1).</summary>
    TlsRequired = 2,

    /// <summary>The address carries a user name or a password.</summary>
    Credentials = 3,

    /// <summary>The host resolves only to addresses that are not public, and it is not allowed.</summary>
    Address = 4,

    /// <summary>More redirects than <see cref="OutboundHttpOptions.MaxRedirects"/>.</summary>
    Redirects = 5,
}
