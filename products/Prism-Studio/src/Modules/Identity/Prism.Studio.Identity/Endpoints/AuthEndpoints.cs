using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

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
    public const string AntiforgeryCookie = "prismrag_antiforgery";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/v1/auth").WithTags("Authentication").Protected().ActsOutsideWorkspaces()
            .AllowAnonymousBecause("Signing in and out, registering, recovering an account and bootstrap happen without a session.");
        auth.MapGet("/antiforgery", Antiforgery).WithName("GetAntiforgeryToken").Produces<AntiforgeryResponse>();
        auth.MapPost("/sign-in", SignInAsync).WithName("SignIn").Produces(StatusCodes.Status204NoContent).Audited("auth.sign_in", "user");
        auth.MapPost("/sign-out", (Delegate)SignOutAsync).WithName("SignOut").Produces(StatusCodes.Status204NoContent).Audited("auth.sign_out", "user");
        auth.MapPost("/register", RegisterAsync).WithName("Register").Produces(StatusCodes.Status202Accepted);
        auth.MapPost("/password/reset-request", RequestResetAsync).WithName("RequestPasswordReset").Produces(StatusCodes.Status202Accepted);
        auth.MapPost("/password/reset", ResetAsync).WithName("ResetPassword").Produces(StatusCodes.Status204NoContent).Audited("auth.password_reset");
        auth.MapPost("/email/confirm", ConfirmEmailAsync).WithName("ConfirmEmail").Produces(StatusCodes.Status204NoContent);
        auth.MapPost("/email/resend", ResendConfirmationAsync).WithName("ResendEmailConfirmation").Produces(StatusCodes.Status202Accepted);

        // External sign-in (FR-ID-003): the providers offered, the start that sends the browser to one, and the callback it returns to.
        auth.MapGet("/external", (ExternalLoginService external) => Results.Ok(external.Providers()))
            .WithName("ListExternalProviders").Produces<IReadOnlyList<ExternalProviderResponse>>();
        auth.MapGet("/external/{provider}/start", StartExternalAsync).WithName("StartExternalSignIn").Produces(StatusCodes.Status302Found);
        auth.MapGet("/external/{provider}/callback", CompleteExternalAsync).WithName("CompleteExternalSignIn").Produces(StatusCodes.Status302Found)
            .Audited("auth.external_sign_in", "provider", "provider");
        auth.MapPost("/bootstrap", BootstrapAsync).WithName("Bootstrap").Produces(StatusCodes.Status201Created).Audited("auth.bootstrap");

        var me = endpoints.MapGroup("/api/v1/me").WithTags("Profile").Protected().ActsOutsideWorkspaces()
            .RequireSignedIn("The signed-in user's own profile and password.");
        me.MapGet("/", GetProfileAsync).WithName("GetProfile").Produces<ProfileResponse>();
        me.MapPatch("/", UpdateProfileAsync).WithName("UpdateProfile").Produces<ProfileResponse>();
        me.MapPost("/password", ChangePasswordAsync).WithName("ChangePassword").Produces(StatusCodes.Status204NoContent).Audited("auth.password_change");
        me.MapDelete("/", DeleteAccountAsync).WithName("DeleteAccount").Produces(StatusCodes.Status202Accepted).Audited("account.delete", "user");
    }

    /// <summary>Writes the problem document of an error as the response; nothing is written to a request the client abandoned.</summary>
    public static async Task WriteProblemAsync(HttpContext context, Error error, CancellationToken cancellationToken)
    {
        var problem = ProblemMapping.ToProblemDetails(error);
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        if (!cancellationToken.IsCancellationRequested && context.RequestServices.GetService<IProblemDetailsService>() is { } problems)
        {
            await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
        }
    }

    private static IResult Antiforgery(HttpContext context, IAntiforgery antiforgery) =>
        Results.Ok(new AntiforgeryResponse(antiforgery.GetAndStoreTokens(context).RequestToken!, AntiforgeryHeader));

    private static async Task<IResult> SignInAsync(SignInRequest request, HttpContext context, IDispatcher dispatcher, IdentityModuleOptions options)
    {
        var result = await dispatcher.SendAsync(new SignInCommand(request.Email, request.Password), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        // An account with a second factor waits for it (FR-ID-005): no session yet, and the browser is told so.
        if (result.Value.SecondFactors.Count > 0)
        {
            context.SetAuditTarget(result.Value.Id.ToString());
            MfaEndpoints.HoldForSecondFactor(context, result.Value, AuthenticationMethods.Password);
            return MfaErrors.SecondFactorRequired.ToProblem();
        }

        await StartSessionAsync(context, result.Value, [AuthenticationMethods.Password], context.RequestAborted).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>
    /// Opens the session of a user who signed in, with how they proved who they are, and names them as the actor of the
    /// call's audit record, and as its target for a local sign-in; a sign-in through a provider keeps the provider as its target.
    /// </summary>
    public static Task StartSessionAsync(HttpContext context, SignedInUser user, IReadOnlyList<string> methods, CancellationToken cancellationToken, bool userIsTarget = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<Claim> claims = [new(PrismRagClaimTypes.UserId, user.Id.ToString()), new(PrismRagClaimTypes.Credential, CredentialKinds.Session), new(ClaimTypes.Name, user.DisplayName), new(ClaimTypes.Email, user.Email)];
        if (user.IsPlatformAdmin)
        {
            claims.Add(new Claim(PrismRagClaimTypes.PlatformAdmin, "true"));
        }

        claims.AddRange(methods.Distinct(StringComparer.Ordinal).Select(method => new Claim(PrismRagClaimTypes.AuthenticationMethod, method)));
        context.SetAuditActor(user.Id);
        if (userIsTarget)
        {
            context.SetAuditTarget(user.Id.ToString());
        }

        return SignInPrincipalAsync(context, claims, cancellationToken);
    }

    /// <summary>Opens a session with the claims given.</summary>
    public static Task SignInPrincipalAsync(HttpContext context, IEnumerable<Claim> claims, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SessionCookie.Scheme, ClaimTypes.Name, ClaimTypes.Role));
        return context.SignInAsync(SessionCookie.Scheme, principal, new AuthenticationProperties { IsPersistent = true, AllowRefresh = true });
    }

    private static async Task<IResult> SignOutAsync(HttpContext context)
    {
        if (UserOf(context) is { } user)
        {
            context.SetAuditTarget(user.ToString());
        }

        // The session store revokes the server-side record; the cookie is cleared.
        await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> StartExternalAsync(string provider, string? returnUrl, HttpContext context, ExternalLoginService external)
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

    private static async Task<IResult> RequestResetAsync(PasswordResetRequestRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new RequestPasswordResetCommand(request.Email), context.RequestAborted).ConfigureAwait(false);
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

    private static async Task<IResult> GetProfileAsync(HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? (await dispatcher.QueryAsync(new GetProfileQuery(user), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Unauthenticated();

    private static async Task<IResult> UpdateProfileAsync(UpdateProfileRequest request, HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? (await dispatcher.SendAsync(new UpdateProfileCommand(user, request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Unauthenticated();

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest request, HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? Done(await dispatcher.SendAsync(new ChangePasswordCommand(user, request.CurrentPassword, request.NewPassword), context.RequestAborted).ConfigureAwait(false))
            : Unauthenticated();

    /// <summary>Deletes the caller's account (FR-ID-042): the session ends at once, and the deletion job removes the personal data.</summary>
    private static async Task<IResult> DeleteAccountAsync([FromBody] DeleteAccountRequest request, HttpContext context, IDispatcher dispatcher)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        context.SetAuditTarget(user.ToString());
        var result = await dispatcher.SendAsync(new DeleteAccountCommand(user, request.Email, request.Password), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        return Results.Accepted();
    }

    private static IResult Done(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    private static UserId? UserOf(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var user) ? user : null;
}
