using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>
/// Hands the progress of runs to the progress streams open in this process (FR-ING-010): each stream listens to one
/// dataset of one workspace and receives every change of its runs as it is told of it.
/// </summary>
internal sealed class IngestionProgressHub
{
    private readonly ConcurrentDictionary<Guid, Listener> _listeners = new();

    /// <summary>Listens to a dataset's runs until the returned listener is disposed.</summary>
    public Listener Listen(TenantId workspace, DatasetId dataset)
    {
        var listener = new Listener(this, workspace, dataset);
        _listeners[listener.Id] = listener;
        return listener;
    }

    /// <summary>Gives a change to the streams of its dataset.</summary>
    public void Deliver(IngestionProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        foreach (var listener in _listeners.Values.Where(listener => listener.Workspace == progress.TenantId && listener.Dataset == progress.Run.DatasetId))
        {
            listener.Writer.TryWrite(progress.Run);
        }
    }

    /// <summary>One open stream.</summary>
    internal sealed class Listener(IngestionProgressHub hub, TenantId workspace, DatasetId dataset) : IDisposable
    {
        private readonly Channel<IngestionRunDto> _channel = Channel.CreateBounded<IngestionRunDto>(new BoundedChannelOptions(1_000) { FullMode = BoundedChannelFullMode.DropOldest });

        public Guid Id { get; } = Guid.CreateVersion7();

        public TenantId Workspace { get; } = workspace;

        public DatasetId Dataset { get; } = dataset;

        public ChannelReader<IngestionRunDto> Reader => _channel.Reader;

        internal ChannelWriter<IngestionRunDto> Writer => _channel.Writer;

        public void Dispose()
        {
            hub._listeners.TryRemove(Id, out _);
            _channel.Writer.TryComplete();
        }
    }
}

/// <summary>Takes the progress events of every host off the bus, under a subscription of this process's own, for the hub.</summary>
// The bus is found when the relay starts, after the plugins have been checked, so that a host without one is told which setting it lacks.
internal sealed partial class IngestionProgressRelay(IServiceProvider services, IngestionProgressHub hub, ILogger<IngestionProgressRelay> logger) : IHostedService
{
    private IAsyncDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = services.GetRequiredService<IEventBus>().Subscribe($"ingestion.progress.{Environment.MachineName}.{Environment.ProcessId}.{Guid.CreateVersion7():N}", (integrationEvent, _) =>
        {
            if (integrationEvent.Type == IngestionProgress.EventType)
            {
                try
                {
                    if (JsonSerializer.Deserialize<IngestionProgress>(integrationEvent.Payload, JsonSerializerOptions.Web) is { } progress)
                    {
                        hub.Deliver(progress);
                    }
                }
                catch (JsonException exception)
                {
                    LogUnreadable(logger, exception);
                }
            }

            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscription is not null)
        {
            await _subscription.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A progress event could not be read")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);
}

/// <summary>The settings of the ingestion log.</summary>
internal static class IngestionSettings
{
    /// <summary>
    /// How many days the messages of runs are kept (FR-DS-014); a workspace may set its own. It is the retention policy's
    /// setting for logs (FR-ADM-012), so that the workspace's retention page shows it with the others.
    /// </summary>
    public static readonly SettingKey<int> LogRetentionDays = RetentionPolicy.LogsDays;
}

/// <summary>How often the ingestion log is pruned.</summary>
internal sealed record IngestionLogRetentionOptions
{
    /// <summary>The configuration section these options are read from.</summary>
    public const string Section = "Prism:Rag:Ingestion:LogRetention";

    /// <summary>How often the scheduler prunes the ingestion log.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(6);
}

/// <summary>
/// Removes the messages of the ingestion log older than their workspace keeps them (FR-DS-014: 30 days unless the
/// workspace sets otherwise). It works across workspaces, in a system scope, on hosts with the <c>scheduler</c> role.
/// </summary>
internal sealed partial class IngestionLogRetentionJob(IServiceScopeFactory scopes, SystemScope system, ISettings settings, IngestionLogRetentionOptions options, TimeProvider clock, ILogger<IngestionLogRetentionJob> logger, PrismRag.Infrastructure.Hosting.RoleGate? gate = null) : BackgroundService
{
    /// <summary>Deletes the messages past their retention, and says how many.</summary>
    public async Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var deleted = 0;
        using (system.Begin("ingestion log retention: messages past their workspace's retention"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();

            // The shortest retention a workspace may set; only workspaces with older messages are looked at.
            var oldest = now.AddDays(-1);
            var workspaces = await context.Messages.AcrossWorkspaces().Where(message => message.At < oldest).Select(message => message.TenantId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var workspace in workspaces)
            {
                var days = await settings.GetAsync(IngestionSettings.LogRetentionDays, workspace, cancellationToken).ConfigureAwait(false);
                var before = now.AddDays(-days);
                deleted += await context.Messages.AcrossWorkspaces().Where(message => message.TenantId == workspace && message.At < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return deleted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate?.IsEnabled(PrismRag.Infrastructure.Hosting.HostRoles.Scheduler) != true)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.Interval, clock, stoppingToken).ConfigureAwait(false);
            try
            {
                var deleted = await PruneAsync(stoppingToken).ConfigureAwait(false);
                LogPruned(logger, deleted);
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Ingestion log retention deleted {Count} messages")]
    private static partial void LogPruned(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Ingestion log retention failed; it tries again at the next pass")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Ingests again the documents of a dataset whose configuration changed, when an ontology's roll-out pinned the dataset
/// again and asked for it (design 04, section 11): the compile backlog then recompiles what rests on the ontology.
/// </summary>
internal sealed class ReapplyOnRequest(IIngestionService ingestion) : IIntegrationEventHandler<DatasetReapplyRequested>
{
    public const string Consumer = "ingestion.reapply_requested";

    public async Task<Result> HandleAsync(DatasetReapplyRequested integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        using (WorkspaceScope.Begin(integrationEvent.TenantId))
        {
            // A dataset deleted meanwhile, or whose runs a quota refuses, is left as it is: a reapply by hand does it later.
            var reapplied = await ingestion.ReapplyAsync(integrationEvent.DatasetId, new ReapplyRequest(), cancellationToken).ConfigureAwait(false);
            return reapplied.IsSuccess || reapplied.Error.Kind is ErrorKind.Conflict or ErrorKind.NotFound || reapplied.Error.Code == QuotaErrorCodes.Exceeded ? Result.Success() : Result.Failure(reapplied.Error);
        }
    }
}

/// <summary>Starts runs for documents uploaded with automatic parsing (FR-ING-003).</summary>
internal sealed class AutoParseOnUpload(IIngestionService ingestion) : IIntegrationEventHandler<DocumentsUploaded>
{
    public const string Consumer = "ingestion.auto_parse";

    public async Task<Result> HandleAsync(DocumentsUploaded integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!integrationEvent.AutoParse || integrationEvent.DocumentIds.Count == 0)
        {
            return Result.Success();
        }

        using (WorkspaceScope.Begin(integrationEvent.TenantId))
        {
            // A document that already has a run, or that was deleted meanwhile, is left as it is; so is one the workspace's
            // quota of pages refuses, which waits to be parsed by hand (FR-ADM-007).
            var started = await ingestion.StartAsync(integrationEvent.DatasetId, new IngestionDocumentsRequest(integrationEvent.DocumentIds), IngestionTriggers.Upload, cancellationToken).ConfigureAwait(false);
            return started.IsSuccess || started.Error.Kind is ErrorKind.Conflict or ErrorKind.NotFound || started.Error.Code == QuotaErrorCodes.Exceeded ? Result.Success() : Result.Failure(started.Error);
        }
    }
}

/// <summary>Cancels the runs of deleted documents.</summary>
internal sealed class CancelOnDelete(IIngestionService ingestion) : IIntegrationEventHandler<DocumentsDeleted>
{
    public const string Consumer = "ingestion.cancel_on_delete";

    public async Task<Result> HandleAsync(DocumentsDeleted integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.DocumentIds.Count == 0)
        {
            return Result.Success();
        }

        using (WorkspaceScope.Begin(integrationEvent.TenantId))
        {
            var cancelled = await ingestion.CancelAsync(integrationEvent.DatasetId, new IngestionDocumentsRequest(integrationEvent.DocumentIds), cancellationToken).ConfigureAwait(false);
            return cancelled.IsSuccess ? Result.Success() : Result.Failure(cancelled.Error);
        }
    }
}
