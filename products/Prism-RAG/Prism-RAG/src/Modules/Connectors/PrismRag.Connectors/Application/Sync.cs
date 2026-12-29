using System.Globalization;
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

/// <summary>A sync, rebuild or resumed sync of a link, which a worker of the <c>connectors</c> queue runs; one waits at a time per link.</summary>
internal sealed record SyncJob(TenantId Workspace, Guid Link, string Kind) : IJobPayload<SyncJob>
{
    /// <summary>The queue the job runs in, which the workers serve.</summary>
    public const string Queue = "connectors";

    private const string LinkKey = "link";

    private const string KindKey = "kind";

    public static string JobType => "connectors.sync";

    public static SyncJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new SyncJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing[LinkKey]), envelope.Routing.GetValueOrDefault(KindKey) ?? SyncRunKinds.Sync);
    }

    /// <summary>The key that keeps one job of a link waiting; the queue holds it while the job runs too.</summary>
    public static string DeduplicationKey(Guid link) => $"connectors.sync:{link}";

    /// <summary>
    /// Schedules the job with the change that asked for it, in its transaction; true, as a job that waits already takes it.
    /// A run that the source asked to wait schedules its sequel under a key of its own, since its own job still holds the
    /// link's key while it finishes.
    /// </summary>
    public static bool Schedule(IJobScheduler jobs, DbContext context, Link link, string kind, IdFactory ids, TimeSpan? delay = null, bool sequel = false)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(ids);
        jobs.Schedule(context, new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = Queue,
            JobType = JobType,
            Workspace = link.TenantId,
            FairShareKey = link.TenantId.ToString(),
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { [LinkKey] = link.Id.ToString(), [KindKey] = kind },
        }, new EnqueueOptions { DeduplicationKey = sequel ? $"{DeduplicationKey(link.Id)}:after-wait" : DeduplicationKey(link.Id), Delay = delay });
        return true;
    }
}

/// <summary>
/// The sync of a link (design document 05, section 14.1; FR-CON-005, 006, 009). The run is opened under the store's rule
/// of one running run per link; the credential is renewed first when it is about to expire. The connector yields the
/// items in batches from the link's checkpoint: an item whose fingerprint is the one kept is skipped without fetching; a
/// new or changed one is fetched and becomes, or updates, its document, with its address and metadata, parsed at once
/// when the link says; one deleted at the source removes its document. Each item's record is saved with its document, and
/// the batch's checkpoint after its items, so a run that stops resumes after its last batch without making a document
/// twice. A source that asks to wait reschedules the run for then without using a retry; a source that refuses the
/// credential has it renewed once, or marks the data source as needing its owner to sign in.
/// </summary>
internal sealed partial class SyncJobHandler(
    ConnectorsDbContext context,
    ConnectorCatalog catalog,
    OAuthFlowService oauth,
    IDocumentSink sink,
    IJobScheduler jobs,
    TimeProvider clock,
    ILogger<SyncJobHandler> logger) : IJobHandler<SyncJob>
{
    private static readonly Dictionary<string, string> _extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text/html"] = ".html",
        ["application/pdf"] = ".pdf",
        ["text/plain"] = ".txt",
        ["text/markdown"] = ".md",
        ["application/json"] = ".json",
        ["text/csv"] = ".csv",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
    };

    public async Task<JobOutcome> HandleAsync(SyncJob job, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == job.Link, cancellationToken).ConfigureAwait(false) is not { } link
            || await context.DataSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == link.DataSourceId, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return JobOutcome.Completed;
        }

        if (source.Status != DataSourceStatuses.Active || link.Status == LinkStatuses.Paused)
        {
            return JobOutcome.Completed;
        }

        if (catalog.Find(source.ConnectorId) is not { } connector)
        {
            return JobOutcome.Fail($"The connector {source.ConnectorId} is not enabled.");
        }

        ArgumentNullException.ThrowIfNull(jobContext);
        var jobId = jobContext.Envelope.JobId;
        if (await SyncRuns.OpenAsync(context, clock, link, job.Kind, jobId, cancellationToken).ConfigureAwait(false) is not { } run)
        {
            // Another run of the link is running: it brings the changes in.
            LogAlreadyRunning(logger, link.Id);
            return JobOutcome.Completed;
        }

        try
        {
            return await RunAsync(job, connector, source, link, run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The link, or its data source, was deleted while it synced: its runs and items went with it.
            if (failure is DbUpdateConcurrencyException && !await LinkExistsAsync(link.Id).ConfigureAwait(false))
            {
                return JobOutcome.Completed;
            }

            // A fault the run did not expect ends it as failed, so that it does not keep the link from syncing; the job retries.
            await SyncRuns.FailAsync(context, clock, run.Id, failure.Message, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<bool> LinkExistsAsync(Guid id)
    {
        context.ChangeTracker.Clear();
        return await context.Links.AnyAsync(link => link.Id == id, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<JobOutcome> RunAsync(SyncJob job, IDataSourceConnector connector, DataSource source, Link link, SyncRun run, CancellationToken cancellationToken)
    {
        var counters = new Counters();
        var renewed = false;
        while (true)
        {
            var fresh = await oauth.EnsureFreshAsync(source.Id, refused: renewed, cancellationToken).ConfigureAwait(false);
            if (fresh.IsFailure)
            {
                return await FinishAsync(run, link, counters, SyncRunStatuses.Failed, fresh.Error.Message, cancellationToken).ConfigureAwait(false);
            }

            var config = new ConnectorConfig(link.Settings(fresh.Value.Settings)) { Credential = fresh.Value.Credential() };
            var permissionsOnly = job.Kind == SyncRunKinds.Permissions;
            try
            {
                // A permission sync lists everything from the start and leaves the link's cursor where it is.
                await foreach (var batch in connector.SyncAsync(new SyncRequest(config) { Checkpoint = permissionsOnly ? null : link.Cursor }, cancellationToken).ConfigureAwait(false))
                {
                    if (permissionsOnly)
                    {
                        await PermissionsAsync(connector, link, batch.Items, counters, cancellationToken).ConfigureAwait(false);
                        run.Counters = counters.ToDto();
                        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        DetachRecords();
                        continue;
                    }

                    var records = await RecordsAsync(link, batch.Items, cancellationToken).ConfigureAwait(false);
                    foreach (var item in batch.Items)
                    {
                        await ProcessAsync(connector, config, link, item, records, counters, cancellationToken).ConfigureAwait(false);
                    }

                    // A connector without a cursor gives no checkpoint with its last batch: the next sync lists from the start.
                    // The fingerprints of the batch's items are saved with it: a stop before leaves items that the next run
                    // fetches again into the documents they already have.
                    link.Cursor = batch.Checkpoint;
                    run.Checkpoint = link.Cursor;
                    run.Counters = counters.ToDto();
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                    DetachRecords();
                }

                return await FinishAsync(run, link, counters, SyncRunStatuses.Succeeded, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ThrottledPortException throttled)
            {
                // The source asked to wait: the run goes on from its checkpoint then, without using a retry.
                SyncJob.Schedule(jobs, context, link, job.Kind, IdFactory.System, throttled.RetryAfter ?? ConnectorHttp.DefaultRetryAfter, sequel: true);
                return await FinishAsync(run, link, counters, SyncRunStatuses.Throttled, $"The source asked to wait {throttled.RetryAfter ?? ConnectorHttp.DefaultRetryAfter}.", cancellationToken).ConfigureAwait(false);
            }
            catch (AuthenticationPortException) when (!renewed && fresh.Value.AuthMethod == "oauth")
            {
                // A token the source refused is renewed once, then the run starts again from its checkpoint.
                renewed = true;
                LogRenewing(logger, link.Id);
            }
            catch (AuthenticationPortException failure)
            {
                if (await context.DataSources.FirstOrDefaultAsync(candidate => candidate.Id == source.Id, cancellationToken).ConfigureAwait(false) is { } tracked)
                {
                    tracked.RequireAuthorization(clock.GetUtcNow());
                }

                return await FinishAsync(run, link, counters, SyncRunStatuses.Failed, $"The source refused the credential: {failure.Message}", cancellationToken).ConfigureAwait(false);
            }
            catch (TransientPortException failure)
            {
                await FinishAsync(run, link, counters, SyncRunStatuses.Failed, failure.Message, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Retry(failure.Message);
            }
            catch (PortException failure)
            {
                return await FinishAsync(run, link, counters, SyncRunStatuses.Failed, failure.Message, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // The batch's item records are let go, so a run of many items does not slow as the tracked records grow.
    private void DetachRecords()
    {
        foreach (var entry in context.ChangeTracker.Entries<SourceItemRecord>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>Whether the connector reports who may read each item (FR-CON-011).</summary>
    public static bool ReportsPermissions(IDataSourceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return connector.Descriptor.Capabilities.HasFlag(ConnectorCapabilities.Permissions);
    }

    /// <summary>Whether an item's principals differ from those its record kept, whatever their order.</summary>
    public static bool PermissionsChanged(SourceItem item, SourceItemRecord known)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(known);
        return !item.AllowedPrincipals.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).SequenceEqual(known.Permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A permission sync's batch: every item the link brought in has its principals mapped again onto its document, which
    // catches users and groups provisioned since; an item new to the link or deleted at the source waits for the next sync.
    private async Task PermissionsAsync(IDataSourceConnector connector, Link link, IReadOnlyList<SourceItem> items, Counters counters, CancellationToken cancellationToken)
    {
        if (!ReportsPermissions(connector))
        {
            return;
        }

        var ids = items.Where(item => !item.IsDeleted).Select(item => item.Reference.ExternalId).Distinct(StringComparer.Ordinal).ToList();
        var known = await context.SourceItems.Where(record => record.LinkId == link.Id && ids.Contains(record.ExternalId)).ToDictionaryAsync(record => record.ExternalId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        foreach (var item in items.Where(item => !item.IsDeleted))
        {
            if (known.TryGetValue(item.Reference.ExternalId, out var record) && record.Fingerprint is not null)
            {
                await AccessAsync(link, item, record, counters, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // The item's principals onto its document, counted when who may read it changed.
    private async Task AccessAsync(Link link, SourceItem item, SourceItemRecord record, Counters counters, CancellationToken cancellationToken)
    {
        var set = await sink.SetAccessAsync(link.DatasetId, record.DocumentId, [.. item.AllowedPrincipals], cancellationToken).ConfigureAwait(false);
        if (set.IsFailure)
        {
            LogItemFailed(logger, link.Id, item.Reference.ExternalId, set.Error.Message);
            return;
        }

        record.Permissions = [.. item.AllowedPrincipals];
        record.UpdatedAt = clock.GetUtcNow();
        counters.Unmapped += set.Value.Unmapped;
        if (set.Value.Changed)
        {
            counters.Permissions++;
        }
    }

    /// <summary>The name of an item's document: its name, with the extension of its type when it has none.</summary>
    public static string NameOf(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var name = string.IsNullOrWhiteSpace(item.Name) ? item.Reference.ExternalId : item.Name.Trim();
        return Path.HasExtension(name) || item.MediaType is not { } type || !_extensions.TryGetValue(type.Split(';')[0].Trim(), out var extension) ? name : name + extension;
    }

    /// <summary>The metadata of an item's document: the source's own, with its path and the time it last changed.</summary>
    public static IReadOnlyDictionary<string, string> MetadataOf(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var metadata = new Dictionary<string, string>(item.Metadata, StringComparer.Ordinal);
        if (item.Path is { Length: > 0 } path)
        {
            metadata.TryAdd("source_path", path);
        }

        if (item.Reference.ModifiedAt is { } modified)
        {
            metadata.TryAdd("source_modified_at", modified.ToString("O", CultureInfo.InvariantCulture));
        }

        return metadata;
    }

    // One item: removed, skipped, or fetched into its document with its record saved at once.
    // The records of a batch's items, read in one query; an item the link has not brought in is given a record first, with
    // the id of its document-to-be and no fingerprint, all saved at once before any is fetched: a stop before its document
    // is saved leaves an item the next run fetches again into that document, never a second one.
    private async Task<BatchRecords> RecordsAsync(Link link, IReadOnlyList<SourceItem> items, CancellationToken cancellationToken)
    {
        var ids = items.Select(item => item.Reference.ExternalId).Distinct(StringComparer.Ordinal).ToList();
        var known = await context.SourceItems.Where(record => record.LinkId == link.Id && ids.Contains(record.ExternalId)).ToDictionaryAsync(record => record.ExternalId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var records = new BatchRecords(known);
        foreach (var item in items.Where(item => !item.IsDeleted && !known.ContainsKey(item.Reference.ExternalId)))
        {
            var record = NewRecord(link, item);
            known[record.ExternalId] = record;
            records.Fresh.Add(record.Id);
            context.SourceItems.Add(record);
        }

        if (records.Fresh.Count > 0)
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return records;
    }

    private SourceItemRecord NewRecord(Link link, SourceItem item) => new()
    {
        Id = IdFactory.System.NewGuid(),
        TenantId = link.TenantId,
        LinkId = link.Id,
        ExternalId = item.Reference.ExternalId,
        DocumentId = DocumentId.New(IdFactory.System),
        UpdatedAt = clock.GetUtcNow(),
    };

    private async Task ProcessAsync(IDataSourceConnector connector, ConnectorConfig config, Link link, SourceItem item, BatchRecords records, Counters counters, CancellationToken cancellationToken)
    {
        var known = records.Known.GetValueOrDefault(item.Reference.ExternalId);
        if (item.IsDeleted)
        {
            if (known is not null)
            {
                await sink.RemoveAsync(link.DatasetId, [known.DocumentId], cancellationToken).ConfigureAwait(false);
                context.SourceItems.Remove(known);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                records.Known.Remove(item.Reference.ExternalId);
                counters.Removed++;
            }

            return;
        }

        // A record made for this batch is new to the decision until its first fetch.
        var added = known is null || records.Fresh.Remove(known.Id);
        if (FingerprintComparer.Decide(item, added ? null : known) == ItemDecision.Unchanged)
        {
            // The content is the one kept; a change of who may read it at the source reaches the document and its records
            // without fetching or ingesting it again (FR-CON-011).
            if (ReportsPermissions(connector) && PermissionsChanged(item, known!))
            {
                await AccessAsync(link, item, known!, counters, cancellationToken).ConfigureAwait(false);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            counters.Skipped++;
            return;
        }

        if (known is null)
        {
            // An item removed earlier in the batch and given again.
            known = NewRecord(link, item);
            records.Known[known.ExternalId] = known;
            context.SourceItems.Add(known);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using var content = await connector.FetchAsync(config, item.Reference, cancellationToken).ConfigureAwait(false);
            var document = new SourceDocument(NameOf(item), content, item.Url, MetadataOf(item)) { Principals = ReportsPermissions(connector) ? [.. item.AllowedPrincipals] : null };
            var upserted = await sink.UpsertAsync(link.DatasetId, known.DocumentId, document, link.AutoParse, cancellationToken).ConfigureAwait(false);
            if (upserted.IsFailure)
            {
                counters.Failed++;
                LogItemFailed(logger, link.Id, item.Reference.ExternalId, upserted.Error.Message);
                return;
            }

            known.Fingerprint = FingerprintComparer.Fingerprint(item);
            known.DocumentId = upserted.Value;
            known.Permissions = [.. item.AllowedPrincipals];
            known.UpdatedAt = clock.GetUtcNow();
            if (added)
            {
                counters.Added++;
            }
            else
            {
                counters.Updated++;
            }
        }
        catch (PortException failure) when (failure is not (ThrottledPortException or AuthenticationPortException))
        {
            counters.Failed++;
            LogItemFailed(logger, link.Id, item.Reference.ExternalId, failure.Message);
        }
    }

    private async Task<JobOutcome> FinishAsync(SyncRun run, Link link, Counters counters, string status, string? error, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        run.Status = status;
        run.Error = error is { Length: > 2000 } long_ ? long_[..2000] : error;
        run.Counters = counters.ToDto();
        run.FinishedAt = now;
        if (status == SyncRunStatuses.Succeeded)
        {
            link.LastSyncAt = now;
        }

        run.Ended(link, now);

        await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        LogFinished(logger, link.Id, status, counters.Added, counters.Updated, counters.Removed, counters.Skipped, counters.Failed);
        return JobOutcome.Completed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A sync of link {Link} did not start: another runs.")]
    private static partial void LogAlreadyRunning(ILogger logger, Guid link);

    [LoggerMessage(Level = LogLevel.Information, Message = "The source refused the token of link {Link}; it is renewed and the sync starts again from its checkpoint.")]
    private static partial void LogRenewing(ILogger logger, Guid link);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Item {Item} of link {Link} could not be brought in: {Reason}")]
    private static partial void LogItemFailed(ILogger logger, Guid link, string item, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "A sync of link {Link} ended {Status}: {Added} added, {Updated} updated, {Removed} removed, {Skipped} skipped, {Failed} failed.")]
    private static partial void LogFinished(ILogger logger, Guid link, string status, int added, int updated, int removed, int skipped, int failed);

    private sealed class Counters
    {
        public int Added { get; set; }

        public int Updated { get; set; }

        public int Removed { get; set; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public int Permissions { get; set; }

        public int Unmapped { get; set; }

        public SyncCounters ToDto() => new(Added, Updated, Removed, Skipped, Failed, Permissions) { Unmapped = Unmapped };
    }
}

/// <summary>The records of a batch's items by external id, and those made for it that no fetch has used yet.</summary>
internal sealed class BatchRecords(Dictionary<string, SourceItemRecord> known)
{
    public Dictionary<string, SourceItemRecord> Known { get; } = known;

    public HashSet<Guid> Fresh { get; } = [];
}
