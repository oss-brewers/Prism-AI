using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Storage;
using Prism.Gateway.Storage;
using GatewayQuota = Prism.Gateway.QuotaKind;

namespace Prism.Agents.Tenancy;

/// <summary>The one quota Prism-Agents owns, on a tenant's runs in flight (design 09, section 3; TEN-6, NFR-SCL-3), as admission applies it. The
/// limit is the tenant's own (<see cref="ITenantStore.ReadQuotasAsync"/>), held to the deployment's ceiling (<see cref="Ceiling"/>), else the
/// deployment's <c>Prism:Agents:Quotas:DefaultConcurrentRuns</c>.
/// The run store takes the slot in the transaction that creates the run, with one conditional statement, so that two starts cannot both take
/// the last slot, and releases it when the run parks, is suspended or ends; the slot is the tenant's alone, so one tenant at its limit never
/// delays another's admission. Quotas on tokens and cost are Prism Gateway's (GWY-6): admission refuses a tenant that is already over one, before
/// a run exists (<see cref="CheckGatewayAsync"/>), and a run that exhausts one ends with <c>quota.exhausted</c> (the model chain's mapping).</summary>
internal sealed class ConcurrentRunQuota(ITenantStore tenants, IOptions<PrismAgentsOptions> options, TimeProvider time, IServiceProvider services, ILogger? logger = null)
{
    /// <summary>The name of the quota in a refusal and a warning.</summary>
    public const string Name = "concurrent_runs";

    private static readonly Meter Meter = new("Prism.Agents");
    private static readonly Counter<long> Warnings = Meter.CreateCounter<long>("prism.agents.quota.warnings", description: "Admissions that reached the warning share of a tenant's quota.");

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>The name of the meter of <c>prism.agents.quota.warnings</c>.</summary>
    public static string MeterName => Meter.Name;

    /// <summary>The tenant's limit on concurrent runs; none when neither the tenant nor the deployment sets one.</summary>
    public async ValueTask<int?> LimitAsync(TenantId tenant, CancellationToken ct)
    {
        var own = (await tenants.ReadQuotasAsync(tenant, ct)).FirstOrDefault(q => q.Kind == QuotaKind.ConcurrentRuns);
        return own is not null ? (int)Math.Min(Clamp(own.Limit, options.Value.Quotas), int.MaxValue) : options.Value.Quotas.DefaultConcurrentRuns;
    }

    /// <summary>The deployment's ceiling of a tenant's own limit on concurrent runs (WP-9.4, R-3): <c>Prism:Agents:Quotas:MaxConcurrentRuns</c>,
    /// else the default, so that a tenant can narrow the deployment's limit and never widen it (design 09, section 2); none when neither is set.</summary>
    public static int? Ceiling(QuotasOptions? quotas) => quotas?.MaxConcurrentRuns ?? quotas?.DefaultConcurrentRuns;

    /// <summary>A tenant's own limit as applied: the lower of it and the ceiling, so that a limit stored before the ceiling was lowered still
    /// cannot exceed it (narrowing on read).</summary>
    public static long Clamp(long own, QuotasOptions? quotas) => Ceiling(quotas) is { } ceiling ? Math.Min(own, ceiling) : own;

    /// <summary>The refusal of a start at the limit: <c>quota.exceeded</c>, with the quota, the limit and the use, to be retried at once when a
    /// run has ended.</summary>
    public static RunRefusedException Refusal(TenantId tenant, int used, int? limit) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.QuotaExceeded,
            $"The tenant '{tenant}' has {used} runs in flight, at its quota of {limit} concurrent runs. Retry when a run has ended.",
            retryAfter: TimeSpan.Zero,
            metadata: new Dictionary<string, object?> { ["quota"] = Name, ["limit"] = (long?)limit, ["used"] = used }));

    /// <summary>After an admission: a warning when it took the tenant's runs in flight to the warning share of its limit, once on the way up.</summary>
    public void Admitted(TenantId tenant, int active, int? limit)
    {
        if (limit is not { } max || max <= 0)
        {
            return;
        }

        var threshold = (int)Math.Ceiling(max * options.Value.Quotas.WarningFraction);
        if (active >= threshold && active - 1 < threshold)
        {
            Warnings.Add(1, new KeyValuePair<string, object?>("quota", Name));
            _logger.LogWarning("The tenant {Tenant} has {Active} of its {Limit} concurrent runs in flight.", tenant, active, max);
        }
    }

    /// <summary>Refuses a start when the tenant is already over a quota of Prism Gateway's, read from the gateway's quota store where the host has
    /// registered one. The gateway refuses at the first model call besides; a store that cannot be read leaves the decision to it.</summary>
    /// <exception cref="RunRefusedException"><c>quota.exceeded</c>, to be retried when the quota's period starts again.</exception>
    public async ValueTask CheckGatewayAsync(TenantId tenant, CancellationToken ct)
    {
        if (services.GetService<IQuotaStore>() is not { } store)
        {
            return;
        }

        var now = time.GetUtcNow();
        QuotaSnapshot snapshot;
        try
        {
            snapshot = await store.GetUsageAsync(tenant.Value, now, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "The gateway's quotas of the tenant {Tenant} could not be read; the gateway decides at the first model call.", tenant);
            return;
        }

        foreach (var kind in Enum.GetValues<GatewayQuota>())
        {
            if (snapshot.Limits.Get(kind) is { } limit && snapshot.Used(kind) >= limit)
            {
                var name = Wire(kind);
                var reset = Reset(kind, now);
                throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.QuotaExceeded,
                    $"The tenant '{tenant}' has used {snapshot.Used(kind).ToString(CultureInfo.InvariantCulture)} of its quota of {limit.ToString(CultureInfo.InvariantCulture)} ({name}). Retry after {reset:u}.",
                    retryAfter: reset - now,
                    metadata: new Dictionary<string, object?> { ["quota"] = name, ["limit"] = limit, ["used"] = snapshot.Used(kind), ["resets_at"] = reset }));
            }
        }
    }

    private static string Wire(GatewayQuota kind) => kind switch
    {
        GatewayQuota.TokensPerDay => "tokens_per_day",
        GatewayQuota.TokensPerMonth => "tokens_per_month",
        GatewayQuota.CostPerDay => "cost_per_day",
        _ => "cost_per_month",
    };

    // A period starts at midnight UTC for a daily quota and on the first of the month for a monthly one.
    private static DateTimeOffset Reset(GatewayQuota kind, DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        return kind is GatewayQuota.TokensPerDay or GatewayQuota.CostPerDay ? day.AddDays(1) : new DateTimeOffset(day.Year, day.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
    }
}
