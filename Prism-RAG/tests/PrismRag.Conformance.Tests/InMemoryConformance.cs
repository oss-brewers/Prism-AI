using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Connectors;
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

public sealed class FakeConnectorFixture : ConnectorFixture
{
    private readonly FakeSourceProtocol _source = new() { BatchSize = 2 };

    public FakeConnectorFixture() => Connector = new FakeConnector(_source);

    public override IDataSourceConnector Connector { get; }

    public override ConnectorConfig Config { get; } = new(JsonDocument.Parse("""{"folder":"/"}""").RootElement.Clone());

    public override ConnectorCredential? RenewableCredential =>
        new(ConnectorAuthMethod.OAuth, new SecretRef("""{"access_token":"old"}""")) { ExpiresAt = _source.Clock.GetUtcNow() };

    public override Task AddAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        _source.Add(externalId, content);
        return Task.CompletedTask;
    }

    public override Task ChangeAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        _source.Change(externalId, content);
        return Task.CompletedTask;
    }

    public override Task DeleteAsync(string externalId, CancellationToken cancellationToken)
    {
        _source.Delete(externalId);
        return Task.CompletedTask;
    }

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        _source.ThrottleNext = TimeSpan.FromSeconds(30);
        return Task.FromResult(true);
    }
}

public sealed class ConnectorKitSelfTests(FakeConnectorFixture fixture)
    : ConnectorConformanceTests<FakeConnectorFixture>(fixture), IClassFixture<FakeConnectorFixture>;

public sealed class FakeChatChannelFixture : ChannelFixture
{
    private readonly FakePlatform _platform = new();

    public FakeChatChannelFixture() => Channel = new FakeChatChannel(_platform);

    public override IChatChannel Channel { get; }

    public override ChannelConfig Config => new("fake-channel", JsonDocument.Parse("{}").RootElement.Clone()) { Credential = new SecretRef(_platform.Secret) };

    public override IReadOnlyList<(string Conversation, string Text)> Received => _platform.Received;

    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => _platform.Request(conversation, text, addressed);

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => _platform.Request(conversation, text, addressed: true, secret: "not the platform's");

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        _platform.ThrottleNext = TimeSpan.FromSeconds(3);
        return Task.FromResult(true);
    }
}

public sealed class LiveChatChannelFixture : ChannelFixture
{
    private readonly FakePlatform _platform = new();

    public LiveChatChannelFixture() => Channel = new FakeChatChannel(_platform, transport: ChannelTransport.LongLived);

    public override IChatChannel Channel { get; }

    public override ChannelConfig Config => new("live-channel", JsonDocument.Parse("{}").RootElement.Clone()) { Credential = new SecretRef(_platform.Secret) };

    public override IReadOnlyList<(string Conversation, string Text)> Received => _platform.Received;

    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => null;

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => null;

    public override Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) => _platform.PushAsync(conversation, text, cancellationToken);
}

public sealed class ChannelKitSelfTests(FakeChatChannelFixture fixture)
    : ChatChannelConformanceTests<FakeChatChannelFixture>(fixture), IClassFixture<FakeChatChannelFixture>;

public sealed class LiveChannelKitSelfTests(LiveChatChannelFixture fixture)
    : ChatChannelConformanceTests<LiveChatChannelFixture>(fixture), IClassFixture<LiveChatChannelFixture>;
