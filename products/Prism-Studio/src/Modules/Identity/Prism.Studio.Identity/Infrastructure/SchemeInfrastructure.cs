using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>The authentication schemes the Identity module adds (L08, section 1): the session cookie, and on the SCIM paths an identity
/// provider's provisioning token. API keys, embed tokens and the development keys are not schemes: Studio's workspace middleware resolves a
/// bearer credential with the workspace the path names (T4.7), so a request with an Authorization header outside SCIM is left to it.</summary>
internal static class CredentialSchemes
{
    /// <summary>The default scheme, which forwards to the one the request belongs to.</summary>
    public const string Default = "PrismStudio";

    /// <summary>The provisioning token's scheme.</summary>
    public const string ScimToken = "ScimToken";

    /// <summary>The path under which provisioning tokens are accepted.</summary>
    public static readonly PathString ScimPath = new(ScimSchemas.BasePath);

    /// <summary>The SCIM paths take a provisioning token; every other request is the session's.</summary>
    public static string Select(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Request.Path.StartsWithSegments(ScimPath, StringComparison.OrdinalIgnoreCase) ? ScimToken : SessionCookie.Scheme;
    }

    /// <summary>The bearer value of the request, if it has one.</summary>
    public static string? BearerOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && header.Length > 7 ? header[7..].Trim() : null;
    }
}

/// <summary>
/// <c>Authorization: Bearer</c> with a provisioning token on the SCIM paths: authenticates an identity provider's provisioning client, without a
/// user or a workspace. The token's form, the row its prefix finds, its secret against the stored hash in constant time, revocation and
/// expiry are checked; the use is written down at most once a minute. A refusal is a SCIM error (RFC 7644, section 3.12). Received from
/// Prism-RAG's Identity module.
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

        List<Claim> claims = [new(IdentityClaimTypes.Credential, CredentialKinds.ScimToken), new("prism.studio:credential_id", token.Id.ToString())];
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
