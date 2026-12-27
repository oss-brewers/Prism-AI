using PrismRag.Infrastructure.Security;

namespace PrismRag.Access;

/// <summary>
/// The Access module's settings, under <c>Prism:Rag:Access</c> (design 08, section 1; L09, section 1): the issuers whose
/// tokens are accepted, the names of the claims that carry the tenant, the subject, the groups and the role, and the hosts'
/// Data Protection key ring.
/// </summary>
internal sealed class AccessOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Access";

    /// <summary>The issuers whose tokens are accepted; none accepts API keys only.</summary>
    public IList<TokenIssuer> Issuers { get; } = [];

    /// <summary>The names of the claims a token carries.</summary>
    public AccessClaimNames Claims { get; } = new();

    /// <summary>The hosts' Data Protection key ring, kept in the database.</summary>
    public KeyRingSettings DataProtection { get; } = new();
}

/// <summary>An issuer of access tokens: an organisation's identity provider, or Prism AI Studio.</summary>
internal sealed class TokenIssuer
{
    /// <summary>A name for the issuer, unique among them: it names its authentication scheme.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The issuer's URL, whose discovery document gives its signing keys; none when <see cref="SigningKey"/> is given.</summary>
    public string? Authority { get; set; }

    /// <summary>The value the tokens' <c>iss</c> claim must hold.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>The value the tokens' <c>aud</c> claim must hold.</summary>
    public string Audience { get; set; } = "prism-rag";

    /// <summary>A symmetric signing key, base64, for a development issuer and the tests; never in production.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Whether the authority's discovery document must be fetched over HTTPS.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}

/// <summary>The names of the claims a token carries, with the suite contract's as defaults.</summary>
internal sealed class AccessClaimNames
{
    /// <summary>The tenant; a workspace's id until the tenant becomes a string (C6.1).</summary>
    public string Tenant { get; set; } = "tenant_id";

    /// <summary>The subject: the user.</summary>
    public string Subject { get; set; } = "sub";

    /// <summary>The groups; one claim per group, or an array.</summary>
    public string Groups { get; set; } = "groups";

    /// <summary>The caller's role in the tenant: owner, admin, editor or viewer, until permissions replace roles (C6.2).</summary>
    public string Role { get; set; } = "prism_role";

    /// <summary>Present, with the value <c>true</c>, for an administrator of the deployment.</summary>
    public string PlatformAdmin { get; set; } = "prism_platform_admin";
}
