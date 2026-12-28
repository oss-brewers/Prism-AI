using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Http;
using Prism.Studio.Planes.InProcess;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Host;

/// <summary>The planes bound over HTTP and the HTTP reader of artefacts in the host's composition (T12.3; L06, section 1; L11, section 2): each plane
/// whose <c>Prism:Studio:Planes:&lt;Plane&gt;:Binding</c> is <c>Http</c> replaces its in-process binding.</summary>
internal static class HttpPlaneComposition
{
    /// <summary>The path at which Prism-Agents' reference host and a runtime host serve its API. Prism Gateway's and Prism AI Workflow's are at the
    /// root of their hosts, as they are on a runtime host, so that one address serves the three planes.</summary>
    public const string AgentsPath = "agents-api";

    public static void Add(IServiceCollection services, StudioHostSettings settings)
    {
        if (settings.Model.Binding == PlaneBinding.Http)
        {
            services.AddPrismStudioHttpModelPlane(Options(settings.Model));
        }

        if (settings.Agent.Binding == PlaneBinding.Http)
        {
            // Prism-Agents has no route that takes audit records (L06, section 9): this host's records go to the outbox, which the runtime host
            // delivers through its in-process agent plane.
            services.AddPrismStudioHttpAgentPlane(Options(settings.Agent, AgentsPath), sp => sp.GetRequiredService<OutboxAuditor>());
            services.Replace(ServiceDescriptor.Singleton<IStudioAuditor>(sp => sp.GetRequiredService<OutboxAuditor>()));

            // Where this host also runs the components, the outbox is delivered through the in-process binding, never back into the outbox.
            if (settings.LoadsComponents)
            {
                services.Replace(ServiceDescriptor.Singleton(sp => new AuditDelivery(sp.GetRequiredService<StudioDataSource>(),
                    ActivatorUtilities.CreateInstance<InProcessAgentPlane>(sp), sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<AuditDelivery>>())));
            }
        }

        if (settings.Run.Binding == PlaneBinding.Http)
        {
            services.AddPrismStudioHttpRunPlane(Options(settings.Run));
        }
    }

    public static void AddArtefactReader(IServiceCollection services, StudioHostSettings settings) =>
        services.AddPrismStudioHttpArtefacts(new HttpArtefactReaderOptions { DesignPart = settings.Artefacts.DesignPart, Subject = settings.Artefacts.Subject });

    internal static HttpPlaneOptions Options(PlaneOptions plane, string? defaultPathBase = null) => new()
    {
        Address = plane.Address,
        PathBase = plane.PathBase ?? defaultPathBase,
        ReadTimeout = plane.ReadTimeout,
        WriteTimeout = plane.WriteTimeout,
        Retries = plane.Retries,
        BreakerFailures = plane.BreakerFailures,
        BreakerOpenFor = plane.BreakerOpenFor,
        MaxConcurrentCalls = plane.MaxConcurrentCalls,
    };
}
