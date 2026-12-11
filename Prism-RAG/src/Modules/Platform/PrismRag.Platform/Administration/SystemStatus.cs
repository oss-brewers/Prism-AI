using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Endpoints;
using PrismRag.Platform.Infrastructure;
using AbstractHealthState = PrismRag.Abstractions.Operations.HealthState;
using HealthReport = PrismRag.Abstractions.Operations.HealthReport;

namespace PrismRag.Platform.Administration;

/// <summary>A row of <c>host_heartbeats</c>: what a host last said about itself (design document 02, section 4).</summary>
internal sealed class HostHeartbeatRow
{
    public string HostId { get; private set; } = string.Empty;

    public string Kind { get; private set; } = string.Empty;

    public List<string> Roles { get; private set; } = [];

    public string Version { get; private set; } = string.Empty;

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>What the host counts of itself, as JSON text: the queues it serves, with their concurrency.</summary>
    public string Stats { get; private set; } = "{}";
}

[EntityConfigurationFor(typeof(PlatformDbContext))]
internal sealed class HostHeartbeatConfiguration : IEntityTypeConfiguration<HostHeartbeatRow>
{
    public void Configure(EntityTypeBuilder<HostHeartbeatRow> builder)
    {
        builder.ToTable(HostHeartbeats.Table);
        builder.HasKey(row => row.HostId);
        builder.Property(row => row.HostId).HasMaxLength(200);
        builder.Property(row => row.Kind).HasMaxLength(20);
        builder.Property(row => row.Version).HasMaxLength(100);
        builder.Property(row => row.Stats).HasColumnType("jsonb");
        builder.HasIndex(row => row.LastSeenAt);
    }
}

/// <summary>What a heartbeat's statistics hold.</summary>
/// <param name="Queues">The queues the host serves, with how many jobs of each it runs at once.</param>
internal sealed record HeartbeatStats(IReadOnlyDictionary<string, int> Queues);

/// <summary>The table of the hosts' heartbeats and its rules.</summary>
internal static class HostHeartbeats
{
    public const string Table = "host_heartbeats";

    /// <summary>A host not heard from for longer than this is shown missing (FR-ADM-002: within 30 seconds).</summary>
    public static readonly TimeSpan MissingAfter = TimeSpan.FromSeconds(30);

    /// <summary>A host not heard from for longer than this is forgotten.</summary>
    public static readonly TimeSpan ForgottenAfter = TimeSpan.FromDays(1);
}

/// <summary>
/// Writes each heartbeat of this host to <c>host_heartbeats</c>: one row per host, its start kept, its last time seen
/// and its queues brought up to date, and the rows of hosts not heard from for a day removed.
/// </summary>
internal sealed partial class PostgresHostHeartbeatWriter(IServiceProvider services, IServiceScopeFactory scopes, ILogger<PostgresHostHeartbeatWriter> logger) : IHostHeartbeatWriter
{
    private const string Upsert = $"""
        INSERT INTO {HostHeartbeats.Table} (host_id, kind, roles, version, started_at, last_seen_at, stats)
        VALUES (@host, @kind, @roles, @version, @at, @at, @stats::jsonb)
        ON CONFLICT (host_id) DO UPDATE SET kind = EXCLUDED.kind, roles = EXCLUDED.roles, version = EXCLUDED.version, last_seen_at = EXCLUDED.last_seen_at, stats = EXCLUDED.stats;
        DELETE FROM {HostHeartbeats.Table} WHERE last_seen_at < @forgotten;
        """;

    public async Task WriteAsync(HostHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        var metrics = services.GetService<JobMetrics>();
        var queues = (services.GetService<JobWorkerOptions>()?.Queues ?? [])
            .ToDictionary(queue => queue.Key, queue => metrics?.Concurrency.TryGetValue(queue.Key, out var now) == true ? now : queue.Value.Concurrency, StringComparer.Ordinal);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await context.Database.ExecuteSqlRawAsync(
                Upsert,
                [
                    new NpgsqlParameter("host", heartbeat.HostId),
                    new NpgsqlParameter("kind", heartbeat.Kind == HostKind.Api ? "api" : "worker"),
                    new NpgsqlParameter("roles", heartbeat.Roles.ToArray()),
                    new NpgsqlParameter("version", heartbeat.Version),
                    new NpgsqlParameter("at", heartbeat.At),
                    new NpgsqlParameter("stats", JsonSerializer.Serialize(new HeartbeatStats(queues), JsonSerializerOptions.Web)),
                    new NpgsqlParameter("forgotten", heartbeat.At - HostHeartbeats.ForgottenAfter),
                ],
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            // A heartbeat that cannot be written is the next one's to write; the host carries on.
            LogUnwritten(logger, exception);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The heartbeat of this host could not be written; the next one tries again")]
    private static partial void LogUnwritten(ILogger logger, Exception exception);
}

/// <summary>The system status (FR-ADM-002), as <c>GET /api/v1/admin/status</c> answers it.</summary>
/// <param name="At">When it was taken.</param>
/// <param name="State">The worst of what follows: <c>healthy</c>, <c>degraded</c> or <c>unhealthy</c>.</param>
/// <param name="Dependencies">The health of the database and of each infrastructure provider.</param>
/// <param name="Hosts">The hosts heard from in the last day, with their roles, version and heartbeat.</param>
/// <param name="Queues">The depth, age and dead letters of every queue a host heard from in the last day serves, its workers missing or not.</param>
/// <param name="Active">The work in flight: the jobs held by workers, and what each module counts.</param>
/// <param name="Providers">The model provider instances whose circuit changed state on this host.</param>
internal sealed record SystemStatusResponse(
    DateTimeOffset At,
    string State,
    IReadOnlyList<DependencyStatus> Dependencies,
    IReadOnlyList<HostStatus> Hosts,
    IReadOnlyList<QueueStatus> Queues,
    IReadOnlyList<ActiveWorkStatus> Active,
    IReadOnlyList<ProviderHealthResponse> Providers);

/// <summary>The health of one dependency.</summary>
/// <param name="Name">What it is: <c>database</c>, or an infrastructure port such as <c>SearchIndex</c>.</param>
/// <param name="Provider">The plugin that serves the port; none for the database.</param>
/// <param name="State"><c>healthy</c>, <c>degraded</c>, <c>unhealthy</c>, or <c>unknown</c> for a provider without a health check.</param>
/// <param name="Description">What its check said, when it was not healthy.</param>
/// <param name="DurationMilliseconds">How long the check took.</param>
internal sealed record DependencyStatus(string Name, string? Provider, string State, string? Description, double DurationMilliseconds);

/// <summary>One host.</summary>
/// <param name="HostId">The host's id: its machine and process.</param>
/// <param name="Kind"><c>api</c> or <c>worker</c>.</param>
/// <param name="Roles">The roles it runs.</param>
/// <param name="Version">The version of its build.</param>
/// <param name="StartedAt">When it first reported.</param>
/// <param name="LastSeenAt">Its last heartbeat.</param>
/// <param name="State"><c>running</c>, or <c>missing</c> once no heartbeat came for 30 seconds.</param>
/// <param name="Queues">The queues it serves, with how many jobs of each it runs at once.</param>
internal sealed record HostStatus(string HostId, string Kind, IReadOnlyList<string> Roles, string Version, DateTimeOffset StartedAt, DateTimeOffset LastSeenAt, string State, IReadOnlyDictionary<string, int> Queues);

/// <summary>One queue.</summary>
/// <param name="Queue">Its name.</param>
/// <param name="Ready">Jobs that can be leased now: its depth.</param>
/// <param name="Leased">Jobs workers hold now.</param>
/// <param name="Delayed">Jobs waiting for a later time.</param>
/// <param name="DeadLettered">Jobs set aside.</param>
/// <param name="OldestReadySeconds">How long the oldest ready job has waited, in seconds: its age.</param>
/// <param name="Error">Why the queue's figures could not be read, when they could not.</param>
internal sealed record QueueStatus(string Queue, long Ready, long Leased, long Delayed, long DeadLettered, double? OldestReadySeconds, string? Error);

/// <summary>Work in flight of one kind, in one state.</summary>
/// <param name="Kind">The kind, such as <c>jobs</c> or <c>runs.agent</c>.</param>
/// <param name="State">The state, such as <c>leased</c> or <c>running</c>.</param>
/// <param name="Count">How many.</param>
internal sealed record ActiveWorkStatus(string Kind, string State, long Count);

/// <summary>Checks the dependencies of the deployment from this host.</summary>
internal interface IDependencyHealth
{
    Task<IReadOnlyList<DependencyStatus>> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The database, with a query, and the provider of each infrastructure port the deployment selected, with the health
/// checks of its plugin, each within five seconds. The plugin's health in the registry is brought up to date, so the
/// plugin inventory shows the same.
/// </summary>
internal sealed class DependencyHealth(IServiceProvider services, PluginRegistry registry, PortSelectionOptions selection, TimeProvider timeProvider) : IDependencyHealth
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<DependencyStatus>> CheckAsync(CancellationToken cancellationToken)
    {
        var list = new List<DependencyStatus>();
        if (services.GetService<PersistenceOptions>() is not null)
        {
            list.Add(await DatabaseAsync(cancellationToken).ConfigureAwait(false));
        }

        foreach (var port in PortId.Infrastructure)
        {
            if (selection.ProviderFor(port) is not { } key || registry.FindProvider(port, key) is not { } provider)
            {
                continue;
            }

            list.Add(await PluginAsync(port, provider.PluginId, cancellationToken).ConfigureAwait(false));
        }

        return list;
    }

    private async Task<DependencyStatus> DatabaseAsync(CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token).ConfigureAwait(false);
            return new DependencyStatus("database", null, "healthy", null, Elapsed(started));
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new DependencyStatus("database", null, "unhealthy", exception is OperationCanceledException ? "The database did not answer within five seconds." : exception.Message, Elapsed(started));
        }
    }

    private async Task<DependencyStatus> PluginAsync(PortId port, string pluginId, CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        var checks = registry.HealthChecks.Where(check => check.PluginId == pluginId).ToArray();
        if (checks.Length == 0)
        {
            return new DependencyStatus(port.Value, pluginId, "unknown", "The plugin has no health check.", Elapsed(started));
        }

        HealthReport worst = HealthReport.Healthy;
        foreach (var check in checks)
        {
            var report = await RunAsync(check, cancellationToken).ConfigureAwait(false);
            if (report.State > worst.State)
            {
                worst = report;
            }
        }

        registry.ReportHealth(pluginId, worst, timeProvider.GetUtcNow());
        return new DependencyStatus(port.Value, pluginId, StateName(worst.State), worst.State == AbstractHealthState.Healthy ? null : worst.Description, Elapsed(started));
    }

    private async Task<HealthReport> RunAsync(PluginHealthCheck check, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var instance = (IHealthCheck)services.GetRequiredService(check.CheckType);
            var context = new HealthCheckContext { Registration = new HealthCheckRegistration(check.Name, instance, HealthStatus.Unhealthy, tags: null) };
            var result = await instance.CheckHealthAsync(context, timeout.Token).ConfigureAwait(false);
            return result.Status switch
            {
                HealthStatus.Healthy => HealthReport.Healthy,
                HealthStatus.Degraded => HealthReport.Degraded(result.Description ?? "The health check reported a degraded service."),
                _ => HealthReport.Unhealthy(result.Description ?? result.Exception?.Message ?? "The health check failed."),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthReport.Unhealthy($"The health check {check.Name} did not answer within five seconds.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A health check that throws failed; what it threw is the description.
            return HealthReport.Unhealthy($"The health check threw {exception.GetType().Name}: {exception.Message}");
        }
    }

    private double Elapsed(long started) => Math.Round(timeProvider.GetElapsedTime(started).TotalMilliseconds, 1);

    internal static string StateName(AbstractHealthState state) => state switch
    {
        AbstractHealthState.Healthy => "healthy",
        AbstractHealthState.Degraded => "degraded",
        _ => "unhealthy",
    };
}

/// <summary>
/// Puts the system status together (FR-ADM-002): the dependencies' health, the hosts from their heartbeats (a host not
/// heard from for 30 seconds is missing), the depth and age of every queue a running host serves, the jobs and runs in
/// flight, and the providers' circuits.
/// </summary>
internal sealed class SystemStatusService(
    IServiceProvider services,
    IDependencyHealth dependencies,
    IEnumerable<IActiveWorkCounter> counters,
    TimeProvider timeProvider)
{
    public async Task<SystemStatusResponse> GetAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var checks = await dependencies.CheckAsync(cancellationToken).ConfigureAwait(false);
        var hosts = await HostsAsync(now, cancellationToken).ConfigureAwait(false);
        var queues = await QueuesAsync(hosts, cancellationToken).ConfigureAwait(false);
        var active = new List<ActiveWorkStatus> { new("jobs", "leased", queues.Sum(queue => queue.Leased)) };
        foreach (var counter in counters)
        {
            foreach (var count in await counter.CountAsync(cancellationToken).ConfigureAwait(false))
            {
                active.Add(new ActiveWorkStatus(count.Kind, count.State, count.Count));
            }
        }

        var providers = SystemEndpoints.GetProviders(services);
        var state = checks.Any(check => check.State == "unhealthy") ? "unhealthy"
            : checks.Any(check => check.State == "degraded") || hosts.Any(host => host.State == "missing") || queues.Any(queue => queue.Error is not null) || providers.Any(provider => provider.State != "closed")
                ? "degraded"
                : "healthy";
        return new SystemStatusResponse(now, state, checks, hosts, queues, active, providers);
    }

    private async Task<IReadOnlyList<HostStatus>> HostsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (services.GetService<PersistenceOptions>() is null)
        {
            return [];
        }

        await using var scope = services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().HostHeartbeats.AsNoTracking()
            .Where(row => row.LastSeenAt >= now - HostHeartbeats.ForgottenAfter)
            .OrderBy(row => row.Kind).ThenBy(row => row.HostId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => new HostStatus(
            row.HostId,
            row.Kind,
            row.Roles,
            row.Version,
            row.StartedAt,
            row.LastSeenAt,
            now - row.LastSeenAt > HostHeartbeats.MissingAfter ? "missing" : "running",
            JsonSerializer.Deserialize<HeartbeatStats>(row.Stats, JsonSerializerOptions.Web)?.Queues ?? new Dictionary<string, int>()))];
    }

    // Every queue a host heard from in the last day serves, running or missing, and this host's own: a queue whose workers
    // have all stopped is the one whose depth and age an operator must see (journey J7).
    private async Task<IReadOnlyList<QueueStatus>> QueuesAsync(IReadOnlyList<HostStatus> hosts, CancellationToken cancellationToken)
    {
        var names = hosts.SelectMany(host => host.Queues.Keys)
            .Concat(services.GetService<JobWorkerOptions>() is { } own ? own.Queues.Keys : [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0 || SelectedQueue(services) is not { } queue)
        {
            return [];
        }

        var list = new List<QueueStatus>();
        foreach (var name in names)
        {
            try
            {
                var stats = await queue.GetStatsAsync(name, cancellationToken).ConfigureAwait(false);
                list.Add(new QueueStatus(name, stats.Ready, stats.Leased, stats.Delayed, stats.DeadLettered, stats.OldestReadyAge is { } age ? Math.Round(age.TotalSeconds, 1) : null, null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                list.Add(new QueueStatus(name, 0, 0, 0, 0, null, exception.Message));
            }
        }

        return list;
    }

    /// <summary>The deployment's job queue, or none when no provider is selected.</summary>
    internal static IJobQueue? SelectedQueue(IServiceProvider services) =>
        services.GetService<PortResolver<IJobQueue>>() is { } resolver
            ? resolver.TryResolve(out var queue) ? queue : null
            : services.GetService<IJobQueue>();
}
