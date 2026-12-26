using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway;
using PrismRag.Abstractions.Models;

namespace PrismRag.Infrastructure.Models;

/// <summary>The path to a model of the hosts (C2.1): the platform's model gateway, or Prism Gateway.</summary>
public static class ModelPathRegistration
{
    /// <summary>The setting that chooses the gateway's store: <c>postgresql</c> (the default) or <c>memory</c>, for tests.</summary>
    public const string StoreKey = "Prism:Rag:Models:Store";

    /// <summary>
    /// Reads <c>Prism:Rag:Models</c> and, on the path <c>gateway</c>, adds Prism Gateway with its PostgreSQL stores and
    /// makes <see cref="GatewayModelResolver"/> the knowledge side's <see cref="IModelResolver"/>. A host calls it after
    /// the Models module, whose resolver it replaces.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <returns>The services.</returns>
    /// <exception cref="InvalidOperationException">The path is neither <c>builtin</c> nor <c>gateway</c>.</exception>
    public static IServiceCollection AddPrismRagModelPath(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = Read(configuration);
        services.TryAddSingleton(options);
        if (options.Path != ModelPaths.Gateway)
        {
            return services;
        }

        // What Prism-RAG gives the gateway (C2.2): its secret store, outbound guard, redaction, authorisation and audit.
        var gateway = services.AddPrismGateway(configuration)
            .UseSecretProvider<SecretStoreProvider>()
            .UseEndpointGuard<OutboundEndpointGuard>()
            .UseRedactor<GatewayRedactor>()
            .UseAuthorizer<KnowledgeGatewayAuthorizer>()
            .UseAuditSink<GatewayAuditToSink>();
        if (!string.Equals(configuration[StoreKey], "memory", StringComparison.OrdinalIgnoreCase))
        {
            gateway.AddPostgreSqlStores(configuration);
        }

        services.Replace(ServiceDescriptor.Scoped<IModelResolver, GatewayModelResolver>());
        return services;
    }

    /// <summary>The settings, checked.</summary>
    /// <exception cref="InvalidOperationException">The path is neither <c>builtin</c> nor <c>gateway</c>.</exception>
    public static GatewayModelOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection(GatewayModelOptions.Section).Get<GatewayModelOptions>() ?? new GatewayModelOptions();
        if (string.IsNullOrWhiteSpace(options.Path))
        {
            options = new GatewayModelOptions { Features = options.Features };
        }

        return options.Path is ModelPaths.Builtin or ModelPaths.Gateway
            ? options
            : throw new InvalidOperationException($"{GatewayModelOptions.Section}:Path is '{options.Path}'; it is '{ModelPaths.Builtin}' or '{ModelPaths.Gateway}'.");
    }
}
