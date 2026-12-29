namespace Prism.Studio.Workspaces;

/// <summary>Told by another module that something a component's settings are made from has changed (L06, section 5): the catalogue's sandbox
/// profiles, MCP servers, context bindings. The targets' wanted versions rise and the change is applied, in the request where the planes are in
/// process and otherwise by the saga's job.</summary>
public interface IProjectionNotifier
{
    /// <summary>The targets of a workspace whose desired settings changed: <c>agents</c>, <c>agents-approvals</c>, <c>workflow</c>.</summary>
    Task ChangedAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct);
}
