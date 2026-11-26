using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Identity.Application;
using PrismRag.Identity.Contracts;
using PrismRag.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Endpoints;

/// <summary>
/// <c>/api/v1/auth/*</c> and <c>/api/v1/me</c>. Each endpoint sends one command or query and maps its result. Every
/// request to them must arrive over HTTPS outside development, and every state-changing one must carry the
/// anti-forgery token, sign-in included, so that another site cannot sign a visitor in or out.
/// </summary>
internal static class AuthEndpoints
{
    /// <summary>The header a state-changing request carries the anti-forgery token in.</summary>
    public const string AntiforgeryHeader = "X-CSRF-TOKEN";

    /// <summary>The claim that says the user administers the platform.</summary>
    public const string PlatformAdminClaim = "prismrag:platform_admin";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/v1/auth").WithTags("Authentication").Protected()
            .AllowAnonymousBecause("Signing in and out, registering, recovering an account and bootstrap happen without a session.");
        auth.MapGet("/antiforgery", Antiforgery).WithName("GetAntiforgeryToken");
        auth.MapPost("/sign-in", SignInAsync).WithName("SignIn");
        auth.MapPost("/sign-out", (Delegate)SignOutAsync).WithName("SignOut");
        auth.MapPost("/register", RegisterAsync).WithName("Register");
        auth.MapPost("/password/reset-request", RequestResetAsync).WithName("RequestPasswordReset");
        auth.MapPost("/password/reset", ResetAsync).WithName("ResetPassword");
        auth.MapPost("/email/confirm", ConfirmEmailAsync).WithName("ConfirmEmail");
        auth.MapPost("/bootstrap", BootstrapAsync).WithName("Bootstrap");

        var me = endpoints.MapGroup("/api/v1/me").WithTags("Profile").Protected()
            .RequireSignedIn("The signed-in user's own profile and password.");
        me.MapGet("/", GetProfileAsync).WithName("GetProfile");
        me.MapPatch("/", UpdateProfileAsync).WithName("UpdateProfile");
        me.MapPost("/password", ChangePasswordAsync).WithName("ChangePassword");
    }

    /// <summary>Requires HTTPS outside development and the anti-forgery token on every state-changing request of the group.</summary>
    public static RouteGroupBuilder Protected(this RouteGroupBuilder group) =>
        group.AddEndpointFilter(RequireHttpsAsync).AddEndpointFilter(RequireAntiforgeryAsync);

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

        var user = result.Value;
        List<Claim> claims = [new(PrismRagClaimTypes.UserId, user.Id.ToString()), new(PrismRagClaimTypes.Credential, CredentialKinds.Session), new(ClaimTypes.Name, user.DisplayName), new(ClaimTypes.Email, user.Email)];
        if (user.IsPlatformAdmin)
        {
            claims.Add(new Claim(PlatformAdminClaim, "true"));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SessionCookie.Scheme, ClaimTypes.Name, ClaimTypes.Role));
        await context.SignInAsync(SessionCookie.Scheme, principal, new AuthenticationProperties { IsPersistent = true, AllowRefresh = true }).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> SignOutAsync(HttpContext context)
    {
        // The session store revokes the server-side record; the cookie is cleared.
        await context.SignOutAsync(SessionCookie.Scheme).ConfigureAwait(false);
        return Results.NoContent();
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

    private static IResult Done(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    private static UserId? UserOf(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var user) ? user : null;

    // Credentials never travel over plain HTTP outside development (FR-ID-002).
    private static async ValueTask<object?> RequireHttpsAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (!context.Request.IsHttps && !context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            return Error.Validation(IdentityErrorCodes.HttpsRequired, "Use HTTPS: credentials are not accepted over plain HTTP.").ToProblem();
        }

        return await next(invocation).ConfigureAwait(false);
    }

    private static async ValueTask<object?> RequireAntiforgeryAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        // Cross-site request forgery rides on cookies; a request with a key or a token in its header carries no cookie to ride on.
        var credential = context.User.FindFirstValue(PrismRagClaimTypes.Credential);
        if (credential is not (CredentialKinds.ApiKey or CredentialKinds.EmbedToken) && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context).ConfigureAwait(false);
            }
            catch (AntiforgeryValidationException)
            {
                return Error.Validation(IdentityErrorCodes.AntiforgeryFailed, $"Send the anti-forgery token from GET /api/v1/auth/antiforgery in the {AntiforgeryHeader} header.").ToProblem();
            }
        }

        return await next(invocation).ConfigureAwait(false);
    }
}
