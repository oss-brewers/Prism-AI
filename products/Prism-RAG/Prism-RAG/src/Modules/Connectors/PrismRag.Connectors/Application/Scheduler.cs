using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Messaging;
using PrismRag.Connectors.Domain;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Application;

/// <summary>How the sync scheduler looks for due links, under <c>Prism:Rag:Connectors:Scheduler</c>.</summary>
internal sealed class SyncSchedulerOptions
{
    public const string Section = "Prism:Rag:Connectors:Scheduler";

    /// <summary>How often the scheduler looks for links whose sync or prune is due.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the scheduler's lease lasts; one scheduler at a time looks.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The most links one look schedules; the rest wait for the next.</summary>
    public int Batch { get; set; } = 500;
}

/// <summary>
/// The sync scheduler (FR-CON-003; design document 05, section 14; role <c>scheduler</c>): under a lease, so that one
/// scheduler looks at a time, it finds the links of active data sources whose sync or prune is due, schedules the job
/// with the link's deduplication key, and moves the link's next time on by its schedule. Each link is changed under its
/// row version, so that two schedulers that both looked schedule it once. A paused data source or link is skipped; a link
/// whose prune waits for confirmation still syncs.
/// </summary>
internal sealed partial class SyncScheduler(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    SystemScope system,
    IOptions<SyncSchedulerOptions> options,
    TimeProvider clock,
    ILogger<SyncScheduler> logger,
    RoleGate? gate = null) : BackgroundService
{
    /// <summary>The lease's resource.</summary>
    public const string LeaseResource = "connectors.scheduler";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate is not null && !gate.IsEnabled(HostRoles.Scheduler))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One look: schedules the due syncs and prunes, and returns the links it scheduled; none without the lease.</summary>
    public async Task<IReadOnlyList<Guid>> TickAsync(CancellationToken cancellationToken)
    {
        // The lease provider is resolved when it is first needed, so that a host without one is refused by the plugin
        // validator, which names the first missing port, rather than when this service is made.
        var lease = await services.GetRequiredService<ILeaseProvider>().TryAcquireAsync(LeaseResource, options.Value.Lease, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            return [];
        }

        try
        {
            var now = clock.GetUtcNow();
            List<(Guid Link, WorkspaceId Workspace)> due;
            using (system.Begin("The sync scheduler finds the due links of every workspace."))
            {
                await using var scope = scopes.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<ConnectorsDbContext>();
                var active = context.DataSources.AcrossWorkspaces().Where(source => source.Status == DataSourceStatuses.Active).Select(source => source.Id);
                due = [.. (await context.Links.AcrossWorkspaces().AsNoTracking()
                    .Where(link => active.Contains(link.DataSourceId) && link.Status != LinkStatuses.Paused
                        && ((link.NextSyncAt != null && link.NextSyncAt <= now) || (link.Status == LinkStatuses.Active && link.NextPruneAt != null && link.NextPruneAt <= now)))
                    .OrderBy(link => link.NextSyncAt).Take(options.Value.Batch)
                    .Select(link => new { link.Id, link.WorkspaceId })
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(link => (link.Id, link.WorkspaceId))];
            }

            var scheduled = new List<Guid>();
            foreach (var (id, workspace) in due)
            {
                if (!await lease.RenewAsync(options.Value.Lease, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                if (await ScheduleAsync(id, workspace, now, cancellationToken).ConfigureAwait(false))
                {
                    scheduled.Add(id);
                }
            }

            return scheduled;
        }
        finally
        {
            await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    // The jobs of one link, in its workspace, under its row version.
    private async Task<bool> ScheduleAsync(Guid id, WorkspaceId workspace, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ConnectorsDbContext>();
            context.DetectConflicts = true;
            var jobs = scope.ServiceProvider.GetRequiredService<IJobScheduler>();
            if (await context.Links.FirstOrDefaultAsync(link => link.Id == id, cancellationToken).ConfigureAwait(false) is not { } link)
            {
                return false;
            }

            var scheduled = false;
            if (link.NextSyncAt is { } nextSync && nextSync <= now)
            {
                SyncJob.Schedule(jobs, context, link, SyncRunKinds.Sync, IdFactory.System);
                link.NextSyncAt = SyncSchedule.Parse(link.Schedule, link.TimeZone) is { IsSuccess: true } schedule ? schedule.Value.Next(now) : null;
                scheduled = true;
            }

            if (link.Status == LinkStatuses.Active && link.NextPruneAt is { } nextPrune && nextPrune <= now)
            {
                PruneJob.Schedule(jobs, context, link, confirmed: false, IdFactory.System);
                link.NextPruneAt = SyncSchedule.Parse(link.PruneSchedule, link.TimeZone) is { IsSuccess: true } prune ? prune.Value.Next(now) : null;
                scheduled = true;
            }

            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return scheduled;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another scheduler, or a change of the link, came first: it scheduled what was due.
                return false;
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A look for due syncs failed; the next one tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
