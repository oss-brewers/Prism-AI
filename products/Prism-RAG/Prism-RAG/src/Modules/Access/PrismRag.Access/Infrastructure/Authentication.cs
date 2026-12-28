using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Application;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Infrastructure;

/// <summary>
/// The authentication schemes of the reference host (L09, section 1): an API key, recognised by its prefix; otherwise a
/// bearer token, sent to the scheme of the issuer its <c>iss</c> names. The default scheme selects between them.
/// </summary>
internal static class AccessSchemes
{
    /// <summary>The default scheme, which forwards to the scheme of the credential.</summary>
    public const string Default = "PrismRag";

    /// <summary>The API key scheme.</summary>
    public const string ApiKey = "ApiKey";

    /// <summary>The scheme of an issuer's tokens.</summary>
    public static string Token(string issuer) => "Token:" + issuer;

    /// <summary>The bearer value of the request, if it has one.</summary>
    public static string? BearerOf(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    /// <summary>The scheme for the request's credential: the key scheme for a key and when nothing else fits.</summary>
    public static string Select(HttpContext context, IReadOnlyList<TokenIssuer> issuers)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bearer = BearerOf(context);
        if (bearer is null || ApiKeySecret.LooksLikeKey(bearer) || issuers.Count == 0)
        {
            return ApiKey;
        }

        if (issuers.Count == 1)
        {
            return Token(issuers[0].Name);
        }

        // The issuer is read without validation to choose the scheme; that scheme validates everything.
        string? issuer = null;
        try
        {
            issuer = new JsonWebTokenHandler().ReadJsonWebToken(bearer).Issuer;
        }
        catch (ArgumentException)
        {
        }

        return Token((issuers.FirstOrDefault(candidate => string.Equals(candidate.ExpectedIssuer, issuer, StringComparison.Ordinal)) ?? issuers[0]).Name);
    }

    /// <summary>Writes the problem of a refused credential.</summary>
    public static async Task WriteProblemAsync(HttpContext context, Error error, CancellationToken cancellationToken)
    {
        var problem = ProblemMapping.ToProblemDetails(error);
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status401Unauthorized;
        if (!cancellationToken.IsCancellationRequested && context.RequestServices.GetService<IProblemDetailsService>() is { } problems)
        {
            await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
        }
    }

    /// <summary>Remembers why a credential was refused, for the challenge.</summary>
    public static void Refuse(HttpContext context, Error error) => context.Items[typeof(AccessSchemes)] = error;

    /// <summary>The challenge: the refusal remembered, or a request for a credential.</summary>
    public static Task ChallengeAsync(HttpContext context, CancellationToken cancellationToken) =>
        WriteProblemAsync(context, context.Items[typeof(AccessSchemes)] as Error ?? Error.Unauthenticated(AccessErrorCodes.CredentialRequired, "Send an access token or an API key as Authorization: Bearer."), cancellationToken);
}

/// <summary>
/// Turns a token's claims into the claims Prism-RAG reads (L09, section 1), with the claim names of the issuer that signed
/// it: the tenant, read as a string; the subject, any string of up to 200 characters; the kind of principal; the groups;
/// the permissions, in either form, with those the role map gives the token's roles; the role of the platform's matrix
/// they amount to; and the deployment administrator. A token whose tenant or subject is missing or not valid keeps no
/// tenant or subject claim, and the principal middleware refuses it.
/// </summary>
internal static class TokenClaims
{
    public static ClaimsPrincipal Map(ClaimsPrincipal token, AccessOptions options, AccessClaimNames names, string scheme)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(names);
        List<Claim> claims = [new(PrismRagClaimTypes.Credential, CredentialKinds.Token)];
        if (Tenant(token.FindFirstValue(names.Tenant)) is { } tenant)
        {
            claims.Add(new(PrismRagClaimTypes.Workspace, tenant.ToString()));
        }

        if (token.FindFirstValue(names.Subject) is { } subject && Subjects.IsValid(subject))
        {
            claims.Add(new(PrismRagClaimTypes.Subject, subject));
        }

        claims.Add(new(PrismRagClaimTypes.PrincipalKind, PrincipalKinds.FromTokenClaim(token.FindFirstValue(names.Kind)).ToWireName()));

        var roles = Values(token, names.Roles).Concat(Values(token, names.Role)).Distinct(StringComparer.Ordinal).ToList();
        var permissions = new HashSet<string>(RagPermissions.NormaliseAll(Values(token, names.Permissions)), StringComparer.Ordinal);
        permissions.UnionWith(options.PermissionsOfRoles(roles));
        claims.AddRange(permissions.Order(StringComparer.Ordinal).Select(permission => new Claim(PrismRagClaimTypes.Permission, permission)));
        if (RagPermissions.RoleOf(permissions) is { } role)
        {
            claims.Add(new(PrismRagClaimTypes.WorkspaceRole, role.ToWireName()));
        }

        if (string.Equals(token.FindFirstValue(names.PlatformAdmin), "true", StringComparison.OrdinalIgnoreCase))
        {
            claims.Add(new(PrismRagClaimTypes.PlatformAdmin, "true"));
        }

        claims.AddRange(Values(token, names.Groups).Where(Subjects.IsValid).Distinct(StringComparer.Ordinal).Select(group => new Claim(PrismRagClaimTypes.Group, group)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme, PrismRagClaimTypes.Subject, PrismRagClaimTypes.WorkspaceRole));
    }

    // A claim given once per value, or once as a JSON array (as some identity providers write a list of one), or as a
    // space-separated list (as a scope is written).
    private static IEnumerable<string> Values(ClaimsPrincipal token, string name)
    {
        foreach (var claim in token.FindAll(name))
        {
            var value = claim.Value.Trim();
            if (value.Length > 0 && value[0] == '[')
            {
                string[]? items = null;
                try
                {
                    items = System.Text.Json.JsonSerializer.Deserialize<string[]>(value);
                }
                catch (System.Text.Json.JsonException)
                {
                }

                foreach (var item in items ?? [])
                {
                    yield return item;
                }

                continue;
            }

            foreach (var item in value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return item;
            }
        }
    }

    // The tenant claim as a string (C6.1); a Guid is written as uuid::text writes it, so a workspace's tenant reads the same.
    private static TenantId? Tenant(string? text) =>
        Guid.TryParse(text, out var plain) && plain != Guid.Empty ? TenantId.FromGuid(plain)
        : TenantId.TryParse(text, out var tenant) ? tenant
        : null;
}

/// <summary>Configures the bearer scheme of each issuer.</summary>
internal static class TokenSchemes
{
    public static AuthenticationBuilder AddIssuers(this AuthenticationBuilder authentication, AccessOptions options)
    {
        foreach (var issuer in options.Issuers)
        {
            var scheme = AccessSchemes.Token(issuer.Name);
            var names = options.ClaimsOf(issuer);
            authentication.AddJwtBearer(scheme, bearer =>
            {
                bearer.MapInboundClaims = false;
                bearer.Authority = string.IsNullOrWhiteSpace(issuer.Authority) ? null : issuer.Authority;
                bearer.RequireHttpsMetadata = issuer.RequireHttpsMetadata;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = issuer.ExpectedIssuer,
                    ValidAudience = issuer.Audience,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    IssuerSigningKey = string.IsNullOrWhiteSpace(issuer.SigningKey) ? null : new SymmetricSecurityKey(Convert.FromBase64String(issuer.SigningKey)),
                };
                bearer.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        context.Principal = TokenClaims.Map(context.Principal!, options, names, scheme);
                        return Task.CompletedTask;
                    },
                    OnAuthenticationFailed = context =>
                    {
                        AccessSchemes.Refuse(context.HttpContext, Error.Unauthenticated(AccessErrorCodes.TokenInvalid, "The access token is not valid: its signature, issuer, audience or lifetime."));
                        return Task.CompletedTask;
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        await AccessSchemes.ChallengeAsync(context.HttpContext, context.HttpContext.RequestAborted).ConfigureAwait(false);
                    },
                };
            });
        }

        return authentication;
    }
}

/// <summary>
/// Validates an API key (L09, section 2): found by its prefix, compared by hash in constant time, refused when revoked or
/// expired; it acts in its tenant with the subject that made it, the role and the scopes it was made with. A validated key
/// is kept in the cache for its lifetime, by the hash of the value presented; its last use is written at most once a minute.
/// </summary>
internal sealed class ApiKeyAuthenticator(AccessDbContext context, TimeProvider clock, ApiKeyPrincipalCache cache, AccessOptions options)
{
    private static readonly Error _invalid = Error.Unauthenticated(AccessErrorCodes.KeyInvalid, "The API key is not valid.");
    private static readonly Error _revoked = Error.Unauthenticated(AccessErrorCodes.KeyRevoked, "The API key was revoked.");
    private static readonly Error _expired = Error.Unauthenticated(AccessErrorCodes.KeyExpired, "The API key has expired.");
    private static readonly Error _disabled = Error.Unauthenticated(AccessErrorCodes.KeyInvalid, "API keys are not accepted by this deployment.");

    public async Task<Result<ClaimsPrincipal>> AuthenticateAsync(string presented, CancellationToken cancellationToken)
    {
        if (!options.AllowApiKeys)
        {
            return _disabled;
        }

        var secret = ApiKeySecret.Parse(presented);
        if (secret is null)
        {
            return _invalid;
        }

        var now = clock.GetUtcNow();
        var presentedHash = ApiKeySecret.HashOf(presented);
        if (cache.Find(presentedHash) is { } cached)
        {
            return cached.ExpiresAt is { } end && now >= end ? _expired : Principal(cached);
        }

        var key = await context.ApiKeys.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Prefix == secret.Prefix, cancellationToken).ConfigureAwait(false);
        if (key is null || !secret.Matches(key.KeyHash))
        {
            return _invalid;
        }

        if (key.IsRevoked)
        {
            return _revoked;
        }

        if (key.IsExpired(now))
        {
            return _expired;
        }

        if (key.IsUseToRecord(now))
        {
            await context.ApiKeys.Where(candidate => candidate.Id == key.Id).ExecuteUpdateAsync(set => set.SetProperty(candidate => candidate.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        }

        var validated = new ValidatedKey(key.Id, key.Prefix, key.TenantId, key.CreatedBy, key.Role, key.Scopes, key.ResourceScope, key.ExpiresAt);
        cache.Remember(presentedHash, validated);
        return Principal(validated);
    }

    private static ClaimsPrincipal Principal(ValidatedKey key)
    {
        List<Claim> claims =
        [
            new(PrismRagClaimTypes.Subject, key.Subject),
            new(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
            new(PrismRagClaimTypes.CredentialId, key.Id.ToString()),
            new(PrismRagClaimTypes.PrincipalKind, PrincipalKind.Key.ToWireName()),
            new(PrismRagClaimTypes.Workspace, key.Tenant.ToString()),
            new(PrismRagClaimTypes.WorkspaceRole, key.Role.ToWireName()),
            .. key.Scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
            .. Scopes.PermissionsOf(key.Scopes, key.Role).Order(StringComparer.Ordinal).Select(permission => new Claim(PrismRagClaimTypes.Permission, permission)),
            .. (key.ResourceScope ?? []).Select(resource => new Claim(PrismRagClaimTypes.ResourceScope, resource)),
        ];
        return new ClaimsPrincipal(new ClaimsIdentity(claims, AccessSchemes.ApiKey, PrismRagClaimTypes.Subject, PrismRagClaimTypes.WorkspaceRole));
    }
}

/// <summary>The API key scheme: no result without a bearer value, so that a route open to anyone stays open.</summary>
internal sealed class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (AccessSchemes.BearerOf(Context) is not { } presented)
        {
            return AuthenticateResult.NoResult();
        }

        // The authenticator, and the store it reads, are made only for a request that presents a credential, so that a
        // request without one, such as for the API description, needs no database.
        var authenticator = Context.RequestServices.GetRequiredService<ApiKeyAuthenticator>();
        var result = await authenticator.AuthenticateAsync(presented, Context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            AccessSchemes.Refuse(Context, result.Error);
            return AuthenticateResult.Fail(result.Error.Message);
        }

        return AuthenticateResult.Success(new AuthenticationTicket(result.Value, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => AccessSchemes.ChallengeAsync(Context, Context.RequestAborted);
}

/// <summary>
/// After authentication, before the tenant scope (L09, section 1): an authenticated caller must name a tenant and a
/// subject, from the credential alone; with <see cref="AccessOptions.KnownTenantsOnly"/>, a tenant the deployment knows; a
/// tenant the deployment has suspended or is erasing is refused. The caller's <see cref="KnowledgePrincipal"/> (its tenant,
/// subject, kind, groups, permissions and a key's dataset scope) is made from the credential and opened as the knowledge
/// scope of the rest of the request. A caller with no credential passes, for the routes open to anyone; the others refuse it.
/// </summary>
internal sealed class PrincipalMiddleware(AccessOptions options, KnownTenants known) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!TenantId.TryParse(user.FindFirstValue(PrismRagClaimTypes.Workspace), out var tenant))
        {
            await AccessSchemes.WriteProblemAsync(context, Error.Unauthenticated(AccessErrorCodes.TenantMissing, "The credential names no tenant."), context.RequestAborted).ConfigureAwait(false);
            return;
        }

        if (!Subjects.IsValid(user.FindFirstValue(PrismRagClaimTypes.Subject)))
        {
            await AccessSchemes.WriteProblemAsync(context, Error.Unauthenticated(AccessErrorCodes.SubjectMissing, $"The credential names no subject, or one of more than {Subjects.MaximumLength} characters."), context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var tenants = context.RequestServices.GetService<ITenantDirectory>();
        if (options.KnownTenantsOnly && !await known.IsKnownAsync(tenants, tenant, context.RequestAborted).ConfigureAwait(false))
        {
            await AccessSchemes.WriteProblemAsync(context, Error.Forbidden(AccessErrorCodes.TenantUnknown, "The tenant is not one this deployment knows."), context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var state = tenants is not null ? await tenants.StateAsync(tenant, context.RequestAborted).ConfigureAwait(false) : TenantLifecycleState.Active;
        if (state != TenantLifecycleState.Active)
        {
            var refusal = state == TenantLifecycleState.Erasing
                ? Error.Gone(AccessErrorCodes.TenantErasing, "The tenant is being erased.")
                : Error.Forbidden(AccessErrorCodes.TenantSuspended, "The tenant is suspended.");
            await AccessSchemes.WriteProblemAsync(context, refusal, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        using (KnowledgeScope.Begin(CallerPrincipal.Of(user, tenant)))
        {
            await next(context).ConfigureAwait(false);
        }
    }
}

/// <summary>The caller's principal, from the claims the schemes wrote.</summary>
internal static class CallerPrincipal
{
    public static KnowledgePrincipal Of(ClaimsPrincipal user, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(user);
        var kind = PrincipalKinds.Parse(user.FindFirstValue(PrismRagClaimTypes.PrincipalKind)) ?? PrincipalKind.User;
        var datasets = user.FindAll(PrismRagClaimTypes.ResourceScope)
            .Select(claim => claim.Value)
            .Where(resource => resource.StartsWith(GrantableResources.Dataset + ":", StringComparison.Ordinal))
            .Select(resource => DatasetId.TryParse(resource[(GrantableResources.Dataset.Length + 1)..], out var dataset) ? dataset : (DatasetId?)null)
            .OfType<DatasetId>()
            .ToList();
        return new KnowledgePrincipal(tenant, user.FindFirstValue(PrismRagClaimTypes.Subject)!, kind)
        {
            Groups = [.. user.FindAll(PrismRagClaimTypes.Group).Select(claim => claim.Value).Distinct(StringComparer.Ordinal)],
            Permissions = RagPermissions.NormaliseAll(user.FindAll(PrismRagClaimTypes.Permission).Select(claim => claim.Value)),
            DatasetScope = kind == PrincipalKind.Key && datasets.Count > 0 ? datasets : null,
        };
    }
}

/// <summary>
/// The tenants the deployment knows, for <see cref="AccessOptions.KnownTenantsOnly"/>: those of the tenant directory, read
/// again at most every thirty seconds, and at once for a tenant not in the last list read.
/// </summary>
internal sealed class KnownTenants(TimeProvider clock)
{
    private static readonly TimeSpan _remembered = TimeSpan.FromSeconds(30);

    private volatile Snapshot? _read;

    public async Task<bool> IsKnownAsync(ITenantDirectory? directory, TenantId tenant, CancellationToken cancellationToken)
    {
        if (directory is null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        if (_read is { } read && read.Tenants.Contains(tenant) && now - read.ReadAt < _remembered)
        {
            return true;
        }

        var tenants = new HashSet<TenantId>(await directory.ListAsync(cancellationToken).ConfigureAwait(false));
        _read = new Snapshot(tenants, now);
        return tenants.Contains(tenant);
    }

    private sealed record Snapshot(HashSet<TenantId> Tenants, DateTimeOffset ReadAt);
}
