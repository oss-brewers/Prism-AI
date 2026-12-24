using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The context items, in memory (design 02, sections 4.5 and 11): kept with their run, keyed by step and provider key, the first write
/// of a key kept. Content is redacted as it is kept, like every other content of the in-memory stores.</summary>
public sealed class InMemoryContextItemStore : IContextItemStore
{
    private readonly InMemoryStoreState _state;

    internal InMemoryContextItemStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask RecordAsync(TenantId tenant, RunId run, IReadOnlyList<NewContextItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ct.ThrowIfCancellationRequested();
        var stored = items.Select(i => (Item: i, Content: _state.Content.Redact(tenant, i.Content), Sha: InMemoryStoreState.Sha256(i.Content))).ToList();
        lock (_state.Gate)
        {
            var entry = _state.Find(tenant)?.Runs.GetValueOrDefault(run)
                ?? throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");
            foreach (var (item, content, sha) in stored)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(item.ProviderKey);
                entry.ContextItems.TryAdd((item.Step, item.ProviderKey), new ContextItemRecord
                {
                    Tenant = tenant,
                    Run = run,
                    Step = item.Step,
                    ProviderKey = item.ProviderKey,
                    Cadence = item.Cadence,
                    Content = content.Clone(),
                    ContentSha256 = sha,
                    Sources = item.Sources?.Clone(),
                    Tokens = item.Tokens,
                    CreatedAt = item.CreatedAt,
                });
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ContextItemRecord>> ReadAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            IReadOnlyList<ContextItemRecord> items = _state.Find(tenant)?.Runs.GetValueOrDefault(run) is { } entry ? [.. entry.ContextItems.Values] : [];
            return ValueTask.FromResult(items);
        }
    }
}
