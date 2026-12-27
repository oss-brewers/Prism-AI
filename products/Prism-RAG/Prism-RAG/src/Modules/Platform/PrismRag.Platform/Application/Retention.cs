using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Abstractions.Storage;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>How often the retention job runs, under <c>Prism:Rag:Platform:Retention</c>.</summary>
internal sealed record RetentionOptions
{
    public const string Section = "Prism:Rag:Platform:Retention";

    /// <summary>The time between two passes.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// The retention job (FR-ADM-012; design document 02, section 11), on hosts with the <c>scheduler</c> role: each pass
/// asks every <see cref="IRetentionPurger"/> for the workspaces that may have data older than the shortest period a
/// workspace may set, and has it purge each of them, in the workspace's own scope, of what is older than that
/// workspace's period; then it drops the audit log's months beyond the platform's audit retention. A period of 0 keeps a
/// workspace's data for ever where the category allows it. A purger that fails is logged and the others go on.
/// </summary>
internal sealed partial class RetentionJobs(
    IEnumerable<IRetentionPurger> purgers,
    ISettings settings,
    RetentionOptions options,
    TimeProvider clock,
    ILogger<RetentionJobs> logger,
    PartitionMaintenance? partitions = null,
    RoleGate? gate = null,
    QuotaSweep? quotaSweep = null) : BackgroundService
{
    /// <summary>The audit log's partitioned table.</summary>
    public const string AuditTable = "audit_events";

    /// <summary>Runs one pass; answers what each purger removed.</summary>
    public async Task<IReadOnlyList<RetentionPassLine>> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var lines = new List<RetentionPassLine>();
        foreach (var purger in purgers)
        {
            var removed = 0;
            try
            {
                removed = await PurgeAsync(purger, now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, purger.Name, exception);
            }

            lines.Add(new RetentionPassLine(purger.Name, RetentionPolicy.NameOf(purger.Category), removed));
        }

        // The quota counters and limits a deleted workspace's late usage left (NFR-PRIV-003).
        if (quotaSweep is not null)
        {
            try
            {
                var swept = await quotaSweep.SweepAsync(cancellationToken).ConfigureAwait(false);
                LogPurged(logger, QuotaSweep.Name, swept);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, QuotaSweep.Name, exception);
            }
        }

        var months = await settings.GetAsync(RetentionPolicy.AuditMonths, null, cancellationToken).ConfigureAwait(false);
        if (partitions is not null && months > 0)
        {
            var dropped = await partitions.DropExpiredAsync(AuditTable, months, now, cancellationToken).ConfigureAwait(false);
            lines.Add(new RetentionPassLine("audit", RetentionPolicy.NameOf(RetentionCategory.Audit), dropped.Count));
        }

        return lines;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate?.IsEnabled(HostRoles.Scheduler) != true)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Interval, clock);
        do
        {
            try
            {
                foreach (var line in await RunAsync(stoppingToken).ConfigureAwait(false))
                {
                    LogPurged(logger, line.Purger, line.Removed);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, "retention", exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task<int> PurgeAsync(IRetentionPurger purger, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The shortest period a workspace may set: no workspace's data newer than that goes, so only workspaces with older data are looked at.
        var key = RetentionPolicy.SettingOf(purger.Category);
        var shortest = purger.Category == RetentionCategory.SoftDeleted ? 0 : 1;
        if (RetentionPolicy.CutoffOf(purger.Category, shortest, now) is not { } earliest)
        {
            return 0;
        }

        var removed = 0;
        foreach (var workspace in await purger.WorkspacesWithDataBeforeAsync(earliest, cancellationToken).ConfigureAwait(false))
        {
            var value = await settings.GetAsync(key, workspace, cancellationToken).ConfigureAwait(false);
            if (RetentionPolicy.CutoffOf(purger.Category, value, now) is not { } cutoff)
            {
                continue;
            }

            using (WorkspaceScope.Begin(workspace))
            {
                removed += await purger.PurgeAsync(workspace, cutoff, cancellationToken).ConfigureAwait(false);
            }
        }

        return removed;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Retention: {Purger} removed {Removed} item(s).")]
    private static partial void LogPurged(ILogger logger, string purger, int removed);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Retention: {Purger} failed; the next pass tries again.")]
    private static partial void LogFailed(ILogger logger, string purger, Exception exception);
}

/// <summary>
/// Removes temporary blobs past their retention (design document 02, section 11): those under each workspace's
/// <c>tmp</c> prefix last written before the workspace's period, such as the parts of an abandoned resumable upload.
/// </summary>
internal sealed class TemporaryBlobPurger(IBlobStore? blobs = null, IWorkspaceDirectory? workspaces = null) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.TemporaryBlobs;

    public string Name => "platform.temporary_blobs";

    public async Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        blobs is null || workspaces is null ? [] : await workspaces.ListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var removed = 0;
        var old = new List<BlobKey>();
        if (blobs is null)
        {
            return 0;
        }

        await foreach (var blob in blobs.ListAsync(BlobPrefix.Temporary(workspace), cancellationToken).ConfigureAwait(false))
        {
            if (blob.LastModified < before)
            {
                old.Add(blob.Key);
            }
        }

        foreach (var key in old)
        {
            removed += await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false) ? 1 : 0;
        }

        return removed;
    }
}

/// <summary>A workspace's retention settings (FR-ADM-012): what is in effect, and its own values set or cleared.</summary>
internal sealed class WorkspaceRetention(IServiceScopeFactory scopes, SettingsService settings)
{
    public async Task<IReadOnlyList<RetentionSettingResponse>> ListAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        var own = await OwnAsync(workspace, cancellationToken).ConfigureAwait(false);
        var list = new List<RetentionSettingResponse>();
        foreach (var category in RetentionPolicy.Categories)
        {
            var key = RetentionPolicy.SettingOf(category);
            list.Add(new RetentionSettingResponse(
                RetentionPolicy.NameOf(category),
                key.Name,
                RetentionPolicy.UnitOf(category),
                await settings.GetAsync(key, workspace, cancellationToken).ConfigureAwait(false),
                await settings.GetAsync(key, null, cancellationToken).ConfigureAwait(false),
                key.Scope.HasFlag(SettingScope.Workspace) && own.Contains(key.Name),
                key.Scope.HasFlag(SettingScope.Workspace),
                key.Description));
        }

        return list;
    }

    public async Task<Result> SetAsync(WorkspaceId workspace, RetentionCategory category, int? value, CancellationToken cancellationToken)
    {
        var key = RetentionPolicy.SettingOf(category);
        if (!key.Scope.HasFlag(SettingScope.Workspace))
        {
            return Error.Validation(DataLifecycleErrorCodes.PlatformOnly, $"The retention of {RetentionPolicy.NameOf(category)} is set for the whole platform, by its administrators.");
        }

        if (value is { } set)
        {
            return await settings.SetAsync(key, set, workspace, cancellationToken).ConfigureAwait(false);
        }

        // Back to the platform's value: the workspace's own goes, and every host forgets what it cached.
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await context.WorkspaceSettings.Where(setting => setting.Key == key.Name).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), [new NpgsqlParameter("channel", SettingsService.Channel), new NpgsqlParameter("payload", SettingsService.Payload(key.Name, workspace))], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        settings.Evict(key.Name, workspace);
        return Result.Success();
    }

    private async Task<HashSet<string>> OwnAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        using (var probe = scopes.CreateScope())
        {
            if (probe.ServiceProvider.GetService<PersistenceOptions>() is null)
            {
                return [];
            }
        }

        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var names = RetentionPolicy.All.Select(key => key.Name).ToList();
            return [.. await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().WorkspaceSettings.AsNoTracking()
                .Where(setting => names.Contains(setting.Key)).Select(setting => setting.Key).ToListAsync(cancellationToken).ConfigureAwait(false)];
        }
    }
}
