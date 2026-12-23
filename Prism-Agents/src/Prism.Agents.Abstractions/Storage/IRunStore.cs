using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>The runs of each tenant (design 02, section 3; STO-1). Every member takes the tenant first; none reads or writes across tenants
/// (TEN-3).</summary>
public interface IRunStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Creates the run, its session when new, and its input, in one transaction that also applies the quota on concurrent runs; or
    /// returns the run that the same identifier, or the same idempotency key and request, created (AGT-14, TEN-6).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>What happened, and the run.</returns>
    ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct);

    /// <summary>Reads a run.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The run, or null when the tenant has no such run.</returns>
    ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct);

    /// <summary>Finds the run that an idempotency key created.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="idempotencyKey">The key.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The run, or null.</returns>
    ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct);

    /// <summary>Lists a tenant's runs, newest first, in stable keyset pages.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct);

    /// <summary>Records the run host's reference to the run.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="hostReference">The reference.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the reference is recorded.</returns>
    ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct);

    /// <summary>Projects the run host's status onto the record. Only forwards.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="projection">The status and its sequence.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>Whether the record changed.</returns>
    ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct);

    /// <summary>Deletes a run, with its journal and its files.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the delete.</param>
    /// <returns>A task that completes when the run is gone.</returns>
    ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct);
}
