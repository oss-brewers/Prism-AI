using Prism.Agents;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using AgentsRunId = Prism.Agents.RunId;
using AgentsTenantId = Prism.Agents.Tenancy.TenantId;

namespace Prism.Studio.Host;

/// <summary>On a runtime host that serves Prism-Agents' API to the other parts (T12.3), a run started over HTTP takes Studio's run identifier, which
/// the HTTP agent plane sends in the metadata <c>prism.studio.run</c>, as the in-process plane passes it (T12.4, the decision on the item of T12.3).
/// Studio's <c>run_links</c> are keyed by its own identifier on either binding, so the apps part follows, decides and resumes a run over HTTP by the
/// identifier it recorded. A request that names its run already, or that carries no valid identifier there, is left as it is.</summary>
internal sealed class StudioRunIdRunner(IAgentRunner inner) : IAgentRunner
{
    /// <summary>The metadata that carries Studio's run identifier.</summary>
    public const string RunMetadata = "prism.studio.run";

    /// <summary>The request with Studio's run identifier as the run's, where it carries one and names none.</summary>
    public static RunRequest WithStudioRun(RunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Run is null && request.Metadata.TryGetValue(RunMetadata, out var text) && AgentsRunId.TryParse(text, out var run)
            ? request with { Run = run }
            : request;
    }

    /// <summary>Wraps the registered runner of Prism-Agents.</summary>
    public static void Decorate(IServiceCollection services)
    {
        var registered = services.LastOrDefault(d => d.ServiceType == typeof(IAgentRunner))
            ?? throw new InvalidOperationException("Prism-Agents' runner is not registered: compose Prism-Agents before its API.");
        services.Remove(registered);
        services.Add(ServiceDescriptor.Describe(typeof(IAgentRunner), sp => new StudioRunIdRunner(Resolve(sp, registered)), registered.Lifetime));
    }

    private static IAgentRunner Resolve(IServiceProvider sp, ServiceDescriptor registered) => registered switch
    {
        { ImplementationInstance: IAgentRunner instance } => instance,
        { ImplementationFactory: { } factory } => (IAgentRunner)factory(sp),
        { ImplementationType: { } type } => (IAgentRunner)ActivatorUtilities.CreateInstance(sp, type),
        _ => throw new InvalidOperationException("Prism-Agents' runner is registered in a form this host cannot wrap."),
    };

    /// <inheritdoc />
    public ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct) => inner.StartAsync(WithStudioRun(request), ct);

    /// <inheritdoc />
    public ValueTask<RunResult> RunAsync(RunRequest request, CancellationToken ct) => inner.RunAsync(WithStudioRun(request), ct);

    /// <inheritdoc />
    public IAsyncEnumerable<RunEvent> RunStreamingAsync(RunRequest request, CancellationToken ct) => inner.RunStreamingAsync(WithStudioRun(request), ct);

    /// <inheritdoc />
    public ValueTask<RunHandle> AttachAsync(AgentsTenantId tenant, AgentsRunId run, CancellationToken ct) => inner.AttachAsync(tenant, run, ct);
}
