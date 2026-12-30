using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Planes;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The auditor of a design part that runs apart from the runtime (L06, section 9): Prism-Agents has no route that takes audit records,
/// so each record is written to <c>audit_outbox</c>, and the runtime host delivers it.</summary>
public sealed class OutboxAuditor(StudioDataSource source, TimeProvider time) : IStudioAuditor
{
    /// <summary>The form of a stored record.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var tx = workspace is { } ws ? await source.BeginForAsync(ws, ct) : await source.BeginInfrastructureAsync(ct);
        await using var insert = tx.Command("INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at) VALUES (@w, @entry, @at)");
        insert.Parameters.AddWithValue("w", (object?)workspace?.Value ?? DBNull.Value);
        insert.Parameters.Add(new Npgsql.NpgsqlParameter("entry", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(entry, Json) });
        insert.Parameters.AddWithValue("at", time.GetUtcNow());
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}

/// <summary>Delivers the audit outbox (job <c>audit-delivery</c>, in the runtime host, under a lease): records in order of writing, each workspace's
/// in its order, each marked delivered only after the agent plane's writer returned; a record whose delivery failed stops its workspace's queue
/// until it succeeds, so that the chain is never written out of order.</summary>
public sealed partial class AuditDelivery(StudioDataSource source, IAgentPlane agents, TimeProvider time, ILogger<AuditDelivery> logger)
{
    /// <summary>Delivers one batch; the number delivered.</summary>
    public async Task<int> RunOnceAsync(int limit, CancellationToken ct)
    {
        var pending = new List<(long Id, string? Workspace, AuditEntry Entry)>();
        await using (var tx = await source.BeginInfrastructureAsync(ct))
        {
            await using var read = tx.Command("SELECT id, workspace_id, entry FROM prism_studio.audit_outbox WHERE delivered_at IS NULL ORDER BY id LIMIT @limit");
            read.Parameters.AddWithValue("limit", limit);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                pending.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                    JsonSerializer.Deserialize<AuditEntry>(reader.GetString(2), OutboxAuditor.Json)!));
            }
        }

        var delivered = 0;
        var stopped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, workspace, entry) in pending)
        {
            var chain = workspace ?? "$system";
            if (stopped.Contains(chain))
            {
                continue;
            }

            try
            {
                await agents.WriteAuditAsync(workspace is null ? null : new WorkspaceId(workspace), entry, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                stopped.Add(chain);
                LogFailed(logger, id, exception.GetType().Name);
                await MarkAsync(id, error: exception.GetType().Name + ": " + exception.Message, ct);
                continue;
            }

            await MarkAsync(id, error: null, ct);
            delivered++;
        }

        return delivered;
    }

    private async Task MarkAsync(long id, string? error, CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var mark = tx.Command(error is null
            ? "UPDATE prism_studio.audit_outbox SET delivered_at = @now, last_error = NULL WHERE id = @id"
            : "UPDATE prism_studio.audit_outbox SET attempts = attempts + 1, last_error = left(@error, 1000) WHERE id = @id");
        mark.Parameters.AddWithValue("id", id);
        mark.Parameters.AddWithValue("now", time.GetUtcNow());
        mark.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        await mark.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The audit record {Id} could not be delivered ({Error}); its chain waits and it is retried.")]
    private static partial void LogFailed(ILogger logger, long id, string error);
}

/// <summary>Runs <see cref="AuditDelivery"/> every second under the lease <c>audit-delivery</c>.</summary>
public sealed partial class AuditDeliveryService(ILeaseStore leases, AuditDelivery delivery, TimeProvider time, ILogger<AuditDeliveryService> logger) : BackgroundService
{
    /// <summary>The lease.</summary>
    public const string Lease = "audit-delivery";

    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(Lease, _holder, TimeSpan.FromSeconds(30), stoppingToken))
                {
                    await delivery.RunOnceAsync(500, stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the audit delivery failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}

/// <summary>The health page's check of the audit outbox (L11, section 4): records a design part wrote that the agent plane has not yet received.
/// Across the deployment, since one delivery serves every workspace; degraded once the oldest has waited longer than a minute.</summary>
public sealed class AuditOutboxHealth(StudioDataSource source, TimeProvider time) : Infrastructure.Health.ISystemHealthContributor, Infrastructure.Health.IDeploymentHealthContributor
{
    /// <summary>The check's name.</summary>
    public const string Name = "audit-outbox";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> ReadAsync(WorkspaceId workspace, CancellationToken ct) => ReadDeploymentAsync(ct);

    // The operator's health page reads the same check: it is the deployment's, whichever workspace asks.
    ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> Infrastructure.Health.IDeploymentHealthContributor.ReadAsync(CancellationToken ct) => ReadDeploymentAsync(ct);

    private async ValueTask<IReadOnlyList<Infrastructure.Health.HealthCheckView>> ReadDeploymentAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var read = tx.Command("SELECT count(*), min(created_at) FROM prism_studio.audit_outbox WHERE delivered_at IS NULL");
        await using var reader = await read.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var depth = reader.GetInt64(0);
        DateTimeOffset? oldest = reader.IsDBNull(1) ? null : new DateTimeOffset(reader.GetDateTime(1), TimeSpan.Zero);
        var late = oldest is { } since && time.GetUtcNow() - since > TimeSpan.FromMinutes(1);
        var summary = depth == 0
            ? "Every audit record has reached the audit trail."
            : $"{depth.ToString(System.Globalization.CultureInfo.InvariantCulture)} audit record(s) wait to reach the audit trail.";
        return [new Infrastructure.Health.HealthCheckView(Name, late ? Infrastructure.Health.HealthState.Degraded : Infrastructure.Health.HealthState.Healthy, summary)
        {
            Value = depth,
            At = oldest,
        }];
    }
}
