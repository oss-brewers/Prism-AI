using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Studio.Artefacts;
using Prism.Studio.Extensions;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Runtime;

/// <summary>What the runtime pack is composed of (L05, section 1).</summary>
public sealed class StudioRuntimeBuilder
{
    internal StudioRuntimeBuilder(IServiceCollection services) => Services = services;

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    internal bool HasReader { get; private set; }

    /// <summary>Reads published artefacts from Studio's schema, on the host's data source, through the cache.</summary>
    public StudioRuntimeBuilder UsePostgreSqlArtefacts(Action<ArtefactCacheOptions>? configure = null)
    {
        var options = new ArtefactCacheOptions();
        configure?.Invoke(options);
        Services.TryAddSingleton<StudioDataSource>();
        Services.TryAddSingleton<PostgreSqlArtifactReader>();
        return UseArtefacts(sp => sp.GetRequiredService<PostgreSqlArtifactReader>(), options);
    }

    /// <summary>Reads published artefacts from a reader of the host's, through the cache: for a test, or a reader of an extension.</summary>
    public StudioRuntimeBuilder UseArtefacts(Func<IServiceProvider, IPublishedArtifactReader> reader, ArtefactCacheOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        Services.RemoveAll<IPublishedArtifactReader>();
        Services.AddSingleton<IPublishedArtifactReader>(sp => new CachingArtifactReader(reader(sp), sp.GetRequiredService<TimeProvider>(), options));
        HasReader = true;
        return this;
    }

    /// <summary>Adds what an extension package brings: tool sources, guardrails, templates.</summary>
    public StudioRuntimeBuilder AddPlugin(IStudioPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        plugin.Register(new StudioPluginBuilder(Services));
        return this;
    }
}

/// <summary>The registration of the runtime pack.</summary>
public static class StudioRuntimeServiceCollectionExtensions
{
    /// <summary>Registers the runtime pack: the agent source and its builders, over the reader the configuration chooses. A host without a reader
    /// fails at start, naming what is missing (L05, section 1).</summary>
    public static IServiceCollection AddPrismStudioRuntime(this IServiceCollection services, Action<StudioRuntimeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new StudioRuntimeBuilder(services);
        configure(builder);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new BuiltDefinitionCache(sp.GetRequiredService<TimeProvider>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentPlanBuilder, AgentPlanBuilderV1>());
        services.TryAddSingleton<AgentPlanBuilders>();
        services.TryAddSingleton<StudioAgentSource>();
        services.AddSingleton<IAgentDefinitionSource>(sp => sp.GetRequiredService<StudioAgentSource>());
        services.AddSingleton(new StudioRuntimeComposition(builder.HasReader));
        services.AddHostedService<StudioRuntimeValidation>();
        return services;
    }
}

/// <summary>What the composition chose, for the start-up validation.</summary>
internal sealed record StudioRuntimeComposition(bool HasReader);

/// <summary>Fails the host at start when the runtime pack is incomplete, with the name of what is missing (L05, section 1).</summary>
internal sealed class StudioRuntimeValidation(StudioRuntimeComposition composition, IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        if (!composition.HasReader || services.GetService<IPublishedArtifactReader>() is null)
        {
            missing.Add("no reader of published artefacts: call UsePostgreSqlArtefacts or UseArtefacts in AddPrismStudioRuntime");
        }

        return missing.Count == 0 ? Task.CompletedTask : throw new InvalidOperationException("The Studio runtime is incomplete: " + string.Join("; ", missing) + ".");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
