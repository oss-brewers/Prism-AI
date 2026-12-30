using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

using Error = Prism.Studio.Kernel.Error;

/// <summary>A sign-in waiting for its second factor: the user, how the first factor was given, and until when it waits.</summary>
/// <param name="User">The user whose password, or whose provider, was right.</param>
/// <param name="FirstFactor"><see cref="AuthenticationMethods.Password"/> or <see cref="AuthenticationMethods.External"/>.</param>
/// <param name="ExpiresAt">When it stops waiting.</param>
internal sealed record PendingSignIn(UserId User, string FirstFactor, DateTimeOffset ExpiresAt);

/// <summary>
/// The short-lived cookies of the second factor, sealed by the host's Data Protection as the external sign-in's state
/// is: the sign-in waiting for its second factor (five minutes), and a passkey ceremony between its options and the
/// browser's answer. Both are HTTP-only and <c>SameSite=Strict</c>; where plain HTTP is not allowed they take the
/// <c>__Host-</c> prefix (<see cref="HostCookies"/>), and otherwise they are scoped to the API. The names here are
/// without the prefix, and also name the purpose of each cookie's protector.
/// </summary>
internal static class MfaCookies
{
    public const string Pending = "prism-studio-mfa";

    public const string Ceremony = "prism-studio-passkey";

    /// <summary>How long a sign-in waits for its second factor, and a passkey ceremony for its answer.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public static void Write<T>(HttpContext context, string name, T value)
    {
        var sealedValue = Protector(context, name).Protect(JsonSerializer.Serialize(value));
        context.Response.Cookies.Append(Cookies(context).Name(name), sealedValue, Options(context));
    }

    public static T? Read<T>(HttpContext context, string name)
        where T : class
    {
        if (!context.Request.Cookies.TryGetValue(Cookies(context).Name(name), out var sealedValue) || string.IsNullOrEmpty(sealedValue))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(Protector(context, name).Unprotect(sealedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public static void Clear(HttpContext context, string name) => context.Response.Cookies.Delete(Cookies(context).Name(name), Options(context));

    /// <summary>The sign-in waiting for a second factor in this browser, if it has not expired.</summary>
    public static PendingSignIn? PendingOf(HttpContext context) =>
        Read<PendingSignIn>(context, Pending) is { } pending && pending.ExpiresAt > context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() ? pending : null;

    private static IDataProtector Protector(HttpContext context, string name) =>
        context.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Prism.Studio.Identity.SecondFactor.v1", name);

    private static HostCookies Cookies(HttpContext context) => context.RequestServices.GetRequiredService<HostCookies>();

    private static CookieOptions Options(HttpContext context) => Cookies(context).Options(context.Request, SameSiteMode.Strict, "/api/v1", Lifetime);
}

/// <summary>
/// The second factors (FR-ID-005): <c>/api/v1/me/mfa</c>, where the signed-in user sets up and removes an authenticator
/// app, passkeys and recovery codes; and <c>/api/v1/auth/second-factor</c>, where a sign-in whose password was right
/// is finished with one. Setting up the first second factor opens the session again with it, and ends the others.
/// </summary>
internal static class MfaEndpoints
{
    /// <summary>Maps the second factors of the signed-in person (L09: <c>/me/mfa</c>, <c>/me/passkeys</c>) and the end of a sign-in that waits
    /// for one (<c>/auth/mfa</c>).</summary>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var mfa = endpoints.MapGroup("/api/v1/me/mfa").WithTags("Profile").Protected().ActsOutsideWorkspaces()
            .RequireSignedIn("The signed-in user's own second factors.");
        mfa.MapGet("/", StatusAsync).WithName("GetMfaStatus").Produces<MfaSummary>();
        mfa.MapPost("/totp", BeginTotpAsync).WithName("BeginTotpEnrolment").Produces<TotpEnrolmentResponse>();
        mfa.MapPost("/totp:confirm", ConfirmTotpAsync).WithName("ConfirmTotpEnrolment").Produces<MfaEnrolmentResponse>().Audited("mfa.totp_enable", "user");
        mfa.MapDelete("/totp", DisableTotpAsync).WithName("DisableTotp").Produces(StatusCodes.Status204NoContent).Audited("mfa.totp_disable", "user");
        mfa.MapPost("/recovery-codes", RegenerateAsync).WithName("RegenerateRecoveryCodes").Produces<RecoveryCodesResponse>().Audited("mfa.recovery_codes_regenerate", "user");

        var passkeys = endpoints.MapGroup("/api/v1/me/passkeys").WithTags("Profile").Protected().ActsOutsideWorkspaces()
            .RequireSignedIn("The signed-in user's own passkeys.");
        passkeys.MapGet("/", ListPasskeysAsync).WithName("ListPasskeys").Produces<PasskeyPage>();
        passkeys.MapPost("/options", PasskeyCreationOptionsAsync).WithName("GetPasskeyCreationOptions").Produces<JsonElement>();
        passkeys.MapPost("/", RegisterPasskeyAsync).WithName("RegisterPasskey").Produces<RegisteredPasskey>(StatusCodes.Status201Created).Audited("mfa.passkey_register", "user");
        passkeys.MapDelete("/{passkey:guid}", RemovePasskeyAsync).WithName("RemovePasskey").Produces(StatusCodes.Status204NoContent).Audited("mfa.passkey_remove", "passkey", "passkey");

        var second = endpoints.MapGroup("/api/v1/auth").WithTags("Authentication").Protected().ActsOutsideWorkspaces()
            .AllowAnonymousBecause("A sign-in whose first factor was right is finished with its second factor before it has a session.");
        second.MapPost("/mfa", SecondFactorAsync).WithName("VerifySecondFactor").Produces<MeResponse>().Audited("auth.second_factor", "user");
    }

    /// <summary>
    /// Holds a sign-in whose first factor was right until its second factor is given: the sealed cookie names the user,
    /// and the call is audited as refused for want of the second factor.
    /// </summary>
    public static void HoldForSecondFactor(HttpContext context, SignedInUser user, string firstFactor)
    {
        MfaCookies.Write(context, MfaCookies.Pending, new PendingSignIn(user.Id, firstFactor, context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() + MfaCookies.Lifetime));
        context.SetAuditActor(user.Id);
        context.SetAuditFailure(IdentityErrorCodes.SecondFactorRequired);
    }

    private static async Task<IResult> StatusAsync(HttpContext context, IdentityDbContext users) =>
        UserOf(context) is { } user && await users.Users.FindAsync([user], context.RequestAborted).ConfigureAwait(false) is { } found
            ? Results.Ok(await MfaSummary.OfAsync(users, found, context.RequestAborted).ConfigureAwait(false))
            : Unauthenticated();

    private static async Task<IResult> ListPasskeysAsync(HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var status = await mfa.StatusAsync(user, context.RequestAborted).ConfigureAwait(false);
        return status.IsFailure ? status.Error.ToProblem() : Results.Ok(new PasskeyPage(status.Value.Passkeys));
    }

    private static async Task<IResult> BeginTotpAsync(HttpContext context, MfaService mfa) =>
        UserOf(context) is { } user ? (await mfa.BeginTotpAsync(user, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : Unauthenticated();

    private static async Task<IResult> ConfirmTotpAsync(ConfirmTotpRequest request, HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        var result = await mfa.ConfirmTotpAsync(user, request.Code, context.RequestAborted, SessionCookies.CurrentSessionId(context)).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        await ReopenWithSecondFactorAsync(context).ConfigureAwait(false);
        return Results.Ok(result.Value);
    }

    private static async Task<IResult> DisableTotpAsync(HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        var result = await mfa.DisableTotpAsync(user, context.RequestAborted, SessionCookies.CurrentSessionId(context)).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        await ReopenWithoutSecondFactorAsync(context, result.Value).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> RegenerateAsync(HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        return (await mfa.RegenerateRecoveryCodesAsync(user, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> PasskeyCreationOptionsAsync(HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var begun = await mfa.BeginPasskeyRegistrationAsync(user, context, context.RequestAborted).ConfigureAwait(false);
        if (begun.IsFailure)
        {
            return begun.Error.ToProblem();
        }

        MfaCookies.Write(context, MfaCookies.Ceremony, begun.Value.Ceremony);
        return Results.Ok(begun.Value.Options);
    }

    private static async Task<IResult> RegisterPasskeyAsync(StudioPasskeyRequest request, HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        var ceremony = MfaCookies.Read<PasskeyCeremony>(context, MfaCookies.Ceremony);
        MfaCookies.Clear(context, MfaCookies.Ceremony);
        if (request.Attestation.ValueKind != JsonValueKind.Object)
        {
            return MfaErrors.PasskeyInvalid.ToProblem();
        }

        var result = await mfa.CompletePasskeyRegistrationAsync(user, ceremony, request.Attestation.GetRawText(), request.Name, context, context.RequestAborted, SessionCookies.CurrentSessionId(context)).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        await ReopenWithSecondFactorAsync(context).ConfigureAwait(false);
        var passkey = result.Value.Passkey!;
        return Results.Created(new Uri($"/api/v1/me/passkeys/{passkey.Id:D}", UriKind.Relative),
            new RegisteredPasskey(passkey.Id, passkey.Name, passkey.CreatedAt, passkey.LastUsedAt) { RecoveryCodes = result.Value.RecoveryCodes });
    }

    private static async Task<IResult> RemovePasskeyAsync(Guid passkey, HttpContext context, MfaService mfa)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var result = await mfa.RemovePasskeyAsync(user, passkey, context.RequestAborted, SessionCookies.CurrentSessionId(context)).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await ReopenWithoutSecondFactorAsync(context, result.Value).ConfigureAwait(false);
        }

        return Done(result);
    }

    // L09: { method: totp | recovery, code } or { method: passkey, assertion }, against the sign-in waiting in this browser.
    private static async Task<IResult> SecondFactorAsync(StudioSecondFactorRequest request, HttpContext context, MfaService mfa, SignInThrottle throttle)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.WaitOfAsync(address, context.RequestAborted).ConfigureAwait(false) is { } wait)
        {
            return AuthEndpoints.Throttled(context, wait);
        }

        if (MfaCookies.PendingOf(context) is not { } pending)
        {
            return MfaErrors.SecondFactorExpired.ToProblem();
        }

        context.SetAuditTarget(pending.User.ToString());
        context.SetAuditActor(pending.User);
        Kernel.Result<User> verified;
        if (request.Method == SecondFactorMethods.Passkey)
        {
            var ceremony = MfaCookies.Read<PasskeyCeremony>(context, MfaCookies.Ceremony);
            MfaCookies.Clear(context, MfaCookies.Ceremony);
            verified = await mfa.VerifyPasskeyAsync(pending.User, ceremony, request.Assertion is { ValueKind: JsonValueKind.Object } assertion ? assertion.GetRawText() : "{}",
                context, context.RequestAborted).ConfigureAwait(false);
        }
        else
        {
            var method = request.Method == "recovery" ? SecondFactorMethods.RecoveryCode : request.Method;
            verified = await mfa.VerifyCodeAsync(pending.User, method, request.Code, context.RequestAborted).ConfigureAwait(false);
        }

        if (verified.IsFailure)
        {
            await throttle.FailedAsync(address, context.RequestAborted).ConfigureAwait(false);
        }

        return await FinishAsync(context, pending, verified).ConfigureAwait(false);
    }

    /// <summary>The options of a passkey's assertion for the sign-in waiting in this browser, and the ceremony's cookie; null without one.</summary>
    public static async Task<IResult?> PendingPasskeyOptionsAsync(HttpContext context, MfaService mfa)
    {
        if (MfaCookies.PendingOf(context) is not { } pending)
        {
            return null;
        }

        var begun = await mfa.BeginPasskeyAssertionAsync(pending.User, context, context.RequestAborted).ConfigureAwait(false);
        if (begun.IsFailure)
        {
            return begun.Error.ToProblem();
        }

        MfaCookies.Write(context, MfaCookies.Ceremony, begun.Value.Ceremony);
        return Results.Ok(begun.Value.Options);
    }

    // The second factor was right: the waiting sign-in becomes a session that says both factors were given.
    private static async Task<IResult> FinishAsync(HttpContext context, PendingSignIn pending, Kernel.Result<User> verified)
    {
        if (verified.IsFailure)
        {
            return verified.Error.ToProblem();
        }

        MfaCookies.Clear(context, MfaCookies.Pending);
        var user = verified.Value;
        var principal = await AuthEndpoints.StartSessionAsync(context, new SignedInUser(user.Id, user.Email, user.DisplayName, user.IsPlatformAdmin, []), [pending.FirstFactor, AuthenticationMethods.MultiFactor], context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(await MeResponse.ForAsync(context, principal, user.Id).ConfigureAwait(false));
    }

    // Setting up a second factor proves it: the session it was set up in records it (the cookie handler renews the
    // session's ticket under its key), as the other sessions were ended.
    private static async Task ReopenWithSecondFactorAsync(HttpContext context)
    {
        var claims = context.User.Claims.Where(claim => claim.Type != IdentityClaimTypes.AuthenticationMethod).ToList();
        var methods = context.User.FindAll(IdentityClaimTypes.AuthenticationMethod).Select(claim => claim.Value).Where(method => method != AuthenticationMethods.MultiFactor).DefaultIfEmpty(AuthenticationMethods.Password).ToList();
        claims.AddRange(methods.Append(AuthenticationMethods.MultiFactor).Select(method => new Claim(IdentityClaimTypes.AuthenticationMethod, method)));
        await AuthEndpoints.SignInPrincipalAsync(context, claims, context.RequestAborted).ConfigureAwait(false);
    }

    // Removing the last second factor takes it from the session it was removed in too (the account's other sessions were ended): a
    // workspace whose policy asks for a second factor no longer admits the session.
    private static async Task ReopenWithoutSecondFactorAsync(HttpContext context, bool secondFactorLeft)
    {
        if (secondFactorLeft || !context.User.HasClaim(IdentityClaimTypes.AuthenticationMethod, AuthenticationMethods.MultiFactor))
        {
            return;
        }

        var claims = context.User.Claims.Where(claim => claim.Type != IdentityClaimTypes.AuthenticationMethod || claim.Value != AuthenticationMethods.MultiFactor).ToList();
        if (!claims.Exists(claim => claim.Type == IdentityClaimTypes.AuthenticationMethod))
        {
            claims.Add(new Claim(IdentityClaimTypes.AuthenticationMethod, AuthenticationMethods.Password));
        }

        await AuthEndpoints.SignInPrincipalAsync(context, claims, context.RequestAborted).ConfigureAwait(false);
    }

    private static IResult Done(Kernel.Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    private static UserId? UserOf(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(IdentityClaimTypes.UserId), out var user) ? user : null;
}
