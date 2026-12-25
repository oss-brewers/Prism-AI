using Prism.Studio.Planes;

namespace Prism.Studio.Infrastructure.Audit;

/// <summary>Writes Studio's audit records into the deployment's one audit trail (L08, section 7): in process through
/// <see cref="IAgentPlane.WriteAuditAsync"/>. A record never holds content or a secret's value: a hash, a count, a name.</summary>
public interface IStudioAuditor
{
    /// <summary>Writes a record into the chain of <paramref name="workspace"/>, or into the system chain when it is null.</summary>
    ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct);
}

/// <summary>The auditor of a process that holds the agent plane: each record is written through it, in order.</summary>
public sealed class PlaneAuditor(IAgentPlane agents) : IStudioAuditor
{
    /// <inheritdoc />
    public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct) => agents.WriteAuditAsync(workspace, entry, ct);
}

/// <summary>The auditor of a process that has neither the agent plane nor, until T4.8, the audit outbox: records are dropped.</summary>
public sealed class NullStudioAuditor : IStudioAuditor
{
    /// <summary>The one instance.</summary>
    public static NullStudioAuditor Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>The kinds of actor of Studio's records.</summary>
public static class AuditActors
{
    /// <summary>A person.</summary>
    public const string User = "user";

    /// <summary>A key.</summary>
    public const string Key = "key";

    /// <summary>Studio itself: the saga, the scheduler, retention.</summary>
    public const string System = "system";

    /// <summary>The actor of a principal: its kind and its subject.</summary>
    public static (string Kind, string Id) Of(Principal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Kind switch
        {
            PrincipalKind.User => (User, principal.Subject),
            PrincipalKind.Service when principal.Subject.StartsWith("key:", StringComparison.Ordinal) => (Key, principal.Subject),
            PrincipalKind.App => ("app", principal.Subject),
            _ => (System, principal.Subject),
        };
    }
}
