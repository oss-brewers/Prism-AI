using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>
/// The ambient workspace of the work in progress. It flows with the execution context, across awaits, and is
/// opened once: by the resolution middleware for a request, by the job runner for a job. A scope may be
/// opened again for the same workspace, never for another: work never widens to another workspace by
/// accident. The only way across workspaces is <see cref="SystemScope"/>.
/// </summary>
public static class WorkspaceScope
{
    private static readonly AsyncLocal<Frame?> _current = new();

    /// <summary>The current workspace, or null outside a scope.</summary>
    public static TenantId? CurrentWorkspace => _current.Value?.Workspace;

    /// <summary>
    /// The tenant the current work's rows belong to: the workspace scope's, or the tenant of the knowledge scope that
    /// in-process work opens alone (C6.6, <c>KnowledgeScope.Begin</c>). The query filter, the stamp on save and the
    /// database session all read it, so the three agree.
    /// </summary>
    public static TenantId? CurrentTenant => CurrentWorkspace ?? KnowledgeScope.Current?.Tenant;

    /// <summary>The current subject, or null.</summary>
    public static string? CurrentUser => _current.Value?.User;

    /// <summary>The current user's role, or null.</summary>
    public static WorkspaceRole? CurrentRole => _current.Value?.Role;

    /// <summary>Whether the work runs in a system scope.</summary>
    public static bool IsSystem => _current.Value?.SystemReason is not null;

    /// <summary>Why the current system scope was opened, or null outside one.</summary>
    public static string? SystemReason => _current.Value?.SystemReason;

    /// <summary>
    /// Opens a scope for a workspace until the returned object is disposed. Inside a scope of the same workspace
    /// it may add a user or a role; inside a scope of another workspace it throws. Inside a system scope it
    /// narrows the work to the workspace.
    /// </summary>
    /// <exception cref="InvalidOperationException">A scope of another workspace is open.</exception>
    public static IDisposable Begin(TenantId workspace, string? user = null, WorkspaceRole? role = null)
    {
        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A workspace scope needs a workspace.", nameof(workspace));
        }

        var parent = _current.Value;
        if (parent is { SystemReason: null, Workspace: { } open } && open != workspace)
        {
            throw new InvalidOperationException(
                $"A scope of workspace {open} is open; a scope of workspace {workspace} cannot be opened inside it. Work crosses workspaces only in a system scope.");
        }

        var sameWorkspace = parent?.Workspace == workspace && parent.SystemReason is null;
        return Push(new Frame(workspace, user ?? (sameWorkspace ? parent!.User : null), role ?? (sameWorkspace ? parent!.Role : null), SystemReason: null, parent));
    }

    /// <summary>Opens a system scope. Only <see cref="SystemScope"/> calls it, after it has audited the reason.</summary>
    internal static IDisposable BeginSystem(string reason)
    {
        var parent = _current.Value;
        return Push(new Frame(parent?.Workspace, parent?.User, parent?.Role, reason, parent));
    }

    private static Scope Push(Frame frame)
    {
        _current.Value = frame;
        return new Scope(frame);
    }

    private sealed record Frame(TenantId? Workspace, string? User, WorkspaceRole? Role, string? SystemReason, Frame? Parent);

    private sealed class Scope(Frame frame) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (!ReferenceEquals(_current.Value, frame))
            {
                throw new InvalidOperationException("Workspace scopes must be disposed in the reverse order of their opening.");
            }

            _disposed = true;
            _current.Value = frame.Parent;
        }
    }
}

/// <summary>
/// The context of the current work, read from the ambient <see cref="WorkspaceScope"/>, and from the ambient
/// <see cref="KnowledgeScope"/> of in-process work: the knowledge side's <see cref="IKnowledgeContext"/> (C1.1), and the
/// platform's workspace context, which the modules that leave read until the Identity module takes it over (C1.3).
/// </summary>
public sealed class WorkspaceContext : IKnowledgeContext, PrismRag.Abstractions.Access.IWorkspaceContext
{
    /// <inheritdoc cref="IKnowledgeContext.Current" />
    public TenantId? Current => WorkspaceScope.CurrentTenant;

    /// <inheritdoc cref="IKnowledgeContext.User" />
    public string? User => WorkspaceScope.CurrentUser ?? (KnowledgeScope.Current is { Kind: not PrincipalKind.System } principal ? principal.Subject : null);

    /// <summary>
    /// The caller's role in the current tenant: the request's, or for in-process work that opened only a knowledge scope
    /// (C6.6, <c>KnowledgeScope.Begin</c>), the role its principal's permissions give, as the principal middleware gives it.
    /// </summary>
    public WorkspaceRole? Role => WorkspaceScope.CurrentRole
        ?? (KnowledgeScope.Current is { Kind: not PrincipalKind.System } principal ? RagPermissions.RoleOf(principal.Permissions) : null);

    /// <inheritdoc cref="IKnowledgeContext.IsSystem" />
    public bool IsSystem => WorkspaceScope.IsSystem || KnowledgeScope.SystemReason is not null;

    /// <inheritdoc />
    /// <remarks>
    /// The innermost knowledge scope's principal: the request's, which the Access module opens from the credential (C6.2),
    /// or a job's. A system scope of the workspace opened inside a request's knowledge scope acts as the system.
    /// </remarks>
    public KnowledgePrincipal? Principal =>
        WorkspaceScope.IsSystem && KnowledgeScope.SystemReason is null && Current is { } systemTenant
            ? KnowledgePrincipal.System(systemTenant, WorkspaceScope.SystemReason ?? "system")
            : KnowledgeScope.Current
              ?? (Current is { } tenant
                  ? new KnowledgePrincipal(tenant, IsSystem ? "system" : User ?? "anonymous", IsSystem ? PrincipalKind.System : PrincipalKind.User)
                  : null);
}

/// <summary>Records that a system scope was opened. The Platform module writes it to the audit log (WP-1.11).</summary>
public interface ISystemScopeAuditor
{
    /// <summary>Records the opening of a system scope and its reason.</summary>
    void Opened(string reason, TenantId? workspace, string? user, DateTimeOffset at);
}

/// <summary>Writes the opening of a system scope to the log, until the audit log exists.</summary>
/// <param name="logger">Where the record goes.</param>
public sealed partial class LoggingSystemScopeAuditor(ILogger<LoggingSystemScopeAuditor> logger) : ISystemScopeAuditor
{
    /// <inheritdoc />
    public void Opened(string reason, TenantId? workspace, string? user, DateTimeOffset at) => LogOpened(logger, reason, workspace, user, at);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "System scope opened: {Reason} (inside workspace {Workspace}, user {User}, at {At})")]
    private static partial void LogOpened(ILogger logger, string reason, TenantId? workspace, string? user, DateTimeOffset at);
}

/// <summary>
/// Opens the one kind of scope that may cross workspaces: for platform administration and schedulers. Every
/// opening is audited with its reason. It is forbidden in endpoints and request handlers, which an
/// architecture test checks (design document 02, section 7). Inside it, a query still sees one workspace
/// unless it says <c>AcrossWorkspaces()</c>, and the database admits every workspace's rows.
/// </summary>
/// <param name="auditor">Records each opening.</param>
/// <param name="timeProvider">Where the time of the record comes from.</param>
public sealed class SystemScope(ISystemScopeAuditor auditor, TimeProvider timeProvider)
{
    /// <summary>Opens a system scope until the returned object is disposed.</summary>
    /// <param name="reason">Why the work must cross workspaces; it goes into the audit record.</param>
    public IDisposable Begin(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        auditor.Opened(reason, WorkspaceScope.CurrentWorkspace, WorkspaceScope.CurrentUser, timeProvider.GetUtcNow());
        return WorkspaceScope.BeginSystem(reason);
    }
}
