using System.Collections.Frozen;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Security;

namespace PrismRag.Access;

/// <summary>
/// The Access module's settings, under <c>Prism:Rag:Access</c> (L11, section 1; L09, sections 1 and 2): the issuers whose
/// tokens are accepted, each with its authority, audience and claim names; the names of the claims every issuer uses
/// unless it names its own; the role map; whether only known tenants are admitted; whether API keys are accepted; and the
/// hosts' Data Protection key ring.
/// </summary>
internal sealed class AccessOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Access";

    /// <summary>
    /// The roles every deployment knows without a role map, the platform's four (C3.4), mapped to the permissions each held
    /// in its role matrix. An entry of <see cref="RoleMap"/> with the same name replaces one.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> BuiltInRoles { get; } = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        ["owner"] = RagPermissions.Of(SharedKernel.WorkspaceRole.Owner),
        ["admin"] = RagPermissions.Of(SharedKernel.WorkspaceRole.Admin),
        ["editor"] = RagPermissions.Of(SharedKernel.WorkspaceRole.Editor),
        ["viewer"] = RagPermissions.Of(SharedKernel.WorkspaceRole.Viewer),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The issuers whose tokens are accepted; none accepts API keys only.</summary>
    public IList<TokenIssuer> Issuers { get; } = [];

    /// <summary>The names of the claims a token carries, for every issuer that does not name its own.</summary>
    public AccessClaimNames Claims { get; } = new();

    /// <summary>
    /// For an identity provider that issues roles and not Prism-RAG's permissions: a role name, as the token's role claim
    /// carries it, and the permissions it holds, in either form of <see cref="RagPermissions"/>.
    /// </summary>
    public IDictionary<string, string[]> RoleMap { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal);

    /// <summary>Whether a credential of a tenant the deployment does not know (no row in <c>tenants</c>) is refused.</summary>
    public bool KnownTenantsOnly { get; set; }

    /// <summary>Whether API keys are accepted.</summary>
    public bool AllowApiKeys { get; set; } = true;

    /// <summary>How long a validated key's principal is kept on a host before its row is read again.</summary>
    public TimeSpan KeyCacheLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The hosts' Data Protection key ring, kept in the database.</summary>
    public KeyRingSettings DataProtection { get; } = new();

    /// <summary>The claim names an issuer's tokens are read with: its own where it names one, the shared ones otherwise.</summary>
    public AccessClaimNames ClaimsOf(TokenIssuer issuer)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        var own = issuer.Claims;
        return new AccessClaimNames
        {
            Tenant = own.Tenant ?? Claims.Tenant,
            Subject = own.Subject ?? Claims.Subject,
            Groups = own.Groups ?? Claims.Groups,
            Permissions = own.Permissions ?? Claims.Permissions,
            Roles = own.Roles ?? Claims.Roles,
            Role = own.Role ?? Claims.Role,
            Kind = own.Kind ?? Claims.Kind,
            PlatformAdmin = own.PlatformAdmin ?? Claims.PlatformAdmin,
        };
    }

    /// <summary>The permissions, in the suite form, that the roles hold by the role map; a role the map does not name holds none.</summary>
    public IReadOnlySet<string> PermissionsOfRoles(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (RoleMap.TryGetValue(role, out var mapped))
            {
                permissions.UnionWith(RagPermissions.NormaliseAll(mapped));
            }
            else if (BuiltInRoles.TryGetValue(role, out var builtIn))
            {
                permissions.UnionWith(builtIn);
            }
        }

        return permissions.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>What is wrong with the settings, for the start-up check: each message names the key and the fix.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Issuers.Count == 0 && !AllowApiKeys)
        {
            problems.Add($"No way to authenticate a caller: configure {Section}:Issuers, or allow API keys ({Section}:AllowApiKeys).");
        }

        foreach (var (issuer, index) in Issuers.Select((issuer, index) => (issuer, index)))
        {
            if (string.IsNullOrWhiteSpace(issuer.Name))
            {
                problems.Add($"{Section}:Issuers:{index}:Name is empty: give each issuer a name of its own.");
            }

            if (string.IsNullOrWhiteSpace(issuer.Authority) && string.IsNullOrWhiteSpace(issuer.SigningKey))
            {
                problems.Add($"{Section}:Issuers:{index} has neither an Authority nor a SigningKey: give the issuer's URL as Authority.");
            }

            if (string.IsNullOrWhiteSpace(issuer.Audience))
            {
                problems.Add($"{Section}:Issuers:{index}:Audience is empty: the default is prism-rag.");
            }
        }

        foreach (var duplicate in Issuers.GroupBy(issuer => issuer.Name, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            problems.Add($"Two issuers of {Section}:Issuers are named '{duplicate.Key}': give each a name of its own.");
        }

        foreach (var (role, permissions) in RoleMap)
        {
            foreach (var unknown in permissions.Where(permission => RagPermissions.Normalise(permission) is null))
            {
                problems.Add($"{Section}:RoleMap:{role} names '{unknown}', which is no permission: use one of {string.Join(", ", RagPermissions.All)}.");
            }
        }

        return problems;
    }
}

/// <summary>An issuer of access tokens: an organisation's identity provider, or Prism AI Studio.</summary>
internal sealed class TokenIssuer
{
    /// <summary>A name for the issuer, unique among them: it names its authentication scheme.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The issuer's URL, whose discovery document gives its signing keys; none when <see cref="SigningKey"/> is given.</summary>
    public string? Authority { get; set; }

    /// <summary>The value the tokens' <c>iss</c> claim must hold; the authority when not given.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>The value the tokens' <c>aud</c> claim must hold.</summary>
    public string Audience { get; set; } = "prism-rag";

    /// <summary>A symmetric signing key, base64, for a development issuer and the tests; never in production.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Whether the authority's discovery document must be fetched over HTTPS.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>The names of the claims this issuer's tokens carry, where they differ from the shared ones.</summary>
    public IssuerClaimNames Claims { get; } = new();

    /// <summary>The value the tokens' <c>iss</c> claim must hold.</summary>
    public string ExpectedIssuer => string.IsNullOrWhiteSpace(Issuer) ? Authority?.TrimEnd('/') ?? string.Empty : Issuer;
}

/// <summary>The names of the claims a token carries, with the suite contract's as defaults.</summary>
internal sealed class AccessClaimNames
{
    /// <summary>The tenant, read as a string.</summary>
    public string Tenant { get; set; } = "tenant_id";

    /// <summary>The subject: the user or the app.</summary>
    public string Subject { get; set; } = "sub";

    /// <summary>The groups; one claim per group, or an array.</summary>
    public string Groups { get; set; } = "groups";

    /// <summary>The tenant-wide permissions, in either form of <see cref="RagPermissions"/>; one claim per permission, or an array.</summary>
    public string Permissions { get; set; } = "prism_permission";

    /// <summary>The roles, which the role map turns into permissions; one claim per role, or an array.</summary>
    public string Roles { get; set; } = "roles";

    /// <summary>The platform's role claim of C3.4, read as one more role for one major version.</summary>
    public string Role { get; set; } = "prism_role";

    /// <summary>The kind of principal: <c>user</c>, <c>app</c> or <c>service</c>; a user without it.</summary>
    public string Kind { get; set; } = PrincipalKinds.Claim;

    /// <summary>Present, with the value <c>true</c>, for an administrator of the deployment.</summary>
    public string PlatformAdmin { get; set; } = "prism_platform_admin";
}

/// <summary>The claim names one issuer uses where they differ from the shared <see cref="AccessClaimNames"/>; null takes the shared name.</summary>
internal sealed class IssuerClaimNames
{
    /// <summary>The tenant.</summary>
    public string? Tenant { get; set; }

    /// <summary>The subject.</summary>
    public string? Subject { get; set; }

    /// <summary>The groups.</summary>
    public string? Groups { get; set; }

    /// <summary>The permissions.</summary>
    public string? Permissions { get; set; }

    /// <summary>The roles.</summary>
    public string? Roles { get; set; }

    /// <summary>The platform's role claim.</summary>
    public string? Role { get; set; }

    /// <summary>The kind of principal.</summary>
    public string? Kind { get; set; }

    /// <summary>The deployment administrator's claim.</summary>
    public string? PlatformAdmin { get; set; }
}
