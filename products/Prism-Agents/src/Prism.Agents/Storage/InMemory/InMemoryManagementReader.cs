namespace Prism.Agents.Storage.InMemory;

/// <summary>The reader across tenants, in memory (design 02, sections 3 and 11; TEN-14): it takes the <see cref="ManagementScope"/> that only
/// the authorisation service issues, and reads every tenant's runs and records, newest first, in keyset pages. Internal, so that no other public
/// type accepts a scope (WP-0.4's rule): it is reached through <see cref="IManagementReader"/>.</summary>
internal sealed class InMemoryManagementReader : IManagementReader
{
    private readonly InMemoryStoreState _state;

    internal InMemoryManagementReader(InMemoryStoreState state) => _state = state;

    public ValueTask<Page<RunRecord>> ListRunsAsync(ManagementScope scope, ManagementRunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        List<RunRecord> all;
        lock (_state.Gate)
        {
            all = [.. _state.All.SelectMany(p => p.Value.Runs.Values).Select(e => e.Record)
                .Where(r => (query.Tenant is not { } t || r.Tenant == t) && (query.Status is not { } s || r.Status == s) && (query.Agent is not { } a || r.AgentName == a)
                    && (!query.InFlight || !r.IsTerminal)
                    && (query.HostReferencePrefix is not { } prefix || r.HostReference?.StartsWith(prefix, StringComparison.Ordinal) == true))];
        }

        return ValueTask.FromResult(PageOf(all, query.Limit, query.Cursor, r => $"{r.CreatedAt.UtcTicks:D20}|{r.Tenant.Value}|{r.Id.Value}"));
    }

    public ValueTask<Page<TenantRecord>> ListTenantsAsync(ManagementScope scope, TenantQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        List<TenantRecord> all;
        lock (_state.Gate)
        {
            all = [.. _state.All.Where(p => p.Value.Record is not null).Select(p => p.Value.Record!).Where(r => query.Status is not { } s || r.Status == s)];
        }

        return ValueTask.FromResult(PageOf(all, query.Limit, query.Cursor, r => $"{r.CreatedAt.UtcTicks:D20}|{r.Id.Value}"));
    }

    // Newest first by a key that sorts as the order does; the cursor is the last key of the page.
    private static Page<T> PageOf<T>(List<T> items, int limit, string? cursor, Func<T, string> key)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var ordered = items.OrderByDescending(key, StringComparer.Ordinal).Where(i => cursor is null || string.CompareOrdinal(key(i), cursor) < 0).Take(limit + 1).ToList();
        if (ordered.Count <= limit)
        {
            return new Page<T>(ordered, null);
        }

        ordered.RemoveAt(limit);
        return new Page<T>(ordered, key(ordered[^1]));
    }
}
