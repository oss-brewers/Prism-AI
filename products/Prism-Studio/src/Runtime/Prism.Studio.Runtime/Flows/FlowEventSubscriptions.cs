using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Runtime.Flows;

/// <summary>Brings the domain events of each active workspace to the flows that wait for them (T7.3's node <c>wait-event</c>; T9.4): every 15
/// seconds the active workspaces are read, and a subscription of all topics through the run plane is kept for each, in one group across the runtime's
/// instances, whose events go through <see cref="IFlowEvents"/>. A run plane that delivers no events leaves the waits to time out.</summary>
public sealed partial class FlowEventSubscriptions(IFlowEvents events, TimeProvider time, ILogger<FlowEventSubscriptions> logger, StudioDataSource? source = null,
    SystemScope? system = null, IRunPlane? runs = null) : BackgroundService
{
    /// <summary>How often the subscriptions are reconciled with the workspaces.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(15);

    /// <summary>The group the runtime's instances share, so that one takes each event where the transport allows it.</summary>
    public const string Group = "prism-studio.flow-waits";

    private readonly Dictionary<WorkspaceId, IAsyncDisposable> _subscriptions = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The workspaces subscribed now.</summary>
    public IReadOnlyCollection<WorkspaceId> Subscribed => [.. _subscriptions.Keys];

    /// <summary>Brings the subscriptions in line with the active workspaces; the number it made.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        if (runs is not IRunEventSubscriptions subscriptions || source is null || system is null)
        {
            return 0;
        }

        var active = new HashSet<WorkspaceId>();
        using (system.Begin("flow-event-subscriptions"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("SELECT id FROM prism_studio.workspaces WHERE state = 'active'");
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                active.Add(new WorkspaceId(reader.GetString(0)));
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            foreach (var (workspace, handle) in _subscriptions.Where(s => !active.Contains(s.Key)).ToList())
            {
                await handle.DisposeAsync();
                _subscriptions.Remove(workspace);
            }

            var made = 0;
            foreach (var workspace in active.Where(w => !_subscriptions.ContainsKey(w)))
            {
                try
                {
                    var subscriber = new Principal(workspace, "system:flow-waits", PrincipalKind.System);
                    _subscriptions[workspace] = await subscriptions.SubscribeEventsAsync(subscriber, "#", Group,
                        async (item, token) => await events.PublishAsync(workspace, item.Topic, item.CorrelationKey, item.Payload, token), ct);
                    made++;
                }
                catch (PlaneException failure)
                {
                    LogUnsubscribed(logger, workspace.Value, failure.Error.Code);
                }
            }

            return made;
        }
        finally
        {
            _gate.Release();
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

            await Task.Delay(Period, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        foreach (var handle in _subscriptions.Values)
        {
            await handle.DisposeAsync();
        }

        _subscriptions.Clear();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The domain events of the workspace {Workspace} are not delivered to its waiting flows ({Code})")]
    private static partial void LogUnsubscribed(ILogger logger, string workspace, string code);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The subscriptions of waiting flows to domain events failed ({Error}); the next round tries again")]
    private static partial void LogFailed(ILogger logger, string error);
}
