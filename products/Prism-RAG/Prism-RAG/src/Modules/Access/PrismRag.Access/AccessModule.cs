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
using PrismRag.Access.Endpoints;
using PrismRag.Access.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Access;

/// <summary>
/// The Access module (design 08; L09; work package C3.4): who the caller is, from a token of a configured issuer or an API
/// key; what they may do, by the role their credential carries in its tenant and the grants on each resource; API keys and
/// grants with their routes; and the hosts' Data Protection key ring.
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
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IWorkspaceDataEraser, AccessDataEraser>());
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

    /// <summary>Refuses a credential that names no tenant or user, or a suspended tenant: after authentication, before the tenant scope.</summary>
    public static IApplicationBuilder UseAccessPrincipal(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<PrincipalMiddleware>();
    }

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
