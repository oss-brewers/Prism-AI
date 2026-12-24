using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage.InMemory;

/// <summary>What a tenant's life needs of the stores, in memory (design 02, sections 10 and 11; WP-3.10): the same contract as the durable
/// store, over the state the other in-memory stores share.</summary>
public sealed class InMemoryTenantDataStore : ITenantDataStore
{
    private readonly InMemoryStoreState _state;

    internal InMemoryTenantDataStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunId>> ListExpiredRunsAsync(TenantId tenant, DateTimeOffset endedBefore, int limit, CancellationToken ct)
    {
        Limit(limit);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is not { } data)
            {
                return ValueTask.FromResult<IReadOnlyList<RunId>>([]);
            }

            var records = data.Runs.Values.Select(e => e.Record).ToList();
            var liveRoots = records.Where(r => !r.IsTerminal).Select(r => r.RootRun).ToHashSet();
            return ValueTask.FromResult<IReadOnlyList<RunId>>([.. records
                .Where(r => r.Id == r.RootRun && r.IsTerminal && r.FinishedAt is { } finished && finished < endedBefore && !liveRoots.Contains(r.RootRun))
                .OrderBy(r => r.FinishedAt).ThenBy(r => r.Id.Value, StringComparer.Ordinal).Take(limit).Select(r => r.Id)]);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SessionId>> ListExpiredSessionsAsync(TenantId tenant, DateTimeOffset now, int limit, CancellationToken ct)
    {
        Limit(limit);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is not { } data)
            {
                return ValueTask.FromResult<IReadOnlyList<SessionId>>([]);
            }

            var busy = data.Runs.Values.Where(e => !e.Record.IsTerminal).Select(e => e.Record.Session).ToHashSet();
            return ValueTask.FromResult<IReadOnlyList<SessionId>>([.. data.Sessions.Values.Select(e => e.Record)
                .Where(s => !busy.Contains(s.Id) && s.ExpiresAt is { } expires && expires <= now)
                .OrderBy(s => s.ExpiresAt).ThenBy(s => s.Id.Value, StringComparer.Ordinal).Take(limit).Select(s => s.Id)]);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<FileId>> ListExpiredFilesAsync(TenantId tenant, DateTimeOffset now, DateTimeOffset unfinishedBefore, int limit, CancellationToken ct)
    {
        Limit(limit);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            // A file in memory is stored once its writing has finished, so only an expiry can make one expired.
            return ValueTask.FromResult<IReadOnlyList<FileId>>(_state.Find(tenant) is { } data
                ? [.. data.Files.Values.Select(f => f.Record).Where(f => f.ExpiresAt is { } expires && expires <= now)
                    .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id.Value, StringComparer.Ordinal).Take(limit).Select(f => f.Id)]
                : []);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunId>> ListRunsOfUserAsync(TenantId tenant, UserId user, int limit, CancellationToken ct)
    {
        Limit(limit);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<RunId>>(_state.Find(tenant) is { } data
                ? [.. data.Runs.Values.Select(e => e.Record).Where(r => r.User == user).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id.Value, StringComparer.Ordinal)
                    .Take(limit).Select(r => r.Id)]
                : []);
        }
    }

    /// <inheritdoc />
    public ValueTask<long> EraseTenantAsync(TenantId tenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is not { } data)
            {
                return ValueTask.FromResult(0L);
            }

            long removed = data.Runs.Count + data.Sessions.Count + data.Settings.Count + data.Quotas.Count + data.Files.Count;
            data.Runs.Clear();
            data.IdempotencyKeys.Clear();
            data.Sessions.Clear();
            data.Settings.Clear();
            data.Quotas.Clear();
            data.Files.Clear();
            if (data.Record is { } record)
            {
                data.Record = record with { Status = TenantStatus.Deleted, DisplayName = null, SettingsVersion = 0 };
            }

            return ValueTask.FromResult(removed);
        }
    }

    /// <inheritdoc />
    public ValueTask<OperationRecord> CreateOperationAsync(TenantId tenant, NewOperation operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.For(tenant);
            if (data.Operations.TryGetValue(operation.Id, out var existing))
            {
                return ValueTask.FromResult(existing);
            }

            var record = new OperationRecord
            {
                Tenant = tenant,
                Id = operation.Id,
                Kind = operation.Kind,
                State = operation.State,
                Target = operation.Target,
                Progress = new Dictionary<string, string>(operation.Progress ?? new Dictionary<string, string>(), StringComparer.Ordinal),
                RequestedBy = operation.RequestedBy,
                RequestedAt = operation.RequestedAt,
                NotBefore = operation.NotBefore,
                Deadline = operation.Deadline,
                CompletedAt = operation.State is OperationState.Completed or OperationState.Withdrawn ? operation.RequestedAt : null,
            };
            data.Operations[operation.Id] = record;
            return ValueTask.FromResult(record);
        }
    }

    /// <inheritdoc />
    public ValueTask<OperationRecord?> GetOperationAsync(TenantId tenant, OperationId operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(_state.Find(tenant)?.Operations.GetValueOrDefault(operation));
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<OperationRecord>> ListOperationsAsync(TenantId tenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<OperationRecord>>(_state.Find(tenant) is { } data
                ? [.. data.Operations.Values.OrderByDescending(o => o.RequestedAt).ThenByDescending(o => o.Id.Value, StringComparer.Ordinal)]
                : []);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> UpdateOperationAsync(TenantId tenant, OperationId operation, OperationState expected, OperationUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.Find(tenant) is not { } data || !data.Operations.TryGetValue(operation, out var record) || record.State != expected)
            {
                return ValueTask.FromResult(false);
            }

            data.Operations[operation] = record with
            {
                State = update.State,
                Progress = update.Progress is { } progress ? new Dictionary<string, string>(progress, StringComparer.Ordinal) : record.Progress,
                CompletedAt = update.CompletedAt ?? record.CompletedAt,
                Error = update.Error,
            };
            return ValueTask.FromResult(true);
        }
    }

    private static void Limit(int limit) => ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
}
