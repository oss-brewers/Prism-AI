using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Design.Designs;

/// <summary>Listens on <see cref="DraftEvents.NotificationChannel"/> and hands the other hosts' draft events to this host's streams, so that a
/// draft's saves and locks reach every editor whichever host they are connected to (T5.6's draft events, across hosts). A lost connection is
/// opened again.</summary>
public sealed partial class DraftEventListener(DraftEvents events, ILogger<DraftEventListener> logger, TimeProvider time, StudioDataSource? source = null) : BackgroundService
{
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the listener has taken its channel, for a test to wait on.</summary>
    public Task Listening => _listening.Task;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (source is null)
        {
            _listening.TrySetResult();
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(source, stoppingToken);
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogLost(logger, exception);
                await Task.Delay(TimeSpan.FromSeconds(2), time, stoppingToken);
            }
        }
    }

    private async Task ListenAsync(StudioDataSource data, CancellationToken stoppingToken)
    {
        await using var connection = await data.Inner.OpenConnectionAsync(stoppingToken);
        connection.Notification += (_, notification) => events.Received(notification.Payload);
        await using (var listen = new NpgsqlCommand($"LISTEN {DraftEvents.NotificationChannel}", connection))
        {
            await listen.ExecuteNonQueryAsync(stoppingToken);
        }

        _listening.TrySetResult();
        while (!stoppingToken.IsCancellationRequested)
        {
            await connection.WaitAsync(stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The listener of draft events lost its connection; it opens it again")]
    private static partial void LogLost(ILogger logger, Exception exception);
}
