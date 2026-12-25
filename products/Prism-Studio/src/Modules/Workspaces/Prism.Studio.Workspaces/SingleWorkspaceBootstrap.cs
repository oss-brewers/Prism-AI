using Microsoft.Extensions.Hosting;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces;

/// <summary>In single mode, makes sure the one workspace exists and is active, with the implicit owner as its member, before the host serves
/// a request. Idempotent: a second start changes nothing.</summary>
public sealed class SingleWorkspaceBootstrap(StudioTenancyOptions tenancy, StudioDataSource source, SystemScope system, TimeProvider time) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (tenancy.Mode != TenancyMode.Single || tenancy.SingleWorkspace is not { } workspace)
        {
            return;
        }

        using var scope = system.Begin("single tenancy: the bootstrap workspace");
        await using var tx = await source.BeginAsync(cancellationToken);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at)
            VALUES (@id, @id, 'active', @owner, @now, @now) ON CONFLICT (id) DO NOTHING;
            INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at)
            VALUES (@id, @owner, 'owner', @now) ON CONFLICT DO NOTHING;
            """))
        {
            insert.Parameters.AddWithValue("id", workspace.Value);
            insert.Parameters.AddWithValue("owner", StudioTenancyOptions.ImplicitOwnerId);
            insert.Parameters.AddWithValue("now", time.GetUtcNow());
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
