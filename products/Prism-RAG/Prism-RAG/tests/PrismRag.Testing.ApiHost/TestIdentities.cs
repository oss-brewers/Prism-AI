using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Hosting;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Testing.ApiHost;

/// <summary>A user the tests act as: an id, an address to know them by, the tenant of their own, and the groups their tokens name.</summary>
/// <param name="Id">The user's id, the subject of their tokens.</param>
/// <param name="Email">The address the tests know them by; Prism-RAG never sees it.</param>
/// <param name="PersonalTenant">The tenant of their own, in which they are the owner.</param>
/// <param name="PlatformAdmin">Whether their tokens say they administer the deployment.</param>
public sealed record TestUser(string Id, string Email, string PersonalTenant, bool PlatformAdmin)
{
    /// <summary>The groups their tokens name.</summary>
    public ConcurrentBag<Guid> Groups { get; } = [];

    /// <summary>The subject of their tokens.</summary>
    public string Subject => Id.ToString();
}

/// <summary>
/// The identity provider of the tests (C3.4): Prism-RAG keeps no users or workspaces, and trusts the tokens of the issuer
/// configured here. The tests register users, make tenants and give roles in them, as an identity provider and Prism AI
/// Studio would; <see cref="Handler"/> then turns "this user, in the tenant the request names" into a token for each request.
/// </summary>
public sealed class TestIdentities
{
    /// <summary>The issuer of the tokens.</summary>
    public const string Issuer = "https://issuer.prismrag.test";

    /// <summary>The audience of the tokens.</summary>
    public const string Audience = "prism-rag";

    /// <summary>The name of the issuer in the host's settings.</summary>
    public const string Name = "test";

    private const string WorkspaceHeader = "X-Workspace-Id";

    private static readonly SymmetricSecurityKey _key = new(Encoding.UTF8.GetBytes("the signing key of the issuer of the Prism-RAG tests, 256 bits or more"));

    private readonly ConcurrentDictionary<string, TestUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string User, string Tenant), string> _roles = new();

    /// <summary>The settings that make the host trust the issuer.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["Prism:Rag:Access:Issuers:0:Name"] = Name,
        ["Prism:Rag:Access:Issuers:0:Issuer"] = Issuer,
        ["Prism:Rag:Access:Issuers:0:Audience"] = Audience,
        ["Prism:Rag:Access:Issuers:0:SigningKey"] = Convert.ToBase64String(_key.Key),
        ["Prism:Rag:Access:Issuers:0:RequireHttpsMetadata"] = "false",
    };

    /// <summary>Registers a user with a tenant of their own, or answers the one registered under the address.</summary>
    public TestUser Register(string email, bool platformAdmin = false) =>
        _users.GetOrAdd(email, address =>
        {
            var user = new TestUser(TestSubjects.New(), address, NewTenant(), platformAdmin);
            _roles[(user.Id, user.PersonalTenant)] = "owner";
            return user;
        });

    /// <summary>
    /// Registers a user another host's identities registered, with the same id and tenant, as the same identity provider
    /// stays behind a host that restarts; answers the one registered under the address when there is one.
    /// </summary>
    public TestUser Adopt(TestUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return _users.GetOrAdd(user.Email, _ =>
        {
            _roles[(user.Id, user.PersonalTenant)] = "owner";
            return user;
        });
    }

    /// <summary>The user registered under the address.</summary>
    public TestUser this[string email] => _users.TryGetValue(email, out var user) ? user : throw new KeyNotFoundException($"No test user is registered as {email}.");

    /// <summary>Makes a tenant whose owner is the user, and answers its id.</summary>
    public string CreateTenant(TestUser owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var tenant = NewTenant();
        _roles[(owner.Id, tenant)] = "owner";
        return tenant;
    }

    /// <summary>Gives the user a role in the tenant: owner, admin, editor or viewer.</summary>
    public void Join(TestUser user, string tenant, string role)
    {
        ArgumentNullException.ThrowIfNull(user);
        _roles[(user.Id, tenant)] = role;
    }

    /// <summary>Takes the user's role in the tenant away.</summary>
    public void Leave(TestUser user, string tenant)
    {
        ArgumentNullException.ThrowIfNull(user);
        _roles.TryRemove((user.Id, tenant), out _);
    }

    /// <summary>The user's role in the tenant, or null.</summary>
    public string? RoleOf(TestUser user, string tenant)
    {
        ArgumentNullException.ThrowIfNull(user);
        return _roles.TryGetValue((user.Id, tenant), out var role) ? role : null;
    }

    /// <summary>A token for the user in a tenant (their own when none is named), with their role there unless another is given.</summary>
    public string Token(TestUser user, string? tenant = null, string? role = null, TimeSpan? lifetime = null, string? issuer = null, bool withTenant = true)
    {
        ArgumentNullException.ThrowIfNull(user);
        tenant ??= user.PersonalTenant;
        var claims = new Dictionary<string, object> { ["sub"] = user.Subject };
        if (withTenant)
        {
            claims["tenant_id"] = tenant;
        }

        if ((role ?? RoleOf(user, tenant)) is { } held)
        {
            claims["prism_role"] = held;
        }

        if (user.PlatformAdmin)
        {
            claims["prism_platform_admin"] = "true";
        }

        if (!user.Groups.IsEmpty)
        {
            claims["groups"] = user.Groups.Select(group => group.ToString()).ToArray();
        }

        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var expires = now + (lifetime ?? TimeSpan.FromHours(1));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Issuer,
            Audience = Audience,
            Claims = claims,
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256),
        });
    }

    /// <summary>
    /// A source-principal directory over the registered users: a source's <c>user:&lt;email&gt;</c> of a user who is a member
    /// of the tenant becomes <c>user:&lt;id&gt;</c>, as a host's directory maps its identity provider's users (C6.3); any other
    /// user maps to no one, and a group is returned as it is, as the tokens name it.
    /// </summary>
    public IPrincipalDirectory Directory => new SourceDirectory(this);

    /// <summary>
    /// A handler that sends each request with a token for the user in the tenant its <c>X-Workspace-Id</c> header names, or
    /// in their own; a request that carries its own credential, such as an API key, goes as it is.
    /// </summary>
    public DelegatingHandler Handler(TestUser user, HttpMessageHandler inner) => new TokenHandler(this, user) { InnerHandler = inner };

    private sealed class SourceDirectory(TestIdentities identities) : IPrincipalDirectory
    {
        public ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sourcePrincipals);
            return ValueTask.FromResult<IReadOnlyList<string>>([.. sourcePrincipals.Select(principal => Map(tenant, principal)).OfType<string>()]);
        }

        private string? Map(TenantId tenant, string principal) =>
            !principal.StartsWith(SourcePrincipals.UserPrefix, StringComparison.OrdinalIgnoreCase) ? principal
            : identities._users.TryGetValue(principal[SourcePrincipals.UserPrefix.Length..], out var user) && identities._roles.ContainsKey((user.Id, tenant.ToString()))
                ? SourcePrincipals.UserPrefix + user.Id
                : null;
    }

    private static string NewTenant() => TenantId.New().ToString();

    private sealed class TokenHandler(TestIdentities identities, TestUser user) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization is null)
            {
                var tenant = request.Headers.TryGetValues(WorkspaceHeader, out var named) ? named.FirstOrDefault() : null;
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", identities.Token(user, string.IsNullOrEmpty(tenant) ? null : tenant));
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
