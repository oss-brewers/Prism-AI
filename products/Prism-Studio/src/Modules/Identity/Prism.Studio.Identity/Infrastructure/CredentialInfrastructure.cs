using PrismRag.Abstractions.Access;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Endpoints;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace Prism.Studio.Identity.Infrastructure;

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("api_keys");
        builder.HasKey(key => key.Id);
        builder.Property(key => key.Id).ValueGeneratedNever();
        builder.Property(key => key.Name).HasMaxLength(ApiKey.MaximumNameLength);
        builder.Property(key => key.Prefix).HasMaxLength(ApiKeySecret.PrefixLength);
        builder.Property(key => key.KeyHash).HasMaxLength(64);
        builder.HasIndex(key => key.Prefix).IsUnique();
        builder.HasIndex(key => new { key.WorkspaceId, key.UserId });
        builder.HasOne<Workspace>().WithMany().HasForeignKey(key => key.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(key => key.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class EmbedTokenConfiguration : IEntityTypeConfiguration<EmbedToken>
{
    public void Configure(EntityTypeBuilder<EmbedToken> builder)
    {
        builder.ToTable("embed_tokens");
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Id).ValueGeneratedNever();
        builder.Property(token => token.ResourceKind).HasMaxLength(30);
        builder.Property(token => token.ResourceId).HasMaxLength(100);
        builder.Property(token => token.TokenHash).HasMaxLength(64);
        builder.HasIndex(token => token.TokenHash).IsUnique();
        builder.HasIndex(token => new { token.WorkspaceId, token.ResourceKind, token.ResourceId });
        builder.HasOne<Workspace>().WithMany().HasForeignKey(token => token.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// Seals embed tokens with the host's Data Protection, which encrypts and authenticates the payload: a token that
/// was changed, or sealed by another installation, does not open. The token starts with <see cref="Prefix"/>.
/// </summary>
internal sealed class DataProtectionEmbedTokenCodec(IDataProtectionProvider provider) : IEmbedTokenCodec
{
    public const string Prefix = "pet_";

    private readonly IDataProtector _protector = provider.CreateProtector("PrismRag.EmbedToken.v1");

    public string Seal(EmbedTokenPayload payload) => Prefix + _protector.Protect(JsonSerializer.Serialize(payload));

    public EmbedTokenPayload? Open(string token)
    {
        if (token is null || !token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<EmbedTokenPayload>(_protector.Unprotect(token[Prefix.Length..]));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>The authentication schemes of the platform, and how a request is sent to one.</summary>
internal static class CredentialSchemes
{
    /// <summary>The default scheme, which forwards to the one the request's credential belongs to.</summary>
    public const string Default = "PrismRag";

    public const string ApiKey = "ApiKey";

    public const string EmbedToken = "EmbedToken";

    public const string ScimToken = "ScimToken";

    /// <summary>The path under which only embed tokens are accepted (design document 07, section 2).</summary>
    public static readonly PathString PublicPath = new("/api/v1/public");

    /// <summary>The path under which only provisioning tokens are accepted (FR-ID-007).</summary>
    public static readonly PathString ScimPath = new(ScimSchemas.BasePath);

    /// <summary>
    /// Public embed paths take embed tokens only, and the SCIM paths provisioning tokens only; a bearer key of the
    /// platform's form goes to the API key scheme; the rest to the session cookie.
    /// </summary>
    public static string Select(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request.Path.StartsWithSegments(PublicPath, StringComparison.OrdinalIgnoreCase))
        {
            return EmbedToken;
        }

        if (context.Request.Path.StartsWithSegments(ScimPath, StringComparison.OrdinalIgnoreCase))
        {
            return ScimToken;
        }

        return BearerOf(context)?.StartsWith(ApiKeySecret.Scheme + "_", StringComparison.Ordinal) == true ? ApiKey : SessionCookie.Scheme;
    }

    public static string? BearerOf(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    /// <summary>Remembers why a credential was refused, for the challenge that answers.</summary>
    public static void Refuse(HttpContext context, Error error) => context.Items[typeof(CredentialSchemes)] = error;

    public static Task ChallengeAsync(HttpContext context, string fallback, CancellationToken cancellationToken) =>
        AuthEndpoints.WriteProblemAsync(context, context.Items[typeof(CredentialSchemes)] as Error ?? Error.Unauthenticated(IdentityErrorCodes.Required, fallback), cancellationToken);
}

/// <summary>
/// Checks an API key: its form, the row its prefix finds, its secret against the stored hash in constant time,
/// revocation and expiry, and that its owner is still a member of its workspace. The use is written down at most
/// once a minute. The principal carries the user, the key's workspace, the owner's role there and the scopes.
/// </summary>
internal sealed class ApiKeyAuthenticator(IdentityDbContext context, IMembershipLookup memberships, TimeProvider timeProvider)
{
    private static readonly Error _invalid = Error.Unauthenticated(CredentialErrorCodes.KeyInvalid, "The API key is not valid.");
    private static readonly Error _revoked = Error.Unauthenticated(CredentialErrorCodes.KeyRevoked, "The API key was revoked.");
    private static readonly Error _expired = Error.Unauthenticated(CredentialErrorCodes.KeyExpired, "The API key has expired.");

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

        var now = timeProvider.GetUtcNow();
        if (key.IsRevoked)
        {
            return _revoked;
        }

        if (key.IsExpired(now))
        {
            return _expired;
        }

        // The key acts with its owner's role in its workspace, and with nothing once the owner has left.
        if (await memberships.RoleOfAsync(key.UserId, key.WorkspaceId, cancellationToken).ConfigureAwait(false) is not { } role)
        {
            return _invalid;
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
            new(PrismRagClaimTypes.Workspace, key.WorkspaceId.ToString()),
            new(PrismRagClaimTypes.WorkspaceRole, role.ToWireName()),
            .. key.Scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
            .. (key.ResourceScope ?? []).Select(resource => new Claim(PrismRagClaimTypes.ResourceScope, resource)),
        ];
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CredentialSchemes.ApiKey));
    }
}

/// <summary><c>Authorization: Bearer prismrag_…</c>: authenticates the request as the key's user in the key's workspace.</summary>
internal sealed class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyAuthenticator authenticator) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (CredentialSchemes.BearerOf(Context) is not { } presented)
        {
            return AuthenticateResult.NoResult();
        }

        var result = await authenticator.AuthenticateAsync(presented, Context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            CredentialSchemes.Refuse(Context, result.Error);
            return AuthenticateResult.Fail(result.Error.Message);
        }

        return AuthenticateResult.Success(new AuthenticationTicket(result.Value, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => CredentialSchemes.ChallengeAsync(Context, "Send an API key as Authorization: Bearer.", Context.RequestAborted);
}

/// <summary>
/// An embed token on <c>/api/v1/public/*</c>: authenticates the request for the one resource the token opens, in
/// its workspace, without a user. Elsewhere the scheme is not used, so an embed token opens nothing else.
/// </summary>
internal sealed class EmbedTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IDispatcher dispatcher) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Path.StartsWithSegments(CredentialSchemes.PublicPath, StringComparison.OrdinalIgnoreCase) || CredentialSchemes.BearerOf(Context) is not { } presented)
        {
            return AuthenticateResult.NoResult();
        }

        // A browser sends no Origin on a GET to its own origin, as the public page in a widget's frame makes: the
        // request's Sec-Fetch-Site says it came from the platform's own origin, and a request from elsewhere always
        // carries its Origin.
        var self = $"{Request.Scheme}://{Request.Host}";
        var origin = Request.Headers.Origin.ToString() is { Length: > 0 } sent
            ? sent
            : string.Equals(Request.Headers["Sec-Fetch-Site"].ToString(), "same-origin", StringComparison.OrdinalIgnoreCase) ? self : string.Empty;
        var grant = await dispatcher.QueryAsync(new ValidateEmbedTokenQuery(presented, origin, self), Context.RequestAborted).ConfigureAwait(false);
        if (grant.IsFailure)
        {
            CredentialSchemes.Refuse(Context, grant.Error);
            return AuthenticateResult.Fail(grant.Error.Message);
        }

        List<Claim> claims =
        [
            new(PrismRagClaimTypes.Credential, CredentialKinds.EmbedToken),
            new(PrismRagClaimTypes.Workspace, grant.Value.Workspace.ToString()),
            new(PrismRagClaimTypes.EmbedResource, $"{grant.Value.ResourceKind}:{grant.Value.ResourceId}"),
        ];
        if (grant.Value.TokenId is { } id)
        {
            claims.Add(new(PrismRagClaimTypes.CredentialId, id.ToString()));
        }

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, CredentialSchemes.EmbedToken)), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => CredentialSchemes.ChallengeAsync(Context, "Send the embed token as Authorization: Bearer.", Context.RequestAborted);
}

/// <summary>
/// <c>Authorization: Bearer prismrag_scim_…</c> on the SCIM paths (FR-ID-007): authenticates an identity provider's
/// provisioning client, without a user or a workspace. The token's form, the row its prefix finds, its secret against
/// the stored hash in constant time, revocation and expiry are checked; the use is written down at most once a minute.
/// A refusal is a SCIM error (RFC 7644, section 3.12).
/// </summary>
internal sealed class ScimTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IdentityDbContext context, TimeProvider timeProvider) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Path.StartsWithSegments(CredentialSchemes.ScimPath, StringComparison.OrdinalIgnoreCase) || CredentialSchemes.BearerOf(Context) is not { } presented)
        {
            return AuthenticateResult.NoResult();
        }

        var secret = ScimTokenSecret.Parse(presented);
        var token = secret is null ? null : await context.ScimTokens.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Prefix == secret.Prefix, Context.RequestAborted).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (token is null || !secret!.Matches(token.TokenHash) || !token.IsUsable(now))
        {
            return AuthenticateResult.Fail("The provisioning token is not valid.");
        }

        if (token.IsUseToRecord(now))
        {
            await context.ScimTokens.Where(candidate => candidate.Id == token.Id).ExecuteUpdateAsync(set => set.SetProperty(candidate => candidate.LastUsedAt, now), Context.RequestAborted).ConfigureAwait(false);
        }

        List<Claim> claims = [new(PrismRagClaimTypes.Credential, CredentialKinds.ScimToken), new(PrismRagClaimTypes.CredentialId, token.Id.ToString())];
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, CredentialSchemes.ScimToken)), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.ContentType = ScimSchemas.MediaType;
        await Response.WriteAsync(new ScimError(401, null, "Send a provisioning token as Authorization: Bearer.").ToJson().ToJsonString(), Context.RequestAborted).ConfigureAwait(false);
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = ScimSchemas.MediaType;
        await Response.WriteAsync(new ScimError(403, null, "The provisioning token does not open this.").ToJson().ToJsonString(), Context.RequestAborted).ConfigureAwait(false);
    }
}
