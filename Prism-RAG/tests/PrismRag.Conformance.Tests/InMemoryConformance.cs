using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Testing.Plugins;

namespace PrismRag.Conformance.Tests;

public sealed class InMemoryBlobStoreFixture : BlobStoreFixture
{
    public override IBlobStore Store { get; } = new InMemoryBlobStore();

    // Large enough to cross many blocks, small enough for every build agent: the store keeps it in memory.
    public override long LargeObjectBytes => 64L * 1024 * 1024;

    public override bool HoldsContentInMemory => true;
}

public sealed class InMemoryBlobStoreConformance(InMemoryBlobStoreFixture fixture)
    : BlobStoreConformanceTests<InMemoryBlobStoreFixture>(fixture), IClassFixture<InMemoryBlobStoreFixture>;

public sealed class InMemoryJobQueueFixture : JobQueueFixture
{
    private readonly FakeTimeProvider _time = new();

    public InMemoryJobQueueFixture() => Queue = new InMemoryJobQueue(_time);

    public override IJobQueue Queue { get; }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _time.Advance(duration);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryJobQueueConformance(InMemoryJobQueueFixture fixture)
    : JobQueueConformanceTests<InMemoryJobQueueFixture>(fixture), IClassFixture<InMemoryJobQueueFixture>;

public sealed class InMemoryLeaseProviderFixture : LeaseProviderFixture
{
    private readonly FakeTimeProvider _time = new();

    public InMemoryLeaseProviderFixture() => Leases = new InMemoryLeaseProvider(_time);

    public override ILeaseProvider Leases { get; }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _time.Advance(duration);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryLeaseProviderConformance(InMemoryLeaseProviderFixture fixture)
    : LeaseProviderConformanceTests<InMemoryLeaseProviderFixture>(fixture), IClassFixture<InMemoryLeaseProviderFixture>;

public sealed class InMemoryEventBusFixture : EventBusFixture
{
    public override IEventBus Bus { get; } = new InMemoryEventBus();
}

public sealed class InMemoryEventBusConformance(InMemoryEventBusFixture fixture)
    : EventBusConformanceTests<InMemoryEventBusFixture>(fixture), IClassFixture<InMemoryEventBusFixture>;

public sealed class InMemorySecretStoreFixture : SecretStoreFixture
{
    private readonly InMemorySecretStore _store = new();

    public override ISecretStore Secrets => _store;

    public override Task<IReadOnlyList<byte[]>?> ReadStoredPayloadsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<byte[]>?>(_store.StoredPayloads);

    public override ValueTask DisposeAsync()
    {
        _store.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class InMemorySecretStoreConformance(InMemorySecretStoreFixture fixture)
    : SecretStoreConformanceTests<InMemorySecretStoreFixture>(fixture), IClassFixture<InMemorySecretStoreFixture>;
