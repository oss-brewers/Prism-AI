using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Application;

/// <summary>A prune of a link (FR-CON-005), which a worker of the <c>connectors</c> queue runs; confirmed when its owner allowed a large removal.</summary>
internal sealed record PruneJob(WorkspaceId Workspace, Guid Link, bool Confirmed) : IJobPayload<PruneJob>
{
    private const string LinkKey = "link";

    private const string ConfirmedKey = "confirmed";

    public static string JobType => "connectors.prune";

    public static PruneJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new PruneJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing[LinkKey]), envelope.Routing.GetValueOrDefault(ConfirmedKey) == "true");
    }

    /// <summary>The key that keeps one prune of a link waiting.</summary>
    public static string DeduplicationKey(Guid link) => $"connectors.prune:{link}";

    /// <summary>Schedules the prune with the change that asked for it, in its transaction.</summary>
    public static void Schedule(IJobScheduler jobs, DbContext context, Link link, bool confirmed, IdFactory ids, TimeSpan? delay = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(ids);
        jobs.Schedule(context, new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = SyncJob.Queue,
            JobType = JobType,
            Workspace = link.WorkspaceId,
            FairShareKey = link.WorkspaceId.ToString(),
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { [LinkKey] = link.Id.ToString(), [ConfirmedKey] = confirmed ? "true" : "false" },
        }, new EnqueueOptions { DeduplicationKey = confirmed ? $"{DeduplicationKey(link.Id)}:confirmed" : DeduplicationKey(link.Id), Delay = delay });
    }
}

/// <summary>
/// The prune of a link (FR-CON-005; design document 05, section 14): the connector lists everything the source holds in
/// the link's scope under a new snapshot id; the link's items seen are marked with it, and the documents of the others
/// are removed with their items. A listing that does not complete removes nothing, and one that failed on what may pass is
/// tried again, as a sync is. When more than the share allowed of the link's items would go, the link waits for its owner
/// to confirm, unless it allows large removals. A prune runs under the same rule as a sync: one run of a link at a time.
/// </summary>
internal sealed partial class PruneJobHandler(
    ConnectorsDbContext context,
    ConnectorCatalog catalog,
    OAuthFlowService oauth,
    IDocumentSink sink,
    IJobScheduler jobs,
    TimeProvider clock,
    ILogger<PruneJobHandler> logger) : IJobHandler<PruneJob>
{
    /// <summary>The share of a link's items a prune removes without confirmation.</summary>
    public const double LargeRemovalShare = 0.30;

    private const int Chunk = 500;

    /// <summary>How long a prune that found another run of its link waits before it tries again.</summary>
    private static readonly TimeSpan _waitForRun = TimeSpan.FromMinutes(1);

    public async Task<JobOutcome> HandleAsync(PruneJob job, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(jobContext);
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == job.Link, cancellationToken).ConfigureAwait(false) is not { } link
            || await context.DataSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == link.DataSourceId, cancellationToken).ConfigureAwait(false) is not { } source
            || source.Status != DataSourceStatuses.Active || link.Status == LinkStatuses.Paused)
        {
            return JobOutcome.Completed;
        }

        if (catalog.Find(source.ConnectorId) is not { } connector)
        {
            return JobOutcome.Fail($"The connector {source.ConnectorId} is not enabled.");
        }

        if (await SyncRuns.OpenAsync(context, clock, link, SyncRunKinds.Prune, jobContext.Envelope.JobId, cancellationToken).ConfigureAwait(false) is not { } run)
        {
            // A run of the link is going on, such as the sync scheduled with it: the prune waits for it.
            return JobOutcome.Retry("Another run of the link is going on; the prune waits for it.", _waitForRun);
        }

        try
        {
            return await PruneAsync(job, connector, source, link, run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            await SyncRuns.FailAsync(context, clock, run.Id, failure.Message, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<JobOutcome> PruneAsync(PruneJob job, IDataSourceConnector connector, DataSource source, Link link, SyncRun run, CancellationToken cancellationToken)
    {
        var fresh = await oauth.EnsureFreshAsync(source.Id, refused: false, cancellationToken).ConfigureAwait(false);
        if (fresh.IsFailure)
        {
            return await FinishAsync(run, link, 0, SyncRunStatuses.Failed, fresh.Error.Message).ConfigureAwait(false);
        }

        var config = new ConnectorConfig(link.Settings(fresh.Value.Settings)) { Credential = fresh.Value.Credential() };
        var listed = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await foreach (var reference in connector.EnumerateAsync(new SnapshotRequest(config), cancellationToken).ConfigureAwait(false))
            {
                listed.Add(reference.ExternalId);
            }
        }
        catch (ThrottledPortException throttled)
        {
            var wait = throttled.RetryAfter ?? ConnectorHttp.DefaultRetryAfter;
            PruneJob.Schedule(jobs, context, link, job.Confirmed, IdFactory.System, wait);
            return await FinishAsync(run, link, 0, SyncRunStatuses.Throttled, $"The source asked to wait {wait}; nothing was removed.").ConfigureAwait(false);
        }
        catch (PortException failure)
        {
            if (failure is AuthenticationPortException
                && await context.DataSources.FirstOrDefaultAsync(candidate => candidate.Id == source.Id, cancellationToken).ConfigureAwait(false) is { } tracked)
            {
                tracked.RequireAuthorization(clock.GetUtcNow());
            }

            var finished = await FinishAsync(run, link, 0, SyncRunStatuses.Failed, $"The listing of the source did not complete, so nothing was removed: {failure.Message}").ConfigureAwait(false);

            // A failure that may pass, such as a connection that dropped or a time-out, is retried as a sync's is (D-R1-55).
            return failure is TransientPortException ? JobOutcome.Retry(failure.Message) : finished;
        }

        // Every item listed is marked as seen by this snapshot; the others are what the source no longer holds.
        var snapshot = IdFactory.System.NewGuid();
        foreach (var chunk in listed.Chunk(Chunk))
        {
            await context.SourceItems.Where(item => item.LinkId == link.Id && chunk.Contains(item.ExternalId))
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.LastSeenSnapshot, snapshot), cancellationToken).ConfigureAwait(false);
        }

        var total = await context.SourceItems.CountAsync(item => item.LinkId == link.Id, cancellationToken).ConfigureAwait(false);
        var gone = await context.SourceItems.Where(item => item.LinkId == link.Id && (item.LastSeenSnapshot == null || item.LastSeenSnapshot != snapshot))
            .Select(item => new { item.Id, item.DocumentId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (gone.Count > total * LargeRemovalShare && !link.AllowLargeDeletions && !job.Confirmed)
        {
            link.Status = LinkStatuses.AwaitingConfirmation;
            link.UpdatedAt = clock.GetUtcNow();
            return await FinishAsync(run, link, 0, SyncRunStatuses.AwaitingConfirmation,
                $"The prune would remove {gone.Count} of the link's {total} items, more than {LargeRemovalShare:P0}; confirm it to go on.").ConfigureAwait(false);
        }

        var removed = 0;
        foreach (var chunk in gone.Chunk(Chunk))
        {
            var result = await sink.RemoveAsync(link.DatasetId, [.. chunk.Select(item => item.DocumentId)], cancellationToken).ConfigureAwait(false);
            if (result.IsFailure)
            {
                return await FinishAsync(run, link, removed, SyncRunStatuses.Failed, result.Error.Message).ConfigureAwait(false);
            }

            var ids = chunk.Select(item => item.Id).ToList();
            await context.SourceItems.Where(item => ids.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            removed += chunk.Length;
        }

        if (link.Status == LinkStatuses.AwaitingConfirmation)
        {
            link.Status = LinkStatuses.Active;
            link.UpdatedAt = clock.GetUtcNow();
        }

        return await FinishAsync(run, link, removed, SyncRunStatuses.Succeeded, null).ConfigureAwait(false);
    }

    private async Task<JobOutcome> FinishAsync(SyncRun run, Link link, int removed, string status, string? error)
    {
        run.Status = status;
        run.Error = error is { Length: > 2000 } longError ? longError[..2000] : error;
        run.Counters = new SyncCounters(0, 0, removed, 0, 0);
        run.FinishedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        LogFinished(logger, link.Id, status, removed);
        return JobOutcome.Completed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A prune of link {Link} ended {Status}: {Removed} removed.")]
    private static partial void LogFinished(ILogger logger, Guid link, string status, int removed);
}

/// <summary>The runs of a link, which syncs and prunes open and end under the rule of one running run per link.</summary>
internal static class SyncRuns
{
    /// <summary>
    /// Opens a run of the job. A run that an earlier attempt of the same job left running, because its worker stopped, is
    /// ended and a new one opened; a run of another job keeps this one from starting, and null is returned.
    /// </summary>
    public static async Task<SyncRun?> OpenAsync(ConnectorsDbContext context, TimeProvider clock, Link link, string kind, string jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(link);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var run = new SyncRun { Id = IdFactory.System.NewGuid(), WorkspaceId = link.WorkspaceId, LinkId = link.Id, Kind = kind, JobId = jobId, StartedAt = clock.GetUtcNow(), Checkpoint = link.Cursor };
            context.SyncRuns.Add(run);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return run;
            }
            catch (DbUpdateException)
            {
                context.SyncRuns.Remove(run);
                var abandoned = await context.SyncRuns.Where(candidate => candidate.LinkId == link.Id && candidate.Status == SyncRunStatuses.Running && candidate.JobId == jobId)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(candidate => candidate.Status, SyncRunStatuses.Failed)
                            .SetProperty(candidate => candidate.Error, "The worker that ran it stopped; the next attempt went on from its checkpoint.")
                            .SetProperty(candidate => candidate.FinishedAt, clock.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                if (abandoned == 0)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>Ends a run as failed after a fault it did not expect, so that it does not keep its link from running.</summary>
    public static async Task FailAsync(ConnectorsDbContext context, TimeProvider clock, Guid run, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(message);
        context.ChangeTracker.Clear();
        var error = message.Length > 2000 ? message[..2000] : message;
        await context.SyncRuns.Where(candidate => candidate.Id == run).ExecuteUpdateAsync(
            set => set.SetProperty(candidate => candidate.Status, SyncRunStatuses.Failed).SetProperty(candidate => candidate.Error, error).SetProperty(candidate => candidate.FinishedAt, clock.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
    }
}
