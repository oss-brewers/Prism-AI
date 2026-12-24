using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Lifecycle;

/// <summary>Deletes content past its retention (design 02, section 10; NFR-SEC-2): finished runs with their journals, context items, files and
/// what the run host holds of them, after <c>Prism:Agents:Retention:Runs</c>; sessions whose expiry has passed (written when each was created,
/// from the tenant's period or <c>Prism:Agents:Sessions:Retention</c>); files that expired, and files whose writing never finished after <c>Prism:Agents:Retention:UnfinishedFiles</c>. A
/// tenant's settings may set its own periods, within the deployment's bounds. It finds the tenants in the system scope and does its work tenant
/// by tenant, in that tenant's own scope, in batches; each deletion is its own transaction, so a pass that is interrupted leaves nothing half
/// done, and the next pass goes on where it stopped. One process at a time runs a pass, under a lock of the deployment. A pass also does the
/// tenant deletions whose grace period has passed. Audit records are not touched: they have a retention of their own, which
/// <c>prism-agents audit purge</c> applies.</summary>
public sealed class RetentionService
{
    /// <summary>The name of the lock one pass holds.</summary>
    public const string LockName = "prism_agents.retention";

    private readonly IServiceProvider _services;
    private readonly ITenantDataStore _data;
    private readonly PrismAgentsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    private RetentionService(IServiceProvider services)
    {
        _services = services;
        _data = services.GetRequiredService<ITenantDataStore>();
        _options = services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        _time = services.GetRequiredService<TimeProvider>();
        _logger = services.GetService<ILoggerFactory>()?.CreateLogger<RetentionService>() ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>The retention service of a container of Prism-Agents' services (<c>AddPrismAgents</c>), over its stores, its run host and its
    /// settings.</summary>
    /// <param name="services">The container.</param>
    /// <returns>The service.</returns>
    public static RetentionService Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new RetentionService(services);
    }

    /// <summary>Runs one pass over every tenant, and the tenant deletions that are due, unless another process is running one.</summary>
    /// <param name="ct">Stops the pass; what it deleted stays deleted.</param>
    /// <returns>What the pass deleted; <see cref="RetentionResult.Ran"/> is false when another process held the lock.</returns>
    public ValueTask<RetentionResult> RunOnceAsync(CancellationToken ct) => PassAsync(deletions: true, ct);

    /// <summary>Runs one pass over every tenant, without the tenant deletions, unless another process is running one: for the command-line tool,
    /// which has neither the run host nor the erasers that a deletion needs.</summary>
    /// <param name="ct">Stops the pass; what it deleted stays deleted.</param>
    /// <returns>What the pass deleted; <see cref="RetentionResult.Ran"/> is false when another process held the lock.</returns>
    public ValueTask<RetentionResult> PurgeAsync(CancellationToken ct) => PassAsync(deletions: false, ct);

    private async ValueTask<RetentionResult> PassAsync(bool deletions, CancellationToken ct)
    {
        await using var held = await _services.GetRequiredService<IDeploymentLock>().TryAcquireAsync(LockName, ct);
        if (held is null)
        {
            _logger.LogInformation("Another process is running retention; this pass is skipped.");
            return new RetentionResult { Ran = false };
        }

        var result = new RetentionResult { Ran = true };
        var failed = new List<TenantId>();
        foreach (var tenant in await TenantsAsync(_services, "retention", null, ct))
        {
            if (tenant.Status is TenantStatus.Deleting or TenantStatus.Deleted)
            {
                continue;
            }

            try
            {
                result = result.Add(await PurgeTenantAsync(tenant.Id, ct));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Retention failed for the tenant {Tenant}; the next pass tries it again.", tenant.Id);
                failed.Add(tenant.Id);
            }
        }

        if (!deletions)
        {
            return result with { Failed = failed };
        }

        var done = await new TenantDeletion(_services).RunDueAsync(ct);
        var now = _time.GetUtcNow();
        var overdue = done.Where(o => o.IsOverdue(now)).ToList();
        foreach (var late in overdue)
        {
            _logger.LogError("The deletion {Operation} of the tenant {Tenant} is past its deadline of {Deadline} and not complete.", late.Id, late.Tenant, late.Deadline);
        }

        // The readiness check reports degraded while a deletion is overdue (design 02, section 10; WP-8.4).
        foreach (var check in _services.GetServices<Diagnostics.IComponentHealthCheck>().OfType<Diagnostics.TenantDeletionsHealthCheck>())
        {
            check.Record(overdue.Count, now);
        }

        return result with
        {
            Failed = failed,
            DeletionsCompleted = done.Count(d => d.State == OperationState.Completed),
            DeletionsOverdue = overdue.Count,
        };
    }

    /// <summary>The tenants of the deployment, every page, found in the scope of a background service (TEN-14).</summary>
    internal static async ValueTask<List<TenantRecord>> TenantsAsync(IServiceProvider services, string service, TenantStatus? status, CancellationToken ct)
    {
        var access = Management.ManagementAccess.Of(services);
        var scope = await access.ForServiceAsync(service, ct);
        var all = new List<TenantRecord>();
        string? cursor = null;
        do
        {
            var page = await access.ServiceReader.ListTenantsAsync(scope, new TenantQuery { Status = status, Limit = Page<TenantRecord>.MaxSize, Cursor = cursor }, ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }

    /// <summary>Deletes one tenant's content past its retention, in batches, without the lock: for a tenant's shorter period, or a test.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Stops the purge; what it deleted stays deleted.</param>
    /// <returns>What it deleted.</returns>
    public async ValueTask<RetentionResult> PurgeTenantAsync(TenantId tenant, CancellationToken ct)
    {
        var effective = await PolicyServices.Of(_services).Settings.GetAsync(tenant, null, ct);
        var retention = effective.Settings.Retention ?? new RetentionSettings();
        var runsPeriod = retention.Runs ?? _options.Retention.Runs;
        var batch = _options.Retention.BatchSize;
        var eraser = new DataEraser(_services);
        var runStore = _services.GetRequiredService<IRunStore>();
        var now = _time.GetUtcNow();
        long runs = 0, sessions = 0, files = 0;

        if (runsPeriod is { } keepRuns)
        {
            var seen = new HashSet<RunId>();
            while (await _data.ListExpiredRunsAsync(tenant, now - keepRuns, batch, ct) is { Count: > 0 } expired && expired.Select(seen.Add).ToList().Contains(true))
            {
                foreach (var id in expired)
                {
                    if (await runStore.GetAsync(tenant, id, ct) is { } run)
                    {
                        runs += await eraser.EraseRunAsync(tenant, run, withDescendants: true, ct);
                    }
                }
            }
        }

        var seenSessions = new HashSet<SessionId>();
        while (await _data.ListExpiredSessionsAsync(tenant, now, batch, ct) is { Count: > 0 } expired && expired.Select(seenSessions.Add).ToList().Contains(true))
        {
            foreach (var id in expired)
            {
                await eraser.EraseSessionAsync(tenant, id, ct);
                sessions++;
            }
        }

        var fileStore = _services.GetRequiredService<IFileStore>();
        var seenFiles = new HashSet<FileId>();
        while (await _data.ListExpiredFilesAsync(tenant, now, now - _options.Retention.UnfinishedFiles, batch, ct) is { Count: > 0 } expired
            && expired.Select(seenFiles.Add).ToList().Contains(true))
        {
            foreach (var id in expired)
            {
                await fileStore.DeleteAsync(tenant, id, ct);
                files++;
            }
        }

        if (runs + sessions + files > 0)
        {
            _logger.LogInformation("Retention deleted {Runs} run(s), {Sessions} session(s) and {Files} file(s) of the tenant {Tenant}.", runs, sessions, files, tenant);
        }

        return new RetentionResult { Ran = true, Tenants = 1, Runs = runs, Sessions = sessions, Files = files };
    }
}

/// <summary>What a pass of <see cref="RetentionService"/> deleted.</summary>
public sealed record RetentionResult
{
    /// <summary>Whether the pass ran; false when another process held the lock.</summary>
    public bool Ran { get; init; }

    /// <summary>The tenants purged.</summary>
    public int Tenants { get; init; }

    /// <summary>The runs deleted, with the runs they started.</summary>
    public long Runs { get; init; }

    /// <summary>The sessions deleted.</summary>
    public long Sessions { get; init; }

    /// <summary>The files deleted on their own (a run's and a session's files go with them).</summary>
    public long Files { get; init; }

    /// <summary>The tenant deletions that completed in the pass.</summary>
    public int DeletionsCompleted { get; init; }

    /// <summary>The tenant deletions past their deadline and not complete.</summary>
    public int DeletionsOverdue { get; init; }

    /// <summary>The tenants whose purge failed; the next pass tries them again.</summary>
    public IReadOnlyList<TenantId> Failed { get; init; } = [];

    internal RetentionResult Add(RetentionResult other) => this with
    {
        Tenants = Tenants + other.Tenants,
        Runs = Runs + other.Runs,
        Sessions = Sessions + other.Sessions,
        Files = Files + other.Files,
    };
}
