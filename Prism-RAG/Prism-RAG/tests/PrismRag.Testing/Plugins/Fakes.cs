using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Sandbox;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// A code sandbox that runs nothing. A test scripts the results; without a script the code is echoed to
/// standard output with exit code 0, so a flow that only needs "some result" works unscripted.
/// </summary>
public sealed class FakeSandbox : ICodeSandbox
{
    private readonly Queue<SandboxResult> _results = new();

    /// <summary>The requests the sandbox received, in order.</summary>
    public IList<SandboxRequest> Requests { get; } = [];

    /// <summary>What the next health check reports.</summary>
    public HealthReport Health { get; set; } = HealthReport.Healthy;

    /// <inheritdoc />
    public SandboxDescriptor Descriptor { get; } = new()
    {
        Id = "fake",
        DisplayName = "Fake sandbox (testing)",
        Languages = ["python", "javascript"],
        Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput,
    };

    /// <summary>Scripts the result of the next execution.</summary>
    public FakeSandbox Reply(SandboxResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _results.Enqueue(result);
        return this;
    }

    /// <summary>Scripts a successful execution with the given output.</summary>
    public FakeSandbox Reply(string standardOutput, string? result = null) => Reply(new SandboxResult(0, standardOutput, string.Empty) { Result = result });

    /// <inheritdoc />
    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Descriptor.Languages.Contains(request.Language))
        {
            throw new CapabilityNotSupportedException(Descriptor.Id, $"language '{request.Language}'");
        }

        Requests.Add(request);
        return Task.FromResult(_results.TryDequeue(out var scripted) ? scripted : new SandboxResult(0, request.Code, string.Empty) { Files = request.Files });
    }

    /// <inheritdoc />
    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(Health);
}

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

/// <summary>
/// A messaging service in memory, and the channel that talks to it. A test lets a "user" post a message,
/// which arrives at the inbox as it would from a real service, and reads what the assistant sent back. The
/// webhook is signed with an HMAC of the body, as real services sign theirs.
/// </summary>
public sealed class FakeChannelPlatform : IChatChannel
{
    /// <summary>The header that carries the signature of a webhook call.</summary>
    public const string SignatureHeader = "X-Fake-Signature";

    private readonly byte[] _signingKey = RandomNumberGenerator.GetBytes(32);
    private readonly Lock _gate = new();
    private readonly List<OutboundMessage> _sent = [];
    private IChannelInbox? _connected;
    private int _messages;

    /// <summary>What the assistant sent, in order.</summary>
    public IReadOnlyList<OutboundMessage> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>When set, the next send fails with this, once. For tests of retry on a rate limit.</summary>
    public Exception? FailNextSend { get; set; }

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = "fake",
        DisplayName = "Fake messenger (testing)",
        Transport = ChannelTransport.Webhook,
        MaximumMessageLength = 200,
        SupportsMarkdown = true,
    };

    /// <summary>A webhook call as the service would make it for a message of a user, with a valid signature.</summary>
    public InboundHttpRequest WebhookFor(string conversation, string sender, string text)
    {
        var body = Encoding.UTF8.GetBytes($"{conversation}\n{sender}\n{text}");
        return new InboundHttpRequest("POST", "/", body)
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [SignatureHeader] = Sign(body) },
        };
    }

    /// <summary>Delivers a message of a user over the open connection, as a long-lived transport would.</summary>
    /// <exception cref="InvalidOperationException">The channel is not connected.</exception>
    public Task PostAsync(string conversation, string sender, string text, CancellationToken cancellationToken)
    {
        var inbox = _connected ?? throw new InvalidOperationException("The channel is not connected. Call ConnectAsync first.");
        return inbox.DeliverAsync(NewMessage(conversation, sender, text), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Task.FromResult(ValidationOutcome.Valid);
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        _connected = inbox;
        return Task.FromResult<IAsyncDisposable>(new Connection(() => _connected = null));
    }

    /// <inheritdoc />
    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);

        var expected = Encoding.ASCII.GetBytes(Sign(request.Body.Span));
        var given = Encoding.ASCII.GetBytes(request.Headers.GetValueOrDefault(SignatureHeader) ?? string.Empty);
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
        {
            return WebhookReply.Unauthorized;
        }

        var parts = Encoding.UTF8.GetString(request.Body.Span).Split('\n', 3);
        if (parts.Length != 3)
        {
            return new WebhookReply(400, "A message is three lines: conversation, sender, text.", "text/plain");
        }

        await inbox.DeliverAsync(NewMessage(parts[0], parts[1], parts[2]), cancellationToken).ConfigureAwait(false);
        return WebhookReply.Accepted;
    }

    /// <inheritdoc />
    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (FailNextSend is { } failure)
        {
            FailNextSend = null;
            throw failure;
        }

        if (message.Text.Length > Descriptor.MaximumMessageLength)
        {
            throw new PermanentPortException($"The service accepts at most {Descriptor.MaximumMessageLength} characters in one message; this one has {message.Text.Length}.");
        }

        lock (_gate)
        {
            _sent.Add(message);
        }

        return Task.CompletedTask;
    }

    private string Sign(ReadOnlySpan<byte> body) => Convert.ToHexStringLower(HMACSHA256.HashData(_signingKey, body));

    private InboundMessage NewMessage(string conversation, string sender, string text) => new()
    {
        MessageId = string.Create(CultureInfo.InvariantCulture, $"fake-{Interlocked.Increment(ref _messages)}"),
        ConversationKey = conversation,
        SenderId = sender,
        Text = text,
        ReceivedAt = TimeProvider.System.GetUtcNow(),
    };

    private sealed class Connection(Action close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            close();
            return ValueTask.CompletedTask;
        }
    }
}
