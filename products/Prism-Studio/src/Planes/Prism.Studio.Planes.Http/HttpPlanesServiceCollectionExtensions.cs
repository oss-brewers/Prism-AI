using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Planes.Http;

/// <summary>Registers the planes bound over HTTP (T12.3; L06, section 1), each in place of its in-process binding, chosen by
/// <c>Prism:Studio:Planes:&lt;Plane&gt;:Binding</c>. The host supplies the service tokens (<see cref="IServiceTokenSource"/>).</summary>
public static class HttpPlanesServiceCollectionExtensions
{
    /// <summary>Binds the model plane to Prism Gateway at an address.</summary>
    public static IServiceCollection AddPrismStudioHttpModelPlane(this IServiceCollection services, HttpPlaneOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Common(services);
        services.Replace(ServiceDescriptor.Singleton(sp => new HttpModelPlane(Transport(sp, Components.Gateway, options))));
        services.Replace(ServiceDescriptor.Singleton<IModelPlane>(sp => sp.GetRequiredService<HttpModelPlane>()));
        return services;
    }

    /// <summary>Binds the agent plane to Prism-Agents at an address; its audit records go to <paramref name="outbox"/>, which the runtime host
    /// delivers (L06, section 9).</summary>
    public static IServiceCollection AddPrismStudioHttpAgentPlane(this IServiceCollection services, HttpPlaneOptions options, Func<IServiceProvider, IStudioAuditor?>? outbox = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Common(services);
        services.Replace(ServiceDescriptor.Singleton(sp => new HttpAgentPlane(Transport(sp, Components.Agents, options), outbox?.Invoke(sp))));
        services.Replace(ServiceDescriptor.Singleton<IAgentPlane>(sp => sp.GetRequiredService<HttpAgentPlane>()));
        return services;
    }

    /// <summary>Binds the run plane to Prism AI Workflow at an address.</summary>
    public static IServiceCollection AddPrismStudioHttpRunPlane(this IServiceCollection services, HttpPlaneOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Common(services);
        services.Replace(ServiceDescriptor.Singleton(sp => new HttpRunPlane(Transport(sp, Components.Workflow, options))));
        services.Replace(ServiceDescriptor.Singleton<IRunPlane>(sp => sp.GetRequiredService<HttpRunPlane>()));
        return services;
    }

    /// <summary>Registers the HTTP reader of published artefacts (L09, section 7). The runtime pack takes it with
    /// <c>UseArtefacts(sp =&gt; sp.GetRequiredService&lt;HttpPublishedArtifactReader&gt;())</c>, behind its cache.</summary>
    public static IServiceCollection AddPrismStudioHttpArtefacts(this IServiceCollection services, HttpArtefactReaderOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Common(services);
        services.TryAddSingleton(options);
        services.TryAddSingleton<HttpPublishedArtifactReader>();
        return services;
    }

    /// <summary>Binds a run's identity and its passages to the apps part's runtime routes (L09, section 7; T10.5), each in place of what the host
    /// registered, for a runtime host that is not given access to Studio's schema and reads its artefacts over HTTP. A host that composes the Apps
    /// module has them over Studio's schema already and does not call this.</summary>
    public static IServiceCollection AddPrismStudioHttpRunReaders(this IServiceCollection services, HttpRunReaderOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Common(services);
        services.TryAddSingleton(options);
        services.TryAddSingleton<HttpRunIdentities>();
        services.TryAddSingleton<HttpRunPassages>();
        services.Replace(ServiceDescriptor.Singleton<Planes.IRunIdentities>(sp => sp.GetRequiredService<HttpRunIdentities>()));
        services.Replace(ServiceDescriptor.Singleton<Planes.IRunPassages>(sp => sp.GetRequiredService<HttpRunPassages>()));
        return services;
    }

    private static void Common(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<HttpPlaneHandler>();
    }

    private static PlaneTransport Transport(IServiceProvider services, string component, HttpPlaneOptions options) =>
        new(component, options, services.GetRequiredService<HttpPlaneHandler>(), services.GetRequiredService<IServiceTokenSource>(), services.GetRequiredService<TimeProvider>(),
            services.GetService<ILoggerFactory>()?.CreateLogger<PlaneTransport>() ?? NullLogger<PlaneTransport>.Instance);
}
