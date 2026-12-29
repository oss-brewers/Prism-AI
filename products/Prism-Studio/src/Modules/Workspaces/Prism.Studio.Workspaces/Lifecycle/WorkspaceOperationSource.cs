using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>A workspace's creation, deletion, suspension or resumption as an operation of <c>GET /operations/{id}</c> (L06, section 6), for its
/// members: its steps are the result, each with what the component reported.</summary>
public sealed class WorkspaceOperationSource(StudioDataSource source, IWorkspaceContext context) : IOperationSource
{
    /// <inheritdoc />
    public async ValueTask<OperationView?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        if (context.Role is null || context.IsKey)
        {
            return null;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT id, kind, state, steps, created_at, completed_at FROM prism_studio.workspace_operations WHERE workspace_id = @w AND id = @id");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("id", id);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var operation = WorkspaceLifecycle.ReadOperation(reader, workspace);
        var failed = operation.State == "failed" ? operation.Steps.LastOrDefault(s => s.Outcome == "failed") : null;
        return new OperationView(operation.Id, "workspace-" + operation.Kind, operation.State switch
        {
            "completed" => OperationStates.Succeeded,
            "failed" => OperationStates.Failed,
            _ => OperationStates.Running,
        }, operation.CreatedAt)
        {
            Result = new { steps = operation.Steps },
            Error = failed is null ? null : new OperationError(failed.Step, failed.Detail ?? "A step failed."),
            CompletedAt = operation.CompletedAt,
        };
    }
}
