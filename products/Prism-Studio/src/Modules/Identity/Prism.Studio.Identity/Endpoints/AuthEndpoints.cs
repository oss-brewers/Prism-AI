using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

using Error = Prism.Studio.Kernel.Error;
using Result = Prism.Studio.Kernel.Result;

/// <summary>
/// <c>/api/v1/auth/*</c> and <c>/api/v1/me</c>. Each endpoint sends one command or query and maps its result. Every
/// request to them must arrive over HTTPS outside development, and every state-changing one must carry the
/// anti-forgery token, sign-in included, so that another site cannot sign a visitor in or out. External sign-in is a
/// pair of GETs, the start and the provider's callback, which the state of a sealed cookie ties together instead.
/// </summary>
internal static class AuthEndpoints
{
    /// <summary>The header a state-changing request carries the anti-forgery token in.</summary>
    public const string AntiforgeryHeader = RequestProtection.AntiforgeryHeader;

    /// <summary>The anti-forgery cookie, without the <c>__Host-</c> prefix it takes where plain HTTP is not allowed (<see cref="HostCookies"/>).</summary>
    public const string AntiforgeryCookie = "prism-studio-af";

    /// <summary>Maps the sign-in routes (L09: <c>/auth/*</c>) and the signed-in person's own (<c>/me</c>, <c>/me/sessions</c>).</summary>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/v1/auth").WithTags("Authentication").Protected().ActsOutsideWorkspaces()
            .AllowAnonymousBecause("Signing in and out, registering, recovering an account and bootstrap happen without a session.");
        auth.MapGet("/options", OptionsAsync).WithName("GetAuthOptions").Produces<AuthOptionsResponse>();
        auth.MapPost("/sign-in", SignInAsync).WithName("SignIn").Produces<MeResponse>().Audited("auth.sign_in", "user");
        auth.MapPost("/sign-out", (Delegate)SignOutAsync).WithName("SignOut").Produces(StatusCodes.Status204NoContent).Audited("auth.sign_out", "user");
        auth.MapPost("/passkey/options", PasskeyOptionsAsync).WithName("GetPasskeyRequestOptions").Produces<JsonElement>();
        auth.MapPost("/passkey", PasskeySignInAsync).WithName("SignInWithPasskey").Produces<MeResponse>().Audited("auth.sign_in", "user");
        auth.MapPost("/forgot-password", ForgotPasswordAsync).WithName("ForgotPassword").Produces(StatusCodes.Status202Accepted);
        auth.MapPost("/register", RegisterAsync).WithName("Register").Produces(StatusCodes.Status202Accepted);
        auth.MapPost("/password/reset", ResetAsync).WithName("ResetPassword").Produces(StatusCodes.Status204NoContent).Audited("auth.password_reset");
        auth.MapPost("/email/confirm", ConfirmEmailAsync).WithName("ConfirmEmail").Produces(StatusCodes.Status204NoContent);
        auth.MapPost("/email/resend", ResendConfirmationAsync).WithName("ResendEmailConfirmation").Produces(StatusCodes.Status202Accepted);

        // External sign-in over OpenID Connect (L08, section 1.1): the start that sends the browser to a provider, and the callback it returns to.
        auth.MapGet("/oidc/{provider}", StartExternalAsync).WithName("StartExternalSignIn").Produces(StatusCodes.Status302Found);
        auth.MapGet("/oidc/{provider}/callback", CompleteExternalAsync).WithName("CompleteExternalSignIn").Produces(StatusCodes.Status302Found)
            .Audited("auth.external_sign_in", "provider", "provider");
        auth.MapPost("/bootstrap", BootstrapAsync).WithName("Bootstrap").Produces(StatusCodes.Status201Created).Audited("auth.bootstrap");

        var me = endpoints.MapGroup("/api/v1/me").WithTags("Profile").Protected().ActsOutsideWorkspaces()
            .RequireSignedIn("The signed-in user's own profile, password and sessions.");
        me.MapGet("/", (Delegate)GetMeAsync).WithName("GetMe").Produces<MeResponse>();
        me.MapPatch("/", UpdateMeAsync).WithName("UpdateMe").Produces<MeResponse>();
        me.MapPost("/password", ChangePasswordAsync).WithName("ChangePassword").Produces(StatusCodes.Status204NoContent).Audited("auth.password_change");
        me.MapGet("/sessions", ListSessionsAsync).WithName("ListSessions").Produces<SessionPage>();
        me.MapDelete("/sessions", EndAllSessionsAsync).WithName("EndAllSessions").Produces(StatusCodes.Status204NoContent).Audited("auth.sign_out", "user");
        me.MapDelete("/sessions/{session}", EndSessionAsync).WithName("EndSession").Produces(StatusCodes.Status204NoContent).Audited("auth.sign_out", "session", "session");
    }

    private static async Task<IResult> OptionsAsync(HttpContext context, ExternalLoginService external, Microsoft.Extensions.Configuration.IConfiguration configuration,
        IdentityModuleOptions options, IdentityDbContext users)
    {
        // An anonymous visitor gets a forgery token too, for the sign-in that follows.
        Forgery.Issue(context);
        var single = string.Equals(configuration["Prism:Studio:Tenancy:Mode"], "Single", StringComparison.OrdinalIgnoreCase);
        var registration = options.Registration switch
        {
            RegistrationMode.Open => "open",
            RegistrationMode.InvitationOnly => "invitation",
            _ => "closed",
        };
        var bootstrap = !await users.Users.AnyAsync(context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new AuthOptionsResponse(single ? "single" : "multi", Password: true, Passkeys: true,
            [.. external.Providers().Select(provider => new AuthProvider(provider.Id, provider.DisplayName))])
        {
            Registration = registration,
            Bootstrap = bootstrap,
        });
    }

    private static async Task<IResult> ForgotPasswordAsync(ForgotPasswordRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new RequestPasswordResetCommand(request.Email), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Accepted(value: new { sent = true });
    }

    private static async Task<IResult> GetMeAsync(HttpContext context) =>
        UserOf(context) is { } user && await MeResponse.ForAsync(context, context.User, user).ConfigureAwait(false) is { } me ? Results.Ok(me) : Unauthenticated();

    private static async Task<IResult> UpdateMeAsync(MeChange request, HttpContext context, IDispatcher dispatcher)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var changed = await dispatcher.SendAsync(new UpdateProfileCommand(user, new UpdateProfileRequest(request.Name, request.Locale)), context.RequestAborted).ConfigureAwait(false);
        return changed.IsFailure ? changed.Error.ToProblem() : Results.Ok(await MeResponse.ForAsync(context, context.User, user).ConfigureAwait(false));
    }

    private static async Task<IResult> ListSessionsAsync(HttpContext context, IdentityDbContext users, TimeProvider time)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var current = SessionCookies.CurrentSessionId(context);
        var now = time.GetUtcNow();
        var sessions = await users.Sessions.AsNoTracking().Where(session => session.UserId == user && session.RevokedAt == null && session.AbsoluteExpiresAt > now)
            .OrderByDescending(session => session.LastSeenAt).ToListAsync(context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new SessionPage([.. sessions.Select(session =>
            new SessionResponse(session.Id, session.Id == current, session.Agent ?? string.Empty, session.Address ?? string.Empty, session.CreatedAt, session.LastSeenAt))]));
    }

    // "Sign out everywhere" (L08, section 1.1): every session of the person ends, this one too.
    private static async Task<IResult> EndAllSessionsAsync(HttpContext context, IdentityDbContext users, TimeProvider time)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        await UserAdministration.EndSessionsAsync(users, user, time.GetUtcNow(), context.RequestAborted).ConfigureAwait(false);
        await users.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
        await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> EndSessionAsync(string session, HttpContext context, IdentityDbContext users, TimeProvider time)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var row = await users.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == session && candidate.UserId == user && candidate.RevokedAt == null, context.RequestAborted).ConfigureAwait(false);
        if (row is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such session.").ToProblem();
        }

        row.Revoke(time.GetUtcNow());
        await users.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
        if (session == SessionCookies.CurrentSessionId(context))
        {
            await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    // The options of a passkey's assertion: for the sign-in waiting in this browser for its second factor; with an address, for an account whose
    // passkey is its only credential; and without one, for any discoverable passkey of the site, which names its account itself (L08, section
    // 1.1; T12.5).
    private static async Task<IResult> PasskeyOptionsAsync(PasskeyOptionsRequest? request, HttpContext context, MfaService mfa, IdentityDbContext users)
    {
        if (await MfaEndpoints.PendingPasskeyOptionsAsync(context, mfa).ConfigureAwait(false) is { } pending)
        {
            return pending;
        }

        var email = request?.Email?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            var (options, ceremony) = await mfa.BeginDiscoverablePasskeyAssertionAsync(context).ConfigureAwait(false);
            MfaCookies.Write(context, MfaCookies.Ceremony, ceremony);
            return Results.Ok(options);
        }

        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Email == email && candidate.Status == UserStatus.Active, context.RequestAborted).ConfigureAwait(false);
        if (user is null)
        {
            return Error.Unauthenticated(IdentityErrorCodes.InvalidCredentials, "No passkey of this account can sign in.").ToProblem();
        }

        var begun = await mfa.BeginPasskeyAssertionAsync(user.Id, context, context.RequestAborted).ConfigureAwait(false);
        if (begun.IsFailure)
        {
            return Error.Unauthenticated(IdentityErrorCodes.InvalidCredentials, "No passkey of this account can sign in.").ToProblem();
        }

        MfaCookies.Write(context, MfaCookies.Ceremony, begun.Value.Ceremony);
        return Results.Ok(begun.Value.Options);
    }

    // A passkey signs in alone, and is then also the second factor.
    private static async Task<IResult> PasskeySignInAsync(PasskeySignInRequest request, HttpContext context, MfaService mfa)
    {
        var ceremony = MfaCookies.Read<PasskeyCeremony>(context, MfaCookies.Ceremony);
        MfaCookies.Clear(context, MfaCookies.Ceremony);
        if (ceremony is null || request.Assertion.ValueKind != JsonValueKind.Object)
        {
            return Error.Unauthenticated(IdentityErrorCodes.InvalidCredentials, "The passkey could not sign in.").ToProblem();
        }

        // A ceremony of an account (an address was given) names its user; a discoverable one names none until the passkey does.
        if (ceremony.User is { } named)
        {
            context.SetAuditActor(named);
        }

        var verified = ceremony.User is { } account
            ? await mfa.VerifyPasskeyAsync(account, ceremony, request.Assertion.GetRawText(), context, context.RequestAborted).ConfigureAwait(false)
            : await mfa.VerifyDiscoverablePasskeyAsync(ceremony, request.Assertion.GetRawText(), context, context.RequestAborted).ConfigureAwait(false);
        if (verified.IsFailure)
        {
            context.SetAuditFailure(verified.Error.Code);
            return verified.Error.ToProblem();
        }

        var user = verified.Value;
        context.SetAuditActor(user.Id);
        var principal = await StartSessionAsync(context, new SignedInUser(user.Id, user.Email, user.DisplayName, user.IsPlatformAdmin, []), ["passkey", AuthenticationMethods.MultiFactor], context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(await MeResponse.ForAsync(context, principal, user.Id).ConfigureAwait(false));
    }

    /// <summary>Writes the problem document of an error as the response; nothing is written to a request the client abandoned.</summary>
    public static Task WriteProblemAsync(HttpContext context, Error error, CancellationToken cancellationToken) =>
        WriteProblemAsync(context, error.ToStudio(), cancellationToken);

    /// <summary>Writes the problem document of Studio's error as the response.</summary>
    public static async Task WriteProblemAsync(HttpContext context, Prism.Studio.Error error, CancellationToken cancellationToken)
    {
        var problem = ProblemMapping.ToProblemDetails(error);
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        if (!cancellationToken.IsCancellationRequested && context.RequestServices.GetService<IProblemDetailsService>() is { } problems)
        {
            await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> SignInAsync(SignInRequest request, HttpContext context, IDispatcher dispatcher, SignInThrottle throttle)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.WaitOfAsync(address, context.RequestAborted).ConfigureAwait(false) is { } wait)
        {
            return Throttled(context, wait);
        }

        var result = await dispatcher.SendAsync(new SignInCommand(request.Email, request.Password), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            if (result.Error.Code == IdentityErrorCodes.InvalidCredentials)
            {
                await throttle.FailedAsync(address, context.RequestAborted).ConfigureAwait(false);
            }

            return result.Error.ToProblem();
        }

        // An account with a second factor waits for it: no session yet, and the browser is told which methods finish the sign-in.
        if (result.Value.SecondFactors.Count > 0)
        {
            context.SetAuditTarget(result.Value.Id.ToString());
            MfaEndpoints.HoldForSecondFactor(context, result.Value, AuthenticationMethods.Password);
            return Results.Ok(new { mfaRequired = true, methods = result.Value.SecondFactors.Select(method => method == SecondFactorMethods.RecoveryCode ? "recovery" : method) });
        }

        var principal = await StartSessionAsync(context, result.Value, [AuthenticationMethods.Password], context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(await MeResponse.ForAsync(context, principal, result.Value.Id).ConfigureAwait(false));
    }

    /// <summary>
    /// Opens the session of a user who signed in, with how they proved who they are, and names them as the actor of the
    /// call's audit record, and as its target for a local sign-in; a sign-in through a provider keeps the provider as its target.
    /// </summary>
    public static async Task<ClaimsPrincipal> StartSessionAsync(HttpContext context, SignedInUser user, IReadOnlyList<string> methods, CancellationToken cancellationToken, bool userIsTarget = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<Claim> claims = [new(IdentityClaimTypes.UserId, user.Id.ToString()), new(IdentityClaimTypes.Credential, CredentialKinds.Session), new(ClaimTypes.Name, user.DisplayName), new(ClaimTypes.Email, user.Email)];
        if (user.IsPlatformAdmin)
        {
            claims.Add(new Claim(IdentityClaimTypes.Operator, "true"));
        }

        claims.AddRange(methods.Distinct(StringComparer.Ordinal).Select(method => new Claim(IdentityClaimTypes.AuthenticationMethod, method)));
        context.SetAuditActor(user.Id);
        if (userIsTarget)
        {
            context.SetAuditTarget(user.Id.ToString());
        }

        return await SignInPrincipalAsync(context, claims, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens a session with the claims given; the principal it holds.</summary>
    public static async Task<ClaimsPrincipal> SignInPrincipalAsync(HttpContext context, IEnumerable<Claim> claims, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SessionCookie.Scheme, ClaimTypes.Name, ClaimTypes.Role));
        await context.SignInAsync(SessionCookie.Scheme, principal, new AuthenticationProperties { IsPersistent = true, AllowRefresh = true }).ConfigureAwait(false);
        return principal;
    }

    private static async Task<IResult> SignOutAsync(HttpContext context)
    {
        if (UserOf(context) is { } user)
        {
            context.SetAuditTarget(user.ToString());
        }

        // The session store revokes the server-side record; the cookie is cleared, and an anonymous forgery token takes the place of the session's.
        await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        Forgery.Issue(context, new ClaimsPrincipal(new ClaimsIdentity()));
        return Results.NoContent();
    }

    private static async Task<IResult> StartExternalAsync(string provider, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "return")] string? returnUrl, HttpContext context, ExternalLoginService external)
    {
        var started = await external.StartAsync(context, provider, returnUrl, context.RequestAborted).ConfigureAwait(false);
        return started.IsFailure ? started.Error.ToProblem() : Results.Redirect(started.Value.AbsoluteUri);
    }

    /// <summary>
    /// The provider sends the browser back here. A browser is answered with a redirect either way: to where it was going,
    /// signed in, or to the sign-in page with the error's code, which the audit record names as the failure.
    /// </summary>
    private static async Task<IResult> CompleteExternalAsync(string provider, HttpContext context, ExternalLoginService external, IDispatcher dispatcher)
    {
        var completed = await external.CompleteAsync(context, provider, context.RequestAborted).ConfigureAwait(false);
        var signedIn = completed.IsFailure
            ? Result.Failure<SignedInUser>(completed.Error)
            : await dispatcher.SendAsync(new ExternalSignInCommand(completed.Value.Identity, external.Find(provider)?.AllowRegistration ?? false), context.RequestAborted).ConfigureAwait(false);
        if (signedIn.IsFailure)
        {
            context.SetAuditFailure(signedIn.Error.Code);
            return Results.Redirect($"/sign-in?error={Uri.EscapeDataString(signedIn.Error.Code)}");
        }

        // An account with a second factor finishes on the sign-in page, which asks for it and then goes where it was going.
        if (signedIn.Value.SecondFactors.Count > 0)
        {
            MfaEndpoints.HoldForSecondFactor(context, signedIn.Value, AuthenticationMethods.External);
            return Results.Redirect($"/sign-in?step=second-factor&returnTo={Uri.EscapeDataString(completed.Value.ReturnUrl)}");
        }

        await StartSessionAsync(context, signedIn.Value, [AuthenticationMethods.External], context.RequestAborted, userIsTarget: false).ConfigureAwait(false);
        return Results.Redirect(completed.Value.ReturnUrl);
    }

    private static async Task<IResult> RegisterAsync(RegisterRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new RegisterUserCommand(request.Email, request.Password, request.DisplayName, request.InvitationToken), context.RequestAborted).ConfigureAwait(false);

        // A new account and a taken address are answered alike; only real failures (closed, invalid) differ.
        return result.IsFailure ? result.Error.ToProblem() : Results.Accepted();
    }


    private static async Task<IResult> ResetAsync(PasswordResetRequest request, HttpContext context, IDispatcher dispatcher) =>
        Done(await dispatcher.SendAsync(new ResetPasswordCommand(request.Token, request.NewPassword), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ConfirmEmailAsync(ConfirmEmailRequest request, HttpContext context, IDispatcher dispatcher) =>
        Done(await dispatcher.SendAsync(new ConfirmEmailCommand(request.Token), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ResendConfirmationAsync(ResendConfirmationRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new ResendConfirmationCommand(request.Email), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Accepted();
    }

    private static async Task<IResult> BootstrapAsync(BootstrapRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new BootstrapCommand(request.Code, request.Email, request.Password, request.DisplayName), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Created(new Uri("/api/v1/me", UriKind.Relative), null);
    }

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest request, HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? Done(await dispatcher.SendAsync(new ChangePasswordCommand(user, request.CurrentPassword, request.NewPassword), context.RequestAborted).ConfigureAwait(false))
            : Unauthenticated();

    private static IResult Done(Kernel.Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    /// <summary>The answer to an address that must wait: <c>studio.rate_limited</c>, with Retry-After.</summary>
    public static IResult Throttled(HttpContext context, TimeSpan wait)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        context.SetAuditFailure(StudioErrors.RateLimited);
        return (StudioErrors.Create(StudioErrors.RateLimited, $"Too many failed sign-ins from this address; try again in {seconds} second(s).") with
        {
            Details = new Dictionary<string, string> { ["retryAfter"] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        }).ToProblem();
    }

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    private static UserId? UserOf(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(IdentityClaimTypes.UserId), out var user) ? user : null;
}

/// <summary>A change to the person's own name or locale.</summary>
internal sealed record MeChange(string? Name = null, string? Locale = null);
