using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>What each context provider supplied to each step of a run, with its sources (design 02, sections 1 and 4.5; design 07, section 4;
/// CTX-1, CTX-7): the context items. An item is written when the provider has supplied it, before the model is called, so that a step entered
/// again reads it rather than asking the provider again, and a provider asked once per run is read by every later step. Every member takes the
/// tenant first; a run's items go with the run.</summary>
public interface IContextItemStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Records items of a run. Each is keyed by its step and provider key: an item that is recorded keeps the first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run; it must exist.</param>
    /// <param name="items">The items.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the items are durable.</returns>
    /// <exception cref="InvalidOperationException">The tenant has no such run.</exception>
    ValueTask RecordAsync(TenantId tenant, RunId run, IReadOnlyList<NewContextItem> items, CancellationToken ct);

    /// <summary>Reads the items of a run, in order of step and provider key.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The items; none when the tenant has no such run.</returns>
    ValueTask<IReadOnlyList<ContextItemRecord>> ReadAsync(TenantId tenant, RunId run, CancellationToken ct);
}
