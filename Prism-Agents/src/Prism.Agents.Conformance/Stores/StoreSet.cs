using Prism.Agents.Storage;

namespace Prism.Agents.Conformance.Stores;

/// <summary>A coherent set of stores of one adapter, over one state: the step journal sees the run store's runs, and the run store writes the
/// session store's sessions (design 02, section 6).</summary>
/// <param name="Runs">The run store.</param>
/// <param name="Journal">The step journal.</param>
/// <param name="Sessions">The session store.</param>
/// <param name="Tenants">The tenant store.</param>
/// <param name="Audit">The audit store.</param>
/// <param name="Files">The file store.</param>
public sealed record StoreSet(IRunStore Runs, IStepJournal Journal, ISessionStore Sessions, ITenantStore Tenants, IAuditStore Audit, IFileStore Files)
{
    /// <summary>The context item store, over the same state (WP-5.3); the suite of context items fails a set without one.</summary>
    public IContextItemStore? ContextItems { get; init; }

    /// <summary>What a tenant's life needs, over the same state (WP-3.10); the suite of a tenant's data fails a set without one.</summary>
    public ITenantDataStore? Data { get; init; }
}
