using System.Collections.Concurrent;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Knowledge;

/// <summary>The source registries of the runs this process advances (design 07, section 6.6): one per run, for the step it is at, shared by the
/// step's context providers and its concurrent tool calls. A step later than the one held rebuilds the registry from the journal, so a run that
/// moved between processes reads what the other recorded. A run's registry is dropped when the run ends; the number held is bounded.</summary>
internal sealed class SourceRegistries(IContextItemStore store, TimeProvider time) : ISourceRegistries, IRunLifecycleHandler
{
    // The most runs whose registry is held: beyond it the oldest is dropped, and rebuilt from the journal if its run asks again.
    private const int MaxHeld = 4_096;

    private readonly ConcurrentDictionary<(TenantId Tenant, RunId Run), SourceRegistry> _held = new();
    private readonly ConcurrentQueue<(TenantId Tenant, RunId Run)> _order = new();

    /// <inheritdoc />
    public async ValueTask<ISourceRegistry> OpenAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct)
    {
        if (_held.TryGetValue((tenant, run), out var held) && held.StepIndex == stepIndex)
        {
            return held;
        }

        var items = await store.ReadAsync(tenant, run, ct);
        return Hold(SourceRegistry.FromItems(store, tenant, run, stepIndex, items, time));
    }

    /// <summary>The registry of a step whose items the caller has just read: the one held when it is the step's, else one rebuilt from them.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="items">The run's recorded items.</param>
    /// <returns>The registry.</returns>
    public ISourceRegistry Open(TenantId tenant, RunId run, int step, IReadOnlyList<ContextItemRecord> items) =>
        _held.TryGetValue((tenant, run), out var held) && held.StepIndex == step ? held : Hold(SourceRegistry.FromItems(store, tenant, run, step, items, time));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SourceReference>> ReadAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        var items = await store.ReadAsync(tenant, run, ct);
        return items.Any(i => i.Sources is not null) ? SourceRegistry.FromItems(store, tenant, run, int.MaxValue, items, time).Sources : [];
    }

    /// <inheritdoc />
    public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        if (lifecycleEvent.Kind is RunLifecycleKind.Completed or RunLifecycleKind.Failed or RunLifecycleKind.Cancelled)
        {
            _held.TryRemove((lifecycleEvent.Tenant, lifecycleEvent.Run), out _);
        }

        return ValueTask.CompletedTask;
    }

    private SourceRegistry Hold(SourceRegistry registry)
    {
        var key = (registry.Tenant, registry.Run);
        var replaced = _held.AddOrUpdate(key, registry, (_, current) => current.StepIndex > registry.StepIndex ? current : registry);
        if (ReferenceEquals(replaced, registry))
        {
            _order.Enqueue(key);
            while (_held.Count > MaxHeld && _order.TryDequeue(out var oldest))
            {
                _held.TryRemove(oldest, out _);
            }
        }

        return replaced;
    }
}
