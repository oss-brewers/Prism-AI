using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary><c>platform.quota_warning</c>: a quota of a workspace reached its soft limit, once a period.</summary>
/// <param name="TenantId">The workspace.</param>
/// <param name="Kind">The quota's kind, by its wire name.</param>
/// <param name="Used">Its use when it reached the soft limit.</param>
/// <param name="SoftLimit">The soft limit.</param>
/// <param name="HardLimit">The hard limit, if any.</param>
/// <param name="PeriodStart">The month counted, for a monthly quota.</param>
internal sealed record QuotaWarningReached(TenantId TenantId, string Kind, long Used, long SoftLimit, long? HardLimit, DateOnly? PeriodStart) : IIntegrationEventPayload
{
    public static string EventType => "platform.quota_warning";
}

/// <summary>
/// The quotas of any workspace as a platform administrator reads and sets them (FR-ADM-007), whichever workspace the
/// request acts in: in a system scope, which is audited, narrowed to the workspace by the quota service.
/// </summary>
internal sealed class QuotaAdministration(QuotaService quotas, TenantLimits limits, SystemScope system)
{
    /// <summary>Replaces a tenant's own limits (<c>PUT /admin/tenants/{tenant}/limits</c>), then answers them with what it uses.</summary>
    public async Task<Result<TenantQuotasResponse>> ReplaceAsync(TenantId tenant, SetTenantLimitsRequest request, CancellationToken cancellationToken)
    {
        using var crossing = system.Begin($"platform administration: the limits of tenant {tenant}");
        var set = await limits.ReplaceAsync(tenant, request, cancellationToken).ConfigureAwait(false);
        return set.IsFailure ? set.Error : await quotas.GetAsync(tenant, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TenantQuotasResponse> GetAsync(TenantId workspace, CancellationToken cancellationToken)
    {
        using var crossing = system.Begin($"platform administration: the quotas of workspace {workspace}");
        return await quotas.GetAsync(workspace, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<TenantQuotasResponse>> SetAsync(TenantId workspace, QuotaKind kind, SetQuotaRequest request, CancellationToken cancellationToken)
    {
        using var crossing = system.Begin($"platform administration: a quota of workspace {workspace}");
        var set = await quotas.SetAsync(workspace, kind, request, cancellationToken).ConfigureAwait(false);
        return set.IsFailure ? set.Error : await quotas.GetAsync(workspace, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The limits in effect for one kind of quota of a workspace.</summary>
internal sealed record EffectiveQuota(QuotaKind Kind, long? SoftLimit, long? HardLimit, bool Overridden);

/// <summary>
/// The quotas of workspaces (FR-ADM-007; design document 07, section 6). A workspace's limits are its own where it has
/// a row in <c>quotas</c>, else the defaults of <see cref="TenantLimits"/> (<c>Prism:Rag:Limits</c>, then <see cref="QuotaSettings"/>), the soft limit a share of the hard
/// one unless set. Pages and tokens are counted per calendar month (UTC) in <c>quota_usage</c>, from the usage the
/// Models module records; storage, documents and concurrent runs are measured when asked, by the modules that keep them.
/// New work is refused with <see cref="QuotaErrorCodes.Exceeded"/> once a quota the admission point checks is at its hard
/// limit, or the demand would pass it. A quota that reaches its soft limit warns once a period, through the integration
/// event <c>platform.quota_warning</c>. A host without a database admits everything and counts nothing. A tenant that is
/// being erased counts nothing more, so that usage arriving after its data was removed leaves no counter of it
/// (NFR-PRIV-003); the erasure removes the counters it finds.
/// </summary>
internal sealed partial class QuotaService(
    IServiceScopeFactory scopes,
    ISettings settings,
    TenantLimits limits,
    IEnumerable<IQuotaMeasure> measures,
    TimeProvider clock,
    ILogger<QuotaService> logger) : IQuotaService
{
    private readonly IQuotaMeasure[] _measures = [.. measures];

    public async Task<Result> AdmitAsync(TenantId workspace, QuotaAdmissionPoint point, QuotaDemand? demand, CancellationToken cancellationToken)
    {
        if (!HasDatabase())
        {
            return Result.Success();
        }

        demand ??= QuotaDemand.None;
        foreach (var kind in QuotaKinds.CheckedAt(point))
        {
            var quota = await EffectiveAsync(workspace, kind, cancellationToken).ConfigureAwait(false);
            if (quota.HardLimit is null && quota.SoftLimit is null)
            {
                continue;
            }

            var used = await UsedAsync(workspace, kind, cancellationToken).ConfigureAwait(false);
            var adds = kind switch
            {
                QuotaKind.Storage => demand.StorageBytes,
                QuotaKind.Documents => demand.Documents,
                _ => 0,
            };

            if (quota.SoftLimit is { } soft)
            {
                await WarnOfStateAsync(workspace, quota, used, soft, cancellationToken).ConfigureAwait(false);
            }

            // Work of an unknown size needs room for at least one more of what the quota counts.
            if (quota.HardLimit is { } hard && used + Math.Max(adds, 1) > hard)
            {
                LogRefused(logger, workspace, kind, used, hard);
                return Exceeded(kind, used, hard);
            }
        }

        return Result.Success();
    }

    public async Task<TenantQuotasResponse> GetAsync(TenantId workspace, CancellationToken cancellationToken)
    {
        var quotas = new List<QuotaResponse>();
        foreach (var kind in QuotaKinds.All)
        {
            var quota = HasDatabase() ? await EffectiveAsync(workspace, kind, cancellationToken).ConfigureAwait(false) : new EffectiveQuota(kind, null, null, false);
            var used = HasDatabase() ? await UsedAsync(workspace, kind, cancellationToken).ConfigureAwait(false) : 0;
            var state = quota.HardLimit is { } hard && used >= hard ? "exceeded" : quota.SoftLimit is { } soft && used >= soft ? "warning" : "ok";
            quotas.Add(new QuotaResponse(QuotaKinds.Name(kind), used, quota.SoftLimit, quota.HardLimit, null, state, quota.Overridden));
        }

        return new TenantQuotasResponse(workspace, quotas);
    }

    /// <summary>Sets a workspace's own limits of a kind, or removes them when both are null.</summary>
    public async Task<Result> SetAsync(TenantId workspace, QuotaKind kind, SetQuotaRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SoftLimit is < 0 || request.HardLimit is < 0 || (request.SoftLimit is { } soft && request.HardLimit is { } hard && soft > hard))
        {
            return new ValidationError([new("softLimit", "Limits are 0 or more, and the soft limit is not above the hard one.")], QuotaErrorCodes.Invalid);
        }

        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var row = await context.Set<QuotaLimit>().SingleOrDefaultAsync(limit => limit.Kind == kind, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            if (request.SoftLimit is null && request.HardLimit is null)
            {
                if (row is not null)
                {
                    context.Remove(row);
                }
            }
            else if (row is null)
            {
                context.Add(new QuotaLimit(workspace, kind, request.SoftLimit, request.HardLimit, now));
            }
            else
            {
                row.Change(request.SoftLimit, request.HardLimit, now);
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>The limits in effect: the tenant's own, else the defaults of <see cref="TenantLimits"/>.</summary>
    public async Task<EffectiveQuota> EffectiveAsync(TenantId workspace, QuotaKind kind, CancellationToken cancellationToken)
    {
        QuotaLimit? own;
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            own = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<QuotaLimit>().AsNoTracking()
                .SingleOrDefaultAsync(limit => limit.Kind == kind, cancellationToken).ConfigureAwait(false);
        }

        var percent = await settings.GetAsync(QuotaSettings.SoftWarningPercent, null, cancellationToken).ConfigureAwait(false);
        if (own is not null)
        {
            return new EffectiveQuota(kind, own.SoftLimit ?? Share(own.HardLimit, percent), own.HardLimit, true);
        }

        var hardLimit = await limits.DefaultAsync(kind, cancellationToken).ConfigureAwait(false);
        return new EffectiveQuota(kind, Share(hardLimit, percent), hardLimit, false);
    }

    /// <summary>The current use: the month's counter, or what the module that keeps it measures.</summary>
    public async Task<long> UsedAsync(TenantId workspace, QuotaKind kind, CancellationToken cancellationToken)
    {
        if (_measures.FirstOrDefault(measure => measure.Kinds.Contains(kind)) is not { } found)
        {
            return 0;
        }

        using (WorkspaceScope.Begin(workspace))
        {
            return await found.MeasureAsync(workspace, kind, cancellationToken).ConfigureAwait(false);
        }
    }

    private static long? Share(long? hard, int percent) =>
        hard is { } limit ? (long)Math.Ceiling(limit * (percent / 100d)) : null;

    private static Error Exceeded(QuotaKind kind, long used, long hard) =>
        Error.RateLimited(QuotaErrorCodes.Exceeded, $"The tenant's limit of {Describe(kind)} is reached ({used.ToString(CultureInfo.InvariantCulture)} of {hard.ToString(CultureInfo.InvariantCulture)}): new work waits until an operator raises it or some is removed.")
            .WithMetadata("quota", QuotaKinds.Name(kind))
            .WithMetadata("used", used)
            .WithMetadata("limit", hard);

    private static string Describe(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => "storage",
        QuotaKind.Documents => "documents",
        QuotaKind.Chunks => "chunks",
        QuotaKind.Datasets => "datasets",
        QuotaKind.Memories => "memories",
        _ => "ingestion runs at once",
    };

    // A quota measured as a state warns once each time it reaches its soft limit: its warning is forgotten when it falls back.
    private async Task WarnOfStateAsync(TenantId workspace, EffectiveQuota quota, long used, long soft, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            if (used < soft)
            {
                await context.Set<QuotaCounter>().Where(counter => counter.Kind == quota.Kind && counter.PeriodStart == QuotaCounter.NoPeriod && counter.WarnedAt != null)
                    .ExecuteUpdateAsync(update => update.SetProperty(counter => counter.WarnedAt, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
                return;
            }

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO quota_usage (tenant_id, kind, period_start, used, updated_at) VALUES ({workspace.Value}, {StoredEnum.Name(quota.Kind)}, {QuotaCounter.NoPeriod}, 0, {now}) ON CONFLICT (tenant_id, kind, period_start) DO NOTHING",
                cancellationToken).ConfigureAwait(false);
            await WarnOnceAsync(context, workspace, quota, QuotaCounter.NoPeriod, used, soft, now, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // Only the first to mark the period's row warns: the update of a row not yet warned is the lock.
    private async Task WarnOnceAsync(PlatformDbContext context, TenantId workspace, EffectiveQuota quota, DateOnly period, long used, long soft, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var marked = await context.Database.ExecuteSqlAsync(
            $"UPDATE quota_usage SET warned_at = {now} WHERE tenant_id = {workspace.Value} AND kind = {StoredEnum.Name(quota.Kind)} AND period_start = {period} AND warned_at IS NULL",
            cancellationToken).ConfigureAwait(false);
        if (marked == 0)
        {
            return;
        }

        var warning = new QuotaWarningReached(workspace, QuotaKinds.Name(quota.Kind), used, soft, quota.HardLimit, period == QuotaCounter.NoPeriod ? null : period);
        context.Add(new OutboxMessage(
            new IdFactory(clock).NewGuid(),
            OutboxMessage.EventKind,
            QuotaWarningReached.EventType,
            destination: null,
            JsonSerializer.Serialize(warning, OutboxJson.Options),
            workspace,
            Activity.Current?.Id,
            $"quota:{workspace}:{quota.Kind}",
            now));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LogWarned(logger, workspace, quota.Kind, used, soft);
    }

    private bool HasDatabase()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<PersistenceOptions>() is not null;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Workspace {Workspace} reached the soft limit of its {Kind} quota: {Used} of {Soft}.")]
    private static partial void LogWarned(ILogger logger, TenantId workspace, QuotaKind kind, long used, long soft);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Workspace {Workspace} was refused new work by its {Kind} quota: {Used} of {Hard}.")]
    private static partial void LogRefused(ILogger logger, TenantId workspace, QuotaKind kind, long used, long hard);
}
