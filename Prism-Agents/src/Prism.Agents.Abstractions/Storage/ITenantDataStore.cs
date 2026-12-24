using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>What a tenant's life needs of the stores beyond the other interfaces (design 02, section 10; design 09, section 5; TEN-8, NFR-SEC-2,
/// MEM-6): finding what is past its retention, the runs of a user, erasing a tenant's rows, and the operations that must finish after a restart.
/// Every member takes the tenant first (TEN-3): the framework's background services find the tenants to work on through
/// <see cref="IManagementReader"/>, and then do their work tenant by tenant, in that tenant's own scope (TEN-14).</summary>
/// <remarks>Deleting a run or a session is <see cref="IRunStore.DeleteAsync"/> and <see cref="ISessionStore.DeleteAsync"/>, which take its files
/// with it; deleting a file is <see cref="IFileStore.DeleteAsync"/>.</remarks>
public interface ITenantDataStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>A tenant's root runs that ended before a time and whose whole tree has ended, oldest first: retention deletes each with the runs
    /// it started.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="endedBefore">The time.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The runs.</returns>
    ValueTask<IReadOnlyList<RunId>> ListExpiredRunsAsync(TenantId tenant, DateTimeOffset endedBefore, int limit, CancellationToken ct);

    /// <summary>A tenant's sessions whose expiry has passed (<c>expires_at</c>, written when the session was created from the tenant's retention or the
    /// deployment's); a session that a run is advancing is not among them.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="now">The time now, which a session's expiry is compared with.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The sessions.</returns>
    ValueTask<IReadOnlyList<SessionId>> ListExpiredSessionsAsync(TenantId tenant, DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>A tenant's files whose expiry has passed, and those whose writing began before a time and never finished.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="now">The time now, which a file's expiry is compared with.</param>
    /// <param name="unfinishedBefore">The time an unfinished file began before.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The files.</returns>
    ValueTask<IReadOnlyList<FileId>> ListExpiredFilesAsync(TenantId tenant, DateTimeOffset now, DateTimeOffset unfinishedBefore, int limit, CancellationToken ct);

    /// <summary>A tenant's runs that acted for a user, oldest first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The user.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The runs.</returns>
    ValueTask<IReadOnlyList<RunId>> ListRunsOfUserAsync(TenantId tenant, UserId user, int limit, CancellationToken ct);

    /// <summary>Deletes every row the tenant owns, table by table in its own scope, but its record, its operations and its audit chain: the record
    /// is marked <see cref="TenantStatus.Deleted"/> and keeps no name, settings or quota (design 02, section 10). Safe to run again.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the deletion.</param>
    /// <returns>The number of rows deleted.</returns>
    ValueTask<long> EraseTenantAsync(TenantId tenant, CancellationToken ct);

    /// <summary>Records an operation.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The operation as recorded.</returns>
    ValueTask<OperationRecord> CreateOperationAsync(TenantId tenant, NewOperation operation, CancellationToken ct);

    /// <summary>Reads an operation.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The operation, or null.</returns>
    ValueTask<OperationRecord?> GetOperationAsync(TenantId tenant, OperationId operation, CancellationToken ct);

    /// <summary>A tenant's operations, newest first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The operations.</returns>
    ValueTask<IReadOnlyList<OperationRecord>> ListOperationsAsync(TenantId tenant, CancellationToken ct);

    /// <summary>Changes an operation's state and progress, conditionally on its state, so that of two processes that take up one operation, one
    /// alone moves it.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="expected">The state the writer read.</param>
    /// <param name="update">The change.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>Whether the operation was in the state expected, and changed.</returns>
    ValueTask<bool> UpdateOperationAsync(TenantId tenant, OperationId operation, OperationState expected, OperationUpdate update, CancellationToken ct);
}
