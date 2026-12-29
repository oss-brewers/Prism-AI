using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>Raises the wanted versions of the targets another module's change affects, in a transaction of their own after that change committed, and
/// applies them as a policy change is applied. The design raises them in the change's own transaction: a module that owns the change cannot share
/// the Workspaces module's transaction, so a crash between the two leaves the targets as they were until their next change. The triggers are resolved at
/// the call, not at construction: the in-process trigger reaches the saga, whose projector reads the catalogue's ceiling, whose services hold this
/// notifier.</summary>
public sealed class ProjectionNotifier(StudioDataSource source, ProjectionVersions versions, IServiceProvider services) : IProjectionNotifier
{
    /// <inheritdoc />
    public async Task ChangedAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targets);
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await versions.BumpAsync(tx, workspace, targets, ct);
            await tx.CommitAsync(ct);
        }

        foreach (var trigger in services.GetServices<IProjectionTrigger>())
        {
            await trigger.ApplyAsync(workspace, targets, ct);
        }
    }
}
