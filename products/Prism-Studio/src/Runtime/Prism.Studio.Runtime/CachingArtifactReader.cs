using System.Collections.Concurrent;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Runtime;

/// <summary>The bounds of the artefact cache: <c>Prism:Studio:Artefacts</c> (L11, section 1).</summary>
public sealed class ArtefactCacheOptions
{
    /// <summary>The most artefact bytes held, 256 MB by default.</summary>
    public long CacheBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>How long a not-found is remembered, so that a version published a moment ago is found.</summary>
    public TimeSpan NotFoundFor { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>A reader of published artefacts that reads each version once in a process's life (L05, section 2; STU-PERF-6). A published
/// artefact never changes, so its entry never expires; a test artefact's leaves at its expiry; a not-found is remembered briefly; a failure is
/// never remembered. Concurrent misses of one key make one read. Entries leave least recently used first past the byte bound.</summary>
public sealed class CachingArtifactReader(IPublishedArtifactReader inner, TimeProvider time, ArtefactCacheOptions? options = null) : IPublishedArtifactReader
{
    private readonly ArtefactCacheOptions _options = options ?? new ArtefactCacheOptions();
    private readonly ConcurrentDictionary<string, Lazy<Task<PublishedArtefact?>>> _flights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _recency = new();
    private readonly Lock _lock = new();
    private long _bytes;

    /// <summary>The bytes held.</summary>
    public long Bytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return GetAsync($"{workspace.Value}\0{reference.Kind}\0{reference.Name}\0{reference.Version}", c => inner.FindAsync(workspace, reference, c), ct);
    }

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct) =>
        GetAsync($"{workspace.Value}\0pinned\0{pinnedName}", c => inner.FindOnlyVersionAsync(workspace, pinnedName, c), ct);

    /// <inheritdoc />
    public ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct) => inner.OpenBlobAsync(workspace, hash, ct);

    private async ValueTask<PublishedArtefact?> GetAsync(string key, Func<CancellationToken, ValueTask<PublishedArtefact?>> read, CancellationToken ct)
    {
        if (TryGet(key, out var cached))
        {
            return cached;
        }

        // One flight for each key. The flight is not cancelled by one caller's token: the others wait for its answer.
        var flight = _flights.GetOrAdd(key, _ => new Lazy<Task<PublishedArtefact?>>(() => read(CancellationToken.None).AsTask(), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            var artefact = await flight.Value.WaitAsync(ct);
            Store(key, artefact);
            return artefact;
        }
        finally
        {
            if (flight.Value.IsCompleted)
            {
                _flights.TryRemove(new KeyValuePair<string, Lazy<Task<PublishedArtefact?>>>(key, flight));
            }
        }
    }

    private bool TryGet(string key, out PublishedArtefact? artefact)
    {
        lock (_lock)
        {
            artefact = null;
            if (!_entries.TryGetValue(key, out var node))
            {
                return false;
            }

            if (node.Value.ExpiresAt is { } expires && time.GetUtcNow() >= expires)
            {
                Remove(node);
                return false;
            }

            _recency.Remove(node);
            _recency.AddFirst(node);
            artefact = node.Value.Artefact;
            return true;
        }
    }

    private void Store(string key, PublishedArtefact? artefact)
    {
        var now = time.GetUtcNow();
        var expires = artefact is null ? now + _options.NotFoundFor : artefact.ExpiresAt;
        var size = artefact?.Content.Length ?? 0;
        if (size > _options.CacheBytes)
        {
            return;
        }

        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                Remove(existing);
            }

            var node = _recency.AddFirst(new Entry(key, artefact, expires, size));
            _entries[key] = node;
            _bytes += size;
            while (_bytes > _options.CacheBytes && _recency.Last is { } last && last != node)
            {
                Remove(last);
            }
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _recency.Remove(node);
        _entries.Remove(node.Value.Key);
        _bytes -= node.Value.Size;
    }

    private sealed record Entry(string Key, PublishedArtefact? Artefact, DateTimeOffset? ExpiresAt, long Size);
}
