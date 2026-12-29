using System.Globalization;
using Prism.Studio.Infrastructure.Health;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>The health page's provisioning check (design 09, section 2.5): the workspace's settings a component has not taken. A failed target is
/// degraded; a pending one is degraded once it has waited longer than <see cref="Patience"/>, since the saga normally applies it within seconds.</summary>
public sealed class ProvisioningHealth(StudioDataSource source, TimeProvider time) : ISystemHealthContributor
{
    /// <summary>The check's name.</summary>
    public const string Name = "provisioning";

    /// <summary>How long a pending target may wait before the page says so.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<HealthCheckView>> ReadAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT count(*) FILTER (WHERE state = 'failed'), count(*) FILTER (WHERE state = 'pending'), min(updated_at) FILTER (WHERE state <> 'applied')
              FROM prism_studio.workspace_provisioning WHERE workspace_id = @w
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var (failed, pending) = (reader.GetInt64(0), reader.GetInt64(1));
        DateTimeOffset? oldest = reader.IsDBNull(2) ? null : new DateTimeOffset(reader.GetDateTime(2), TimeSpan.Zero);
        var waited = oldest is { } since ? time.GetUtcNow() - since : TimeSpan.Zero;
        var view = (failed, pending) switch
        {
            ( > 0, _) => new HealthCheckView(Name, HealthState.Degraded, $"{Count(failed)} component(s) refused the workspace's settings; they are tried again."),
            (0, > 0) when waited > Patience => new HealthCheckView(Name, HealthState.Degraded, $"{Count(pending)} component(s) have not taken the workspace's settings yet."),
            (0, > 0) => new HealthCheckView(Name, HealthState.Healthy, $"{Count(pending)} component(s) are taking the workspace's latest settings."),
            _ => new HealthCheckView(Name, HealthState.Healthy, "Every component has the workspace's settings."),
        };
        return [view with { Value = failed + pending, At = oldest }];
    }

    private static string Count(long value) => value.ToString(CultureInfo.InvariantCulture);
}
