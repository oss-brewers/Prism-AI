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
        if (bearer is null || bearer.StartsWith(ApiKeySecret.Scheme + "_", StringComparison.Ordinal) || issuers.Count == 0)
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

        return Token((issuers.FirstOrDefault(candidate => string.Equals(candidate.Issuer, issuer, StringComparison.Ordinal)) ?? issuers[0]).Name);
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
/// Turns a token's claims into the claims the platform reads (L09, section 1): the tenant, the user, the role in the tenant,
/// the groups, the platform administrator, and the kind of credential. A token whose tenant or subject is not a workspace's
/// or a user's id keeps no tenant or user claim, and the principal middleware refuses it.
/// </summary>
internal static class TokenClaims
{
    public static ClaimsPrincipal Map(ClaimsPrincipal token, AccessClaimNames names, string scheme)
    {
        List<Claim> claims = [new(PrismRagClaimTypes.Credential, CredentialKinds.Token)];
        if (Tenant(token.FindFirstValue(names.Tenant)) is { } tenant)
        {
            claims.Add(new(PrismRagClaimTypes.Workspace, tenant.ToString()));
        }

        if (Id<UserId>(token.FindFirstValue(names.Subject)) is { } user)
        {
            claims.Add(new(PrismRagClaimTypes.UserId, user.ToString()));
        }

        if (WorkspaceRoles.TryParse(token.FindFirstValue(names.Role), out var role))
        {
            claims.Add(new(PrismRagClaimTypes.WorkspaceRole, role.ToWireName()));
        }

        if (string.Equals(token.FindFirstValue(names.PlatformAdmin), "true", StringComparison.OrdinalIgnoreCase))
        {
            claims.Add(new(PrismRagClaimTypes.PlatformAdmin, "true"));
        }

        claims.AddRange(token.FindAll(names.Groups).Select(claim => new Claim(AccessClaimTypes.Group, claim.Value)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme, PrismRagClaimTypes.UserId, PrismRagClaimTypes.WorkspaceRole));
    }

    // A workspace's or a user's id, in its own form or as a bare UUID, until the tenant and the subject become strings (C6.1).
    // The tenant claim as a string (C6.1); a Guid is written as uuid::text writes it, so a workspace's tenant reads the same.
    private static TenantId? Tenant(string? text) =>
        Guid.TryParse(text, out var plain) && plain != Guid.Empty ? TenantId.FromGuid(plain)
        : TenantId.TryParse(text, out var tenant) ? tenant
        : null;

    private static TId? Id<TId>(string? text)
        where TId : struct, IStronglyTypedId<TId> =>
        StronglyTypedId.TryParse(text, out TId id) ? id
        : Guid.TryParse(text, out var plain) && plain != Guid.Empty ? TId.FromGuid(plain)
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
            authentication.AddJwtBearer(scheme, bearer =>
            {
                bearer.MapInboundClaims = false;
                bearer.Authority = string.IsNullOrWhiteSpace(issuer.Authority) ? null : issuer.Authority;
                bearer.RequireHttpsMetadata = issuer.RequireHttpsMetadata;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = issuer.Issuer,
                    ValidAudience = issuer.Audience,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    IssuerSigningKey = string.IsNullOrWhiteSpace(issuer.SigningKey) ? null : new SymmetricSecurityKey(Convert.FromBase64String(issuer.SigningKey)),
                };
                bearer.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        context.Principal = TokenClaims.Map(context.Principal!, options.Claims, scheme);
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
/// expired; it acts in its tenant with the role and scopes it was made with. Its last use is written at most once a minute.
/// </summary>
internal sealed class ApiKeyAuthenticator(AccessDbContext context, TimeProvider clock)
{
    private static readonly Error _invalid = Error.Unauthenticated(AccessErrorCodes.KeyInvalid, "The API key is not valid.");
    private static readonly Error _revoked = Error.Unauthenticated(AccessErrorCodes.KeyRevoked, "The API key was revoked.");
    private static readonly Error _expired = Error.Unauthenticated(AccessErrorCodes.KeyExpired, "The API key has expired.");

    public async Task<Result<ClaimsPrincipal>> AuthenticateAsync(string presented, CancellationToken cancellationToken)
    {
        var secret = ApiKeySecret.Parse(presented);
        if (secret is null)
        {
            return _invalid;
        }

        var key = await context.ApiKeys.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Prefix == secret.Prefix, cancellationToken).ConfigureAwait(false);
        if (key is null || !secret.Matches(key.KeyHash))
        {
            return _invalid;
        }

        var now = clock.GetUtcNow();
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

        List<Claim> claims =
        [
            new(PrismRagClaimTypes.UserId, key.UserId.ToString()),
            new(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
            new(PrismRagClaimTypes.CredentialId, key.Id.ToString()),
            new(PrismRagClaimTypes.Workspace, key.TenantId.ToString()),
            new(PrismRagClaimTypes.WorkspaceRole, key.Role.ToWireName()),
            .. key.Scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
            .. (key.ResourceScope ?? []).Select(resource => new Claim(PrismRagClaimTypes.ResourceScope, resource)),
        ];
        return new ClaimsPrincipal(new ClaimsIdentity(claims, AccessSchemes.ApiKey, PrismRagClaimTypes.UserId, PrismRagClaimTypes.WorkspaceRole));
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
/// After authentication, before the tenant scope (L09, section 1): an authenticated caller must name a tenant and a user,
/// from the credential alone; a tenant the deployment has suspended is refused. A caller with no credential passes, for the
/// routes open to anyone; the others refuse it.
/// </summary>
internal sealed class PrincipalMiddleware : IMiddleware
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

        if (!UserId.TryParse(user.FindFirstValue(PrismRagClaimTypes.UserId), out _))
        {
            await AccessSchemes.WriteProblemAsync(context, Error.Unauthenticated(AccessErrorCodes.SubjectMissing, "The credential names no subject."), context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var state = context.RequestServices.GetService<ITenantDirectory>() is { } tenants ? await tenants.StateAsync(tenant, context.RequestAborted).ConfigureAwait(false) : TenantLifecycleState.Active;
        if (state != TenantLifecycleState.Active)
        {
            var refusal = state == TenantLifecycleState.Erasing
                ? Error.Gone(AccessErrorCodes.TenantErasing, "The tenant is being erased.")
                : Error.Forbidden(AccessErrorCodes.TenantSuspended, "The tenant is suspended.");
            await AccessSchemes.WriteProblemAsync(context, refusal, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }
}
