using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Endpoints;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;

namespace Prism.Studio.Identity;

/// <summary>
/// The Identity module as a host sees it: users, local sign-in with server-side cookie sessions, password reset,
/// email confirmation and bootstrap (WP-1.7); workspaces, their members and invitations, and the membership lookup
/// that workspace resolution uses (WP-1.8); API keys and embed tokens (WP-1.9); external sign-in, and the deletion of
/// accounts and workspaces (WP-9.1); the administration of users and workspaces, and the registration mode as a runtime
/// setting (WP-9.2); second factors, workspaces that require one, and provisioning over SCIM (WP-10.1); explicit grants
/// on resources and the principals of document access lists (WP-10.2). The API host registers it and maps its endpoints.
/// </summary>
public static class IdentityModule
{
    /// <summary>
    /// Registers the module: its context, handlers, password hasher, email sender, bootstrap code, and cookie
    /// authentication with sessions kept on the server, plus anti-forgery. Settings come from <c>Prism:Rag:Identity</c>.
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
        services.AddRegistrationSetting();
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<IdentityDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(IdentityModule).Assembly);
        services.AddSingleton<Application.IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<IIntegrationEventMapper, IdentityEventMapper>();
        services.AddSingleton<BootstrapCode>();
        services.AddSingleton<IBootstrapCode>(provider => provider.GetRequiredService<BootstrapCode>());
        services.AddHostedService(provider => provider.GetRequiredService<BootstrapCode>());
        services.AddSingleton<SessionStore>();

        // Workspaces (WP-1.8): the cached membership lookup, evicted on save and by notification on every host, and
        // the personal workspace of each new user.
        services.AddSingleton<MembershipLookup>();
        services.AddSingleton<IMembershipLookup>(provider => provider.GetRequiredService<MembershipLookup>());
        services.AddSingleton<IWorkspaceMembership>(provider => provider.GetRequiredService<MembershipLookup>());
        services.AddSingleton<IWorkspaceDirectory, WorkspaceDirectory>();
        services.AddSingleton<MembershipChangeInterceptor>();
        services.AddSingleton<IModuleInterceptor<IdentityDbContext>>(provider => provider.GetRequiredService<MembershipChangeInterceptor>());
        services.AddSingleton<MembershipChangeListener>();
        services.AddHostedService(provider => provider.GetRequiredService<MembershipChangeListener>());
        services.AddIntegrationEventHandler<UserRegistered, PersonalWorkspaceProvisioner, IdentityDbContext>(PersonalWorkspaceProvisioner.Consumer);

        // The hosts' own Data Protection, for the session cookie, anti-forgery, embed tokens, external sign-in and second
        // factors: its key ring is in the database, encrypted with a key-encryption key from outside it, so a restart signs
        // nobody out and every replica reads what another issued (design document 07, section 4).
        services.AddHostDataProtection(configuration, environment, options.DataProtection);

        // Every cookie the host issues takes the __Host- prefix and its rules, unless plain HTTP is allowed (design document 07, section 2).
        var cookies = HostCookies.For(configuration, environment);
        services.AddSingleton(cookies);

        // External sign-in (FR-ID-003), and the deletion of accounts and workspaces (FR-ID-042; design document 02, section 11).
        services.AddHttpClient(ExternalLoginService.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<ExternalLoginService>();
        services.TryAddSingleton<WorkspaceRowEraser>();
        services.AddJobHandler<AccountDeletionJob, AccountDeletionJobHandler>();
        services.AddJobHandler<WorkspaceDeletionJob, WorkspaceDeletionJobHandler>();

        // Second factors and the workspaces that require one (FR-ID-005), with the framework's passkey handler; provisioning
        // over SCIM with directory groups mapped to workspace roles (FR-ID-007).
        services.AddScoped<MfaService>();
        services.AddSingleton<WorkspaceMfaPolicy>();
        services.AddSingleton<IWorkspaceAccessPolicy>(provider => provider.GetRequiredService<WorkspaceMfaPolicy>());
        services.AddModulePasskeys();
        services.AddScoped<GroupRoleReconciler>();
        services.AddScoped<ScimUserService>();
        services.AddScoped<ScimGroupService>();

        // Authorization (WP-1.10): the permission service behind every route that declares a permission.
        services.AddHttpContextAccessor();
        services.AddScoped<IPrincipalStatus, PrincipalStatus>();
        services.AddScoped<IPermissionService, PermissionService>();
        // The knowledge side's caller, authoriser and directory over the platform's identity (C1.1), until the Access module (C3.4).
        services.AddScoped<IdentityKnowledgeBridge>();
        services.TryAddScoped<PrismRag.Abstractions.Hosting.IKnowledgeAuthorizer>(provider => provider.GetRequiredService<IdentityKnowledgeBridge>());
        services.TryAddScoped<PrismRag.Abstractions.Hosting.IPrincipalAccessor>(provider => provider.GetRequiredService<IdentityKnowledgeBridge>());
        services.TryAddScoped<PrismRag.Abstractions.Hosting.IPrincipalDirectory>(provider => provider.GetRequiredService<IdentityKnowledgeBridge>());

        // Fine-grained and document-level permissions (WP-10.2): explicit grants on resources to users and groups, the
        // caller's principals for document access lists, and the directory that maps a source's principals.
        services.AddScoped<IGrantLookup, GrantLookup>();
        services.AddScoped<ResourceGrantService>();
        services.AddScoped<IAccessPrincipals, GroupMembership>();
        services.AddScoped<IPrincipalDirectory, PrincipalDirectory>();
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<IdentityEndpointModule>();

        // API keys and embed tokens (WP-1.9). The default scheme sends each request to the scheme of its credential.
        services.AddScoped<ApiKeyAuthenticator>();
        services.AddSingleton<IEmbedTokenCodec, DataProtectionEmbedTokenCodec>();
        services.AddScoped<IEmbedTokens, EmbedTokens>();
        services.AddAuthentication(authentication =>
            {
                authentication.DefaultScheme = CredentialSchemes.Default;
                authentication.DefaultChallengeScheme = CredentialSchemes.Default;
            })
            .AddCookie(SessionCookie.Scheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(CredentialSchemes.ApiKey, null)
            .AddScheme<AuthenticationSchemeOptions, EmbedTokenAuthenticationHandler>(CredentialSchemes.EmbedToken, null)
            .AddScheme<AuthenticationSchemeOptions, ScimTokenAuthenticationHandler>(CredentialSchemes.ScimToken, null)
            .AddPolicyScheme(CredentialSchemes.Default, "Session, API key, embed token or provisioning token", policy => policy.ForwardDefaultSelector = CredentialSchemes.Select);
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
            cookie.Events.OnRedirectToLogin = context => AuthEndpoints.WriteProblemAsync(context.HttpContext, Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first."), context.HttpContext.RequestAborted);
            cookie.Events.OnRedirectToAccessDenied = context => AuthEndpoints.WriteProblemAsync(context.HttpContext, Error.Forbidden("auth.forbidden", "You may not do this."), context.HttpContext.RequestAborted);
        });
        services.AddAuthorization();
        services.AddAntiforgery(antiforgery =>
        {
            antiforgery.HeaderName = AuthEndpoints.AntiforgeryHeader;
            antiforgery.Cookie.Name = cookies.Name(AuthEndpoints.AntiforgeryCookie);
            antiforgery.Cookie.SameSite = SameSiteMode.Strict;
            antiforgery.Cookie.SecurePolicy = cookies.Prefixed ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            antiforgery.Cookie.Path = "/";
            antiforgery.Cookie.Domain = null;
        });
        return services;
    }

    /// <summary>Maps <c>/api/v1/auth/*</c>, <c>/api/v1/me</c>, <c>/api/v1/workspaces</c>, <c>/api/v1/invitations</c> and <c>/api/v1/api-keys</c>.</summary>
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
        WorkspaceEndpoints.Map(endpoints);
        ApiKeyEndpoints.Map(endpoints);
        UserAdministrationEndpoints.Map(endpoints);
        MfaEndpoints.Map(endpoints);
        ScimEndpoints.Map(endpoints);
        GrantEndpoints.Map(endpoints);
    }
}
