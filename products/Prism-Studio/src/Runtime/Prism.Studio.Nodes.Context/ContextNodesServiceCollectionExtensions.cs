using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Planes;
using Prism.Studio.Runtime;

namespace Prism.Studio.Nodes.Context;

/// <summary>The registration of the context nodes (L05, section 1; T10.5): <c>AddContextNodes</c> in <c>AddPrismStudioRuntime</c>, or
/// <see cref="AddStudioContextNodes"/>, which a host finds by name where the deployment has Prism-RAG.</summary>
public static class ContextNodesServiceCollectionExtensions
{
    /// <summary>Adds the context nodes to the runtime pack.</summary>
    public static StudioRuntimeBuilder AddContextNodes(this StudioRuntimeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddStudioContextNodes();
        return builder;
    }

    /// <summary>Adds the context nodes: the agent builder's contributor for <c>context[]</c>, over the context plane the host registers. A host that
    /// has no context plane fails at start, naming it.</summary>
    public static IServiceCollection AddStudioContextNodes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRunPassages, Stores.PostgreSql.InMemoryRunPassages>();
        services.TryAddSingleton(sp => new KnowledgeRuntime(sp.GetRequiredService<IContextPlane>(), sp.GetRequiredService<IRunPassages>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<KnowledgeRuntime>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<KnowledgeRuntime>.Instance,
            sp.GetService<IRunIdentities>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentPlanContributor, ContextPlanContributor>());
        services.AddHostedService<ContextNodesValidation>();
        return services;
    }
}

/// <summary>Fails the host at start when the context nodes are added without a context plane to read through (L05, section 1).</summary>
internal sealed class ContextNodesValidation(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        services.GetService<IContextPlane>() is { IsAvailable: true }
            ? Task.CompletedTask
            : throw new InvalidOperationException("The Studio runtime is incomplete: the context nodes are added and there is no context plane; enable Prism:Studio:Planes:Context, or leave out AddContextNodes.");

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
