using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>The signed-in person as the web client reads them (L09; the client's <c>Me</c>).</summary>
internal sealed record MeResponse(Guid Id, string Name, string Email, IReadOnlyList<UserWorkspace> Workspaces, MfaSummary Mfa, bool IsOperator, bool CanCreateWorkspaces, string Locale)
{
    /// <summary>The session's expiry times, for the warning two minutes ahead (L08, section 1.1).</summary>
    public SessionExpiry? Session { get; init; }

    /// <summary>The person behind a principal, with a fresh forgery token for it.</summary>
    public static async Task<MeResponse?> ForAsync(HttpContext context, ClaimsPrincipal principal, UserId id)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = context.RequestServices;
        var users = services.GetRequiredService<IdentityDbContext>();
        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == id, context.RequestAborted).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        Forgery.Issue(context, principal);
        var workspaces = services.GetRequiredService<IUserWorkspaces>();
        var session = await SessionExpiry.OfAsync(context, users).ConfigureAwait(false);
        return new MeResponse(user.Id.Value, user.DisplayName, user.Email, await workspaces.ListAsync(user.Id.Value, context.RequestAborted).ConfigureAwait(false),
            await MfaSummary.OfAsync(users, user, context.RequestAborted).ConfigureAwait(false), user.IsPlatformAdmin, workspaces.CanCreate, user.Preferences.Locale)
        {
            Session = session,
        };
    }
}

/// <summary>When the session ends if idle, and at the latest.</summary>
internal sealed record SessionExpiry(DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt)
{
    /// <summary>The expiry of the request's session; for a session just opened, from the settings.</summary>
    public static async Task<SessionExpiry> OfAsync(HttpContext context, IdentityDbContext users)
    {
        if (SessionCookies.CurrentSessionId(context) is { } id
            && await users.Sessions.AsNoTracking().SingleOrDefaultAsync(session => session.Id == id, context.RequestAborted).ConfigureAwait(false) is { } session)
        {
            return new SessionExpiry(session.ExpiresAt, session.AbsoluteExpiresAt);
        }

        var options = context.RequestServices.GetRequiredService<IdentityModuleOptions>();
        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        return new SessionExpiry(now + options.SessionSlidingExpiration, now + options.SessionAbsoluteExpiration);
    }
}

/// <summary>The person's second factors: whether they have one, and the methods a sign-in can be finished with (<c>totp</c>, <c>passkey</c>,
/// <c>recovery</c>).</summary>
internal sealed record MfaSummary(bool Enrolled, IReadOnlyList<string> Methods)
{
    public static async Task<MfaSummary> OfAsync(IdentityDbContext users, User user, CancellationToken cancellationToken)
    {
        var methods = (await MfaService.MethodsAsync(users, user, cancellationToken).ConfigureAwait(false))
            .Select(method => method == SecondFactorMethods.RecoveryCode ? "recovery" : method).ToList();
        return new MfaSummary(methods.Count > 0, methods);
    }
}

/// <summary>The person's passkeys, as a page.</summary>
internal sealed record PasskeyPage(IReadOnlyList<PasskeyResponse> Items);

/// <summary>A passkey just registered; with the recovery codes, shown once, when it is the person's first second factor.</summary>
internal sealed record RegisteredPasskey(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt)
{
    public IReadOnlyList<string>? RecoveryCodes { get; init; }
}

/// <summary>A passkey to register: the browser's attestation, and a name.</summary>
internal sealed record StudioPasskeyRequest(JsonElement Attestation, string? Name = null);

/// <summary>The second factor of a waiting sign-in: a code (<c>totp</c>, <c>recovery</c>) or a passkey's assertion.</summary>
internal sealed record StudioSecondFactorRequest(string Method, string? Code = null, JsonElement? Assertion = null);

/// <summary>A passkey's assertion, to sign in with it alone.</summary>
internal sealed record PasskeySignInRequest(JsonElement Assertion);

/// <summary>Whom a passwordless sign-in is for.</summary>
internal sealed record PasskeyOptionsRequest(string? Email = null);

/// <summary>A forgotten password: where to send the reset.</summary>
internal sealed record ForgotPasswordRequest(string Email);

/// <summary>How this deployment signs people in (design 12, section 6.1).</summary>
internal sealed record AuthOptionsResponse(string Tenancy, bool Password, bool Passkeys, IReadOnlyList<AuthProvider> Providers)
{
    /// <summary>Who may register themselves: <c>closed</c>, <c>open</c> or <c>invitation</c> (<c>Prism:Studio:Identity:Registration</c>). Added
    /// after 1.0.0, so a property the description does not require.</summary>
    public string? Registration { get; init; }

    /// <summary>Whether the first administrator can still be set up with the host's one-time code: no account exists yet, as the bootstrap route
    /// itself would tell anyone who tried. Added after 1.0.0.</summary>
    public bool? Bootstrap { get; init; }
}

/// <summary>An identity provider offered for sign-in.</summary>
internal sealed record AuthProvider(string Id, string Name);

/// <summary>A session of the person.</summary>
internal sealed record SessionResponse(string Id, bool Current, string Agent, string Address, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);

/// <summary>The person's sessions, as a page.</summary>
internal sealed record SessionPage(IReadOnlyList<SessionResponse> Items);

/// <summary>The forgery token (L08, section 1.1): the framework's cookie token, HttpOnly, and the request token in the readable cookie
/// <see cref="ReadableCookie"/>, which the web client sends back in X-CSRF-Token. The token is bound to the user, so it is issued again whenever
/// the person signs in or out.</summary>
internal static class Forgery
{
    /// <summary>The readable cookie the web client takes the token from.</summary>
    public const string ReadableCookie = "prism-studio-csrf";

    /// <summary>Issues the token for the principal given, or for the request's user.</summary>
    public static void Issue(HttpContext context, ClaimsPrincipal? principal = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (principal is not null)
        {
            context.User = principal;
        }

        var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        var cookies = context.RequestServices.GetRequiredService<HostCookies>();
        context.Response.Cookies.Append(ReadableCookie, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            Secure = cookies.Prefixed || context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
        });
    }
}

/// <summary>No workspaces, until the Workspaces module answers (T4.2).</summary>
internal sealed class NoUserWorkspaces : IUserWorkspaces
{
    public bool CanCreate => false;

    public ValueTask<IReadOnlyList<UserWorkspace>> ListAsync(Guid user, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<UserWorkspace>>([]);
}
