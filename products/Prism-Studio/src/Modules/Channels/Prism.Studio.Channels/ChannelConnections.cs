using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;

namespace Prism.Studio.Channels;

/// <summary>
/// The connections of the platforms that need one (moved from Prism-RAG's channel runtime; the role <c>channels</c>; L07, section 10): each look
/// reconciles the enabled channels with the connections this instance holds. A channel is connected under a lease, so that one instance holds it;
/// a connection that drops, or cannot be made, is made again after a backoff that grows; a disabled or deleted channel's connection is closed. The
/// channel's runtime says where it stands.
/// </summary>
public sealed partial class ChannelConnections(ChannelStore store, ChannelCatalog catalog, ChannelSecrets secrets, ILeaseStore leases, IInbox inbox, IJobQueue jobs,
    ChannelOptions options, TimeProvider time, ILogger<ChannelConnections> logger) : BackgroundService
{
    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<Guid, IAsyncDisposable> _held = new();
    private readonly ConcurrentDictionary<Guid, (int Failures, DateTimeOffset Next)> _backoff = new();

    /// <summary>The channels whose connection this instance holds now.</summary>
    public IReadOnlyCollection<Guid> Connected => [.. _held.Keys];

    /// <summary>The name of a connection's lease.</summary>
    public static string LeaseOf(Guid channel) => $"channels.connection:{channel:N}";

    /// <summary>One look: connects what should be connected and closes what should not.</summary>
    public async Task ReconcileAsync(CancellationToken ct)
    {
        var wanted = (await store.EnabledAsync(ct)).Where(c => catalog.Find(c.Platform)?.Descriptor.Transport == ChannelTransport.LongLived).ToList();
        foreach (var id in _held.Keys.Where(id => wanted.All(c => c.Id != id)).ToList())
        {
            await CloseAsync(id);
        }

        foreach (var (id, workspace, _) in wanted)
        {
            if (_held.TryGetValue(id, out var held))
            {
                if (held is IChannelConnection { Completion.IsCompleted: true } ended)
                {
                    await CloseAsync(id);
                    await FailedAsync(id, workspace, ended.Completion.Exception?.GetBaseException().Message ?? "The connection ended.", ct);
                }
                else if (!await leases.TryAcquireAsync(LeaseOf(id), _holder, options.ConnectionLease, ct))
                {
                    await CloseAsync(id);
                }

                continue;
            }

            if (_backoff.TryGetValue(id, out var waiting) && waiting.Next > time.GetUtcNow())
            {
                continue;
            }

            await ConnectAsync(id, workspace, ct);
        }
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        foreach (var id in _held.Keys.ToList())
        {
            await CloseAsync(id);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            try
            {
                await Task.Delay(options.PollInterval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConnectAsync(Guid id, WorkspaceId workspace, CancellationToken ct)
    {
        if (!await leases.TryAcquireAsync(LeaseOf(id), _holder, options.ConnectionLease, ct))
        {
            // Another instance holds the connection.
            return;
        }

        try
        {
            var channel = await store.GetAsync(workspace, id, ct) ?? throw new InvalidOperationException("The channel was deleted.");
            var platform = catalog.Find(channel.Platform)!;
            var connection = await platform.ConnectAsync(await secrets.ConfigAsync(channel, ct), new ChannelInbox(inbox, jobs, channel, time), ct);
            _held[id] = connection;
            _backoff.TryRemove(id, out _);
            await store.RecordAsync(workspace, id, new ChannelRuntime("connected", time.GetUtcNow()) { ConnectedAt = time.GetUtcNow() }, ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            await leases.ReleaseAsync(LeaseOf(id), _holder, CancellationToken.None);
            await FailedAsync(id, workspace, failure.Message, ct);
        }
    }

    // A failed or dropped connection waits a backoff that doubles with each failure in a row.
    private async Task FailedAsync(Guid id, WorkspaceId workspace, string reason, CancellationToken ct)
    {
        var failures = (_backoff.TryGetValue(id, out var known) ? known.Failures : 0) + 1;
        var wait = options.ConnectionBackoff * Math.Pow(2, Math.Min(failures - 1, 16));
        var next = time.GetUtcNow() + (wait < options.MaximumConnectionBackoff ? wait : options.MaximumConnectionBackoff);
        _backoff[id] = (failures, next);
        LogConnectionFailed(logger, id, reason);
        await store.RecordAsync(workspace, id, new ChannelRuntime("reconnecting", time.GetUtcNow()) { LastError = reason, NextAttemptAt = next }, ct);
    }

    private async Task CloseAsync(Guid id)
    {
        if (_held.TryRemove(id, out var held))
        {
            try
            {
                await held.DisposeAsync();
            }
            finally
            {
                await leases.ReleaseAsync(LeaseOf(id), _holder, CancellationToken.None);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A look at the channels' connections failed ({Error}); the next one tries again.")]
    private static partial void LogFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The connection of channel {Channel} failed or dropped: {Reason}")]
    private static partial void LogConnectionFailed(ILogger logger, Guid channel, string reason);
}
