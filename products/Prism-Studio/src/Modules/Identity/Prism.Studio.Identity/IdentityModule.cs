using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Endpoints;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Infrastructure.Persistence;
using Prism.Studio.Stores.PostgreSql;
namespace Prism.Studio.Identity;


/// <summary>
/// The Identity module as a host sees it (T4.1; L08, section 1): users, local sign-in with server-side cookie sessions, password reset,
/// email confirmation and the bootstrap of the first operator; external sign-in; second factors and passkeys; provisioning over SCIM.
/// Received from Prism-RAG's Identity module; its workspaces and members are the Workspaces module's (T4.2) and its grants T4.3's.
/// </summary>
public static class IdentityModule
{
    /// <summary>
    /// Registers the module: its context, handlers, password hasher, email sender, bootstrap code, and cookie authentication with sessions
    /// kept on the server, plus the forgery token. Settings come from <c>Prism:Studio:Identity</c>.
    /// </summary>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var options = new IdentityModuleOptions();
        configuration.GetSection(IdentityModuleOptions.Section).Bind(options);
        services.AddSingleton(options);
        services.AddSingleton<RegistrationPolicy>();
        services.TryAddSingleton<Contracts.IRegistrationInvitations, NoInvitations>();
        services.TryAddSingleton<Contracts.IUserWorkspaces, NoUserWorkspaces>();
        services.TryAddSingleton<Contracts.IAccountWorkspaces, NoAccountWorkspaces>();
        services.AddScoped<Contracts.IUserDirectory, UserDirectory>();
        services.AddSingleton<Contracts.IInvitationMail, InvitationMail>();
        services.AddScoped<Contracts.IInboxMail, InboxMail>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<IdentityDbContext>();
        services.AddPrismStudioDispatching();
        services.AddRequestHandlersFrom(typeof(IdentityModule).Assembly);
        services.AddSingleton<Application.IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<BootstrapCode>();
        services.AddSingleton<IBootstrapCode>(provider => provider.GetRequiredService<BootstrapCode>());
        services.AddHostedService(provider => provider.GetRequiredService<BootstrapCode>());
        services.AddSingleton<SessionStore>();
        services.AddSingleton(sp => new SignInThrottle(sp.GetRequiredService<IdentityModuleOptions>(), sp.GetService<TimeProvider>() ?? TimeProvider.System, sp.GetService<StudioDataSource>()));

        // A user's secrets (an authenticator app's) are kept encrypted by the host's Data Protection key ring, which Studio's stores keep in
        // PostgreSQL (T4.7); the session cookie, the forgery token, external sign-in and passkeys use the same key ring.
        services.AddSingleton<ISecretStore, ProtectedSecretStore>();

        // Every cookie the host issues takes the __Host- prefix and its rules, unless plain HTTP is allowed (L08, section 1.1).
        var cookies = HostCookies.For(configuration, environment);
        services.AddSingleton(cookies);

        // External sign-in over OpenID Connect (L08, section 1.1).
        services.AddHttpClient(ExternalLoginService.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<ExternalLoginService>();

        // Second factors, with the framework's passkey handler; provisioning over SCIM.
        services.AddScoped<MfaService>();
        services.AddModulePasskeys();
        services.AddScoped<ScimUserService>();
        services.AddScoped<ScimGroupService>();
        services.AddScoped<AccountAdministration>();

        // The end of an account's deletion: its row erased once the person is erased in their workspaces (T11.6).
        services.TryAddSingleton<Contracts.IDeletedAccounts, AccountErasure>();
        services.AddHttpContextAccessor();
        services.AddEndpointModule<IdentityEndpointModule>();

        // The schemes of L08, section 1, that are the module's: the session, and the provisioning token on the SCIM paths.
        services.AddAuthentication(authentication =>
            {
                authentication.DefaultScheme = CredentialSchemes.Default;
                authentication.DefaultChallengeScheme = CredentialSchemes.Default;
            })
            .AddCookie(SessionCookie.Scheme)
            .AddScheme<AuthenticationSchemeOptions, ScimTokenAuthenticationHandler>(CredentialSchemes.ScimToken, null)
            .AddPolicyScheme(CredentialSchemes.Default, "Session or provisioning token", policy => policy.ForwardDefaultSelector = CredentialSchemes.Select);
        services.AddOptions<CookieAuthenticationOptions>(SessionCookie.Scheme).Configure<SessionStore>((cookie, store) =>
        {
            cookie.SessionStore = store;
            cookie.Cookie.Name = cookies.Name(SessionCookie.Name);
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Cookie.SecurePolicy = cookies.Prefixed ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            cookie.Cookie.Path = "/";
            cookie.Cookie.Domain = null;
            cookie.SlidingExpiration = true;
            cookie.ExpireTimeSpan = options.SessionSlidingExpiration;

            // An API answers with a status and a problem, never a redirect to a sign-in page.
            cookie.Events.OnRedirectToLogin = context => AuthEndpoints.WriteProblemAsync(context.HttpContext, StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first."), context.HttpContext.RequestAborted);
            cookie.Events.OnRedirectToAccessDenied = context => AuthEndpoints.WriteProblemAsync(context.HttpContext, StudioErrors.Create(StudioErrors.AuthForbidden, "You may not do this."), context.HttpContext.RequestAborted);
        });
        services.AddAuthorization();

        // The forgery token (L08, section 1.1): the framework's cookie token, HttpOnly, with the request token in a readable cookie the web
        // client sends back in X-CSRF-Token (double submit).
        services.AddAntiforgery(antiforgery =>
        {
            antiforgery.HeaderName = RequestProtection.AntiforgeryHeader;
            antiforgery.Cookie.Name = cookies.Name(AuthEndpoints.AntiforgeryCookie);
            antiforgery.Cookie.SameSite = SameSiteMode.Strict;
            antiforgery.Cookie.SecurePolicy = cookies.Prefixed ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            antiforgery.Cookie.Path = "/";
            antiforgery.Cookie.Domain = null;
        });
        return services;
    }

    /// <summary>Maps <c>/api/v1/auth/*</c>, <c>/api/v1/me</c>, <c>/api/v1/me/mfa</c>, <c>/scim/v2/*</c> and the operator's <c>/api/v1/admin/users</c>,
    /// <c>/admin/groups</c> and <c>/admin/scim</c>.</summary>
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        new IdentityEndpointModule().MapEndpoints(endpoints);
        return endpoints;
    }
}

/// <summary>The module's routes, which the API host maps with every other module's.</summary>
internal sealed class IdentityEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        AuthEndpoints.Map(endpoints);
        MfaEndpoints.Map(endpoints);
        ScimEndpoints.Map(endpoints);
        AccountAdministrationEndpoints.Map(endpoints);
    }
}

/// <summary>No invitations, until the Workspaces module keeps them (T4.2).</summary>
internal sealed class NoInvitations : Contracts.IRegistrationInvitations
{
    public ValueTask<bool> IsInvitedAsync(string email, string token, CancellationToken cancellationToken) => ValueTask.FromResult(false);
}
