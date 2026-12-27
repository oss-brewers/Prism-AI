using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// A source system in memory, and the connector that reads it. A test adds, changes and deletes items the way
/// users of a real source would; every change gets the next number, and that number is the checkpoint, so a
/// sync resumes exactly after the last change it has seen.
/// </summary>
public sealed class FakeConnectorSource : IDataSourceConnector
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Item> _items = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private long _changes;

    /// <summary>Creates an empty source.</summary>
    public FakeConnectorSource(TimeProvider? timeProvider = null) => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>How many items one batch of a sync carries.</summary>
    public int BatchSize { get; set; } = 2;

    /// <summary>When set, the next sync fails with this before it yields anything, once.</summary>
    public Exception? FailNextSync { get; set; }

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = "fake",
        DisplayName = "Fake source (testing)",
        AuthMethods = [ConnectorAuthMethod.None, ConnectorAuthMethod.ApiKey],
        Capabilities = ConnectorCapabilities.IncrementalCursor | ConnectorCapabilities.DeletionDetection,
    };

    /// <summary>Adds an item, or changes it when it exists.</summary>
    public FakeConnectorSource Put(string externalId, string name, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);
        lock (_gate)
        {
            _items[externalId] = new Item(externalId, name, Encoding.UTF8.GetBytes(content), ++_changes, _timeProvider.GetUtcNow(), Deleted: false);
        }

        return this;
    }

    /// <summary>Deletes an item. The next sync reports it as deleted, and a listing no longer holds it.</summary>
    public FakeConnectorSource Delete(string externalId)
    {
        lock (_gate)
        {
            if (_items.TryGetValue(externalId, out var item))
            {
                _items[externalId] = item with { Change = ++_changes, ModifiedAt = _timeProvider.GetUtcNow(), Deleted = true };
            }
        }

        return this;
    }

    /// <inheritdoc />
    public Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Task.FromResult(ValidationOutcome.Valid);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (FailNextSync is { } failure)
        {
            FailNextSync = null;
            throw failure;
        }

        var after = request.Checkpoint is null ? 0 : long.Parse(request.Checkpoint, CultureInfo.InvariantCulture);
        Item[] changed;
        lock (_gate)
        {
            changed = [.. _items.Values.Where(item => item.Change > after).OrderBy(item => item.Change)];
        }

        foreach (var batch in changed.Chunk(Math.Max(1, BatchSize)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new SourceBatch([.. batch.Select(ToSourceItem)], batch[^1].Change.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Item[] live;
        lock (_gate)
        {
            live = [.. _items.Values.Where(item => !item.Deleted).OrderBy(item => item.ExternalId, StringComparer.Ordinal)];
        }

        foreach (var item in live)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return Reference(item);
        }
    }

    /// <inheritdoc />
    public Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            return _items.TryGetValue(item.ExternalId, out var found) && !found.Deleted
                ? Task.FromResult<Stream>(new MemoryStream(found.Content, writable: false))
                : throw new PermanentPortException($"The source holds no item '{item.ExternalId}'.");
        }
    }

    private static SourceItemRef Reference(Item item) => new(item.ExternalId, item.Change.ToString(CultureInfo.InvariantCulture), item.ModifiedAt);

    private static SourceItem ToSourceItem(Item item) => new(Reference(item), item.Name)
    {
        MediaType = "text/plain",
        Length = item.Content.Length,
        IsDeleted = item.Deleted,
        Url = new Uri($"https://source.example/items/{Uri.EscapeDataString(item.ExternalId)}"),
    };

    private sealed record Item(string ExternalId, string Name, byte[] Content, long Change, DateTimeOffset ModifiedAt, bool Deleted);
}
