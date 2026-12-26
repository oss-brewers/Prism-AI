using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// A test host's workspace context seen as the knowledge side's context (C1.1), so that a fake registered under the
/// platform's interface also serves the knowledge modules.
/// </summary>
/// <param name="workspace">The workspace context.</param>
public sealed class WorkspaceKnowledgeContext(IWorkspaceContext workspace) : IKnowledgeContext
{
    /// <inheritdoc />
    public WorkspaceId? Current => workspace.Current;

    /// <inheritdoc />
    public UserId? User => workspace.User;

    /// <inheritdoc />
    public bool IsSystem => workspace.IsSystem;

    /// <inheritdoc />
    public KnowledgePrincipal? Principal => workspace.Current is { } tenant
        ? new KnowledgePrincipal(tenant, workspace.IsSystem ? "system" : workspace.User?.ToString() ?? "anonymous", workspace.IsSystem ? PrincipalKind.System : PrincipalKind.User)
        : null;
}
