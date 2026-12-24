using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents;

/// <summary>Registers the PostgreSQL stores: the default backend of every shipped host of the Prism AI suite (design 03, section 2).</summary>
public static class PostgreSqlStoresBuilderExtensions
{
    /// <summary>Replaces the in-memory stores with the PostgreSQL stores, validates <c>Prism:Agents:Stores:PostgreSql</c> at start-up, and checks
    /// every database's schema, server and role before the engine's own start-up check writes to them (<see cref="SchemaGuard"/>). A connection
    /// resolver the host registered, before or after this call, wins over the default one.</summary>
    /// <param name="builder">The builder of Prism-Agents.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddPostgreSqlStores(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<PostgreSqlStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.AddOptions<PostgreSqlStoreOptions>()
            .Configure<IServiceProvider>((o, sp) =>
            {
                if ((configuration ?? sp.GetService<IConfiguration>()) is { } source)
                {
                    o.Bind(source);
                }
            });
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PostgreSqlStoreOptions>, PostgreSqlStoreOptionsValidator>(_ =>
            new PostgreSqlStoreOptionsValidator(hostResolver: HostResolver(services))));
        services.TryAddSingleton<ITenantConnectionResolver>(DefaultResolver);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Diagnostics.IComponentHealthCheck, PostgreSqlHealthCheck>());

        // Each connection the settings let go without TLS is named in the start-up log (design 09, section 11; WP-9.4, R-16).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPlainTextConnectionSource, PostgreSqlPlainText>());
        services.TryAddSingleton(sp =>
        {
            // Content is redacted with the host's redactor and encrypted with its key provider, where it registered them (design 02, section 9),
            // and files are held to Prism:Agents:Files (design 10, section 15).
            var time = sp.GetService<TimeProvider>() ?? TimeProvider.System;
            var agents = sp.GetService<IOptions<PrismAgentsOptions>>()?.Value ?? new PrismAgentsOptions();
            var content = new ContentProtector(sp.GetService<IRedactor>(), sp.GetService<IKeyProvider>(), agents.Redaction.AllowLossyResume, time);
            return new PostgreSqlStores(sp.GetRequiredService<ITenantConnectionResolver>(), sp.GetRequiredService<IOptions<PostgreSqlStoreOptions>>().Value, time,
                content, new FileLimits(agents.Files));
        });
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Runs));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Journal));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Sessions));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Tenants));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Audit));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Files));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().ContextItems));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().AgentVersions));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Management));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Data));
        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<PostgreSqlStores>().Lock));

        // The schema check runs before every other hosted service, the engine's start-up check among them, which creates the default tenant.
        if (!services.Any(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(SchemaGuard)))
        {
            var first = services.Select((d, i) => (d, i)).FirstOrDefault(p => p.d.ServiceType == typeof(IHostedService));
            services.Insert(first.d is null ? services.Count : first.i, ServiceDescriptor.Singleton<IHostedService, SchemaGuard>());
        }

        return builder;
    }

    private static ITenantConnectionResolver DefaultResolver(IServiceProvider services) =>
        new DefaultTenantConnectionResolver(services.GetRequiredService<IOptions<PostgreSqlStoreOptions>>().Value);

    // Whether the resolver in effect is the host's own, which then needs no connection string of these settings.
    private static bool HostResolver(IServiceCollection services) =>
        services.LastOrDefault(d => d.ServiceType == typeof(ITenantConnectionResolver)) is { } resolver
        && !(resolver.ImplementationFactory?.Method.Name == nameof(DefaultResolver) && resolver.ImplementationFactory.Method.DeclaringType == typeof(PostgreSqlStoresBuilderExtensions));
}
