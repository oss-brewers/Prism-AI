using Microsoft.Extensions.Logging;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Infrastructure.Tenancy;

/// <summary>The workspace that the current flow of work acts for: an ambient value, carried across awaits, that the data source writes into
/// every transaction as the tenant (L02, section 2). A scope of one workspace cannot open inside a scope of another; work crosses workspaces
/// only in a system scope, which <see cref="SystemScope"/> opens and records. Forked from Prism-RAG's <c>WorkspaceScope</c>, with the workspace
/// as the suite's tenant slug (ORIGIN.md).</summary>
public static class WorkspaceScope
{
    private static readonly AsyncLocal<Frame?> _current = new();

    // A span of Studio's started in a workspace's work carries the workspace as its tenant (L11, section 5): the first scope opened makes this
    // the telemetry's source of the ambient tenant.
    static WorkspaceScope() => Prism.Studio.Telemetry.StudioTelemetry.UseTenantSource(static () => _current.Value?.Workspace?.Value);

    /// <summary>The workspace of the innermost scope, or null outside every scope.</summary>
    public static WorkspaceId? CurrentWorkspace => _current.Value?.Workspace;

    /// <summary>The user of the innermost scope, when one is known.</summary>
    public static UserId? CurrentUser => _current.Value?.User;

    /// <summary>The user's role in the workspace, when one is known.</summary>
    public static WorkspaceRole? CurrentRole => _current.Value?.Role;

    /// <summary>True inside a system scope, which may read and write every workspace.</summary>
    public static bool IsSystem => _current.Value?.SystemReason is not null;

    /// <summary>Why the innermost system scope was opened.</summary>
    public static string? SystemReason => _current.Value?.SystemReason;

    /// <summary>Opens a scope of a workspace. Dispose it to close it, in the reverse order of opening.</summary>
    /// <exception cref="ArgumentException">The workspace is empty.</exception>
    /// <exception cref="InvalidOperationException">A scope of another workspace is open and no system scope is.</exception>
    public static IDisposable Begin(WorkspaceId workspace, UserId? user = null, WorkspaceRole? role = null)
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

    private sealed record Frame(WorkspaceId? Workspace, UserId? User, WorkspaceRole? Role, string? SystemReason, Frame? Parent);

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

/// <summary>Records each system scope that opens: who opened it, inside which workspace, and why (L02, section 2).</summary>
public interface ISystemScopeAuditor
{
    /// <summary>A system scope opened.</summary>
    void Opened(string reason, WorkspaceId? workspace, UserId? user, DateTimeOffset at);
}

/// <summary>The default auditor: a warning in the log. T4.8 sends the record to the audit trail as well.</summary>
public sealed partial class LoggingSystemScopeAuditor(ILogger<LoggingSystemScopeAuditor> logger) : ISystemScopeAuditor
{
    /// <inheritdoc />
    public void Opened(string reason, WorkspaceId? workspace, UserId? user, DateTimeOffset at) => LogOpened(logger, reason, workspace?.Value, user, at);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "System scope opened: {Reason} (inside workspace {Workspace}, user {User}, at {At})")]
    private static partial void LogOpened(ILogger logger, string reason, string? workspace, UserId? user, DateTimeOffset at);
}

/// <summary>Opens system scopes: <c>SystemScope.Begin(reason)</c>, the only way into one, which records the reason first.</summary>
public sealed class SystemScope(ISystemScopeAuditor auditor, TimeProvider timeProvider)
{
    /// <summary>Opens a system scope. Dispose it to close it.</summary>
    public IDisposable Begin(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        auditor.Opened(reason, WorkspaceScope.CurrentWorkspace, WorkspaceScope.CurrentUser, timeProvider.GetUtcNow());
        return WorkspaceScope.BeginSystem(reason);
    }
}
