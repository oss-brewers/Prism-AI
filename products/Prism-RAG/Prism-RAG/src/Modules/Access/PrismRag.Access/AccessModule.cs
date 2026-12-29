using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Access.Application;
using PrismRag.Access.Contracts;
using PrismRag.Access.Endpoints;
using PrismRag.Access.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access;

/// <summary>
/// The Access module (design 08; L09; work packages C3.4 and C6.2): who the caller is, from a token of one of the configured
/// issuers or an API key, as a principal with a subject, a kind, groups and permissions; what they may do, by the
/// permissions their credential carries in its tenant and the grants on each resource; the caller's own principal, API keys
/// and grants with their routes; and the hosts' Data Protection key ring.
/// </summary>
public static class AccessModule
{
    /// <summary>Registers the module: its store, the authoriser, the caller, the directory, the schemes and the routes.</summary>
    public static IServiceCollection AddAccessModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var options = new AccessOptions();
        configuration.GetSection(AccessOptions.Section).Bind(options);
        if (options.Issuers.Count == 0 && !options.AllowApiKeys)
        {
            throw new InvalidOperationException($"No way to authenticate a caller: configure {AccessOptions.Section}:Issuers, or allow API keys.");
        }

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<AccessDbContext>();

        // The hosts' Data Protection, for passage handles: its key ring is in the database, encrypted with a key from
        // outside it, so every replica reads what another sealed (design 08, section 4).
        services.AddHostDataProtection(configuration, environment, options.DataProtection, $"{AccessOptions.Section}:DataProtection:");

        // The authoriser, the caller and the directory of the knowledge side (L09, sections 1, 3 and 4).
        services.AddHttpContextAccessor();
        services.AddScoped<IGrantLookup, GrantLookup>();
        services.AddScoped<ResourceGrantService>();
        services.AddScoped<ApiKeyService>();
        services.AddTenantRowEraser("access", "grants", "api_keys");
        services.AddScoped<GrantsAuthorizer>();
        services.AddScoped<IKnowledgeAuthorizer>(provider => provider.GetRequiredService<GrantsAuthorizer>());
        services.AddScoped<HttpPrincipalAccessor>();
        services.AddScoped<IPrincipalAccessor>(provider => provider.GetRequiredService<HttpPrincipalAccessor>());
        services.AddScoped<IAccessPrincipals>(provider => provider.GetRequiredService<HttpPrincipalAccessor>());
        services.TryAddSingleton<IPrincipalDirectory, IdentityDirectory>();
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<AccessEndpointModule>();

        // An API key or a token of a configured issuer; the default scheme sends each request to the scheme of its credential.
        services.AddScoped<ApiKeyAuthenticator>();
        services.TryAddSingleton<ApiKeyPrincipalCache>();
        services.AddHostedService<ApiKeyRevocationRelay>();
        services.TryAddSingleton<KnownTenants>();
        services.AddSingleton<PrincipalMiddleware>();
        var issuers = options.Issuers.ToList();
        services.AddAuthentication(authentication =>
            {
                authentication.DefaultScheme = AccessSchemes.Default;
                authentication.DefaultChallengeScheme = AccessSchemes.Default;
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AccessSchemes.ApiKey, null)
            .AddIssuers(options)
            .AddPolicyScheme(AccessSchemes.Default, "API key or access token", policy => policy.ForwardDefaultSelector = context => AccessSchemes.Select(context, issuers));
        services.AddAuthorization();
        return services;
    }

    /// <summary>
    /// Refuses a credential that names no tenant or subject, an unknown tenant where only known ones are admitted, or a
    /// suspended tenant, and opens the caller's knowledge scope: after authentication, before the tenant scope.
    /// </summary>
    public static IApplicationBuilder UseAccessPrincipal(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<PrincipalMiddleware>();
    }

    /// <summary>
    /// Makes the first API key of a tenant against the database (<c>prism-rag admin bootstrap</c>; L09, section 2): a key
    /// that administers the tenant, with which every other key and grant is made over the API. A tenant that has a usable
    /// key already is refused.
    /// </summary>
    /// <param name="connectionString">The database, with a role that may write <c>api_keys</c> (the migrator's).</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="name">The key's name.</param>
    /// <param name="clock">Where the time comes from.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public static Task<Result<BootstrappedKey>> CreateFirstKeyAsync(string connectionString, TenantId tenant, string name, TimeProvider clock, CancellationToken cancellationToken) =>
        ApiKeyBootstrap.CreateAsync(connectionString, tenant, name, clock, cancellationToken);

    /// <summary>The subject the first key is made by, and acts with.</summary>
    public const string BootstrapSubject = ApiKeyBootstrap.Subject;

    /// <summary>Maps the module's routes, for a host that maps modules one by one.</summary>
    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        AccessEndpoints.Map(endpoints);
        return endpoints;
    }
}

/// <summary>The module's routes.</summary>
internal sealed class AccessEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => AccessEndpoints.Map(endpoints);
}
