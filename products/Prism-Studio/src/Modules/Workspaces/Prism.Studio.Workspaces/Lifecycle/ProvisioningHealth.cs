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

/// <summary>The operator's health page's provisioning check (<c>GET /api/v1/admin/health</c>; L11, section 4): each workspace's own
/// <see cref="ProvisioningHealth"/>, summed over the deployment. It counts the workspaces with settings a component has refused, or has not
/// taken for longer than <see cref="ProvisioningHealth.Patience"/>, and names the first few, longest-waiting first, so that an operator who
/// belongs to none of them knows which to open. A workspace being deleted is not counted. It reads across workspaces, in a system scope that
/// is recorded.</summary>
public sealed class DeploymentProvisioningHealth(StudioDataSource source, Infrastructure.Tenancy.SystemScope system, TimeProvider time) : IDeploymentHealthContributor
{
    /// <summary>The check's name: not <c>provisioning</c>, which is one workspace's.</summary>
    public const string Name = "workspace-provisioning";

    /// <summary>How many workspaces the summary names.</summary>
    public const int Named = 3;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<HealthCheckView>> ReadAsync(CancellationToken ct)
    {
        long workspaces = 0, refused = 0;
        DateTimeOffset? oldest = null;
        var names = new List<string>();
        using (system.Begin("operator.health"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT p.workspace_id, count(*) FILTER (WHERE p.state = 'failed'), min(p.updated_at)
                  FROM prism_studio.workspace_provisioning p JOIN prism_studio.workspaces w ON w.id = p.workspace_id
                 WHERE w.state <> 'deleting' AND (p.state = 'failed' OR (p.state = 'pending' AND p.updated_at < @patient))
                 GROUP BY p.workspace_id
                 ORDER BY min(p.updated_at), p.workspace_id
                """);
            read.Parameters.AddWithValue("patient", time.GetUtcNow() - ProvisioningHealth.Patience);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                workspaces++;
                refused += reader.GetInt64(1) > 0 ? 1 : 0;
                oldest ??= new DateTimeOffset(reader.GetDateTime(2), TimeSpan.Zero);
                if (names.Count < Named)
                {
                    names.Add(reader.GetString(0));
                }
            }
        }

        if (workspaces == 0)
        {
            return [new HealthCheckView(Name, HealthState.Healthy, "Every component has every workspace's settings.") { Value = 0 }];
        }

        var more = workspaces - names.Count;
        var summary = $"{Count(workspaces)} workspace(s) have settings a component has refused or not yet taken ({Count(refused)} refused): "
                      + string.Join(", ", names) + (more > 0 ? $" and {Count(more)} more." : ".");
        return [new HealthCheckView(Name, HealthState.Degraded, summary) { Value = workspaces, At = oldest }];
    }

    private static string Count(long value) => value.ToString(CultureInfo.InvariantCulture);
}
