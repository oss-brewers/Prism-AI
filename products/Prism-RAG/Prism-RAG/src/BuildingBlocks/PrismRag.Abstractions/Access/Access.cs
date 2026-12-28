using System.Collections.Frozen;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Access;

/// <summary>The kinds of principal a request or a job acts for (L01, section 1).</summary>
public enum PrincipalKind
{
    /// <summary>A person, signed in through an identity provider.</summary>
    User = 0,

    /// <summary>An application acting for itself, with a token of an identity provider.</summary>
    App = 1,

    /// <summary>An API key of Prism-RAG.</summary>
    Key = 2,

    /// <summary>A service of the suite, such as Prism AI Studio, acting with its own credential.</summary>
    Service = 3,

    /// <summary>Prism-RAG's own work, in an explicit, audited system scope.</summary>
    System = 4,
}

/// <summary>
/// The caller of the knowledge side (L01, section 1; work package C1.1): its tenant, its subject and kind, the groups the
/// access lists of documents are matched against, and its permissions. Until C6.1 the tenant is the platform's workspace.
/// </summary>
/// <param name="Tenant">The tenant the caller acts in.</param>
/// <param name="Subject">The caller's subject, as its credential names it.</param>
/// <param name="Kind">What kind of principal it is.</param>
public sealed record KnowledgePrincipal(TenantId Tenant, string Subject, PrincipalKind Kind)
{
    /// <summary>The groups the caller belongs to, as its credential names them.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>The tenant-wide permissions the caller holds.</summary>
    public IReadOnlySet<string> Permissions { get; init; } = FrozenSet<string>.Empty;

    /// <summary>The datasets a key is limited to, if it is.</summary>
    public IReadOnlyList<DatasetId>? DatasetScope { get; init; }

    /// <summary>What the access lists of documents are matched against: <c>user:&lt;subject&gt;</c> and <c>group:&lt;group&gt;</c>.</summary>
    public IReadOnlyList<string> AccessPrincipals => [$"user:{Subject}", .. Groups.Select(group => $"group:{group}")];

    /// <summary>The principal of a system scope in a tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="reason">Why the work runs as the system.</param>
    public static KnowledgePrincipal System(TenantId tenant, string reason) => new(tenant, $"system:{reason}", PrincipalKind.System);
}

/// <summary>
/// The tenant and the caller the current request or job acts for (L01, section 1): what the knowledge side reads in place
/// of the platform's workspace context. Set once, from the credential of a request or the envelope of a job.
/// </summary>
public interface IKnowledgeContext
{
    /// <summary>The current tenant, or null outside any scope.</summary>
    TenantId? Current { get; }

    /// <summary>The subject the work is done for, as the caller's credential names it, or null for Prism-RAG's own work: what owners and actors are recorded as (C6.2).</summary>
    string? User { get; }

    /// <summary>The caller, or null outside any scope.</summary>
    KnowledgePrincipal? Principal { get; }

    /// <summary>Whether the work runs in an explicit, audited system scope.</summary>
    bool IsSystem { get; }

    /// <summary>The current tenant.</summary>
    /// <exception cref="InvalidOperationException">No scope is open.</exception>
    TenantId Tenant => Current ?? throw new InvalidOperationException("The knowledge side is used outside a tenant scope: open one with KnowledgeScope.Begin.");
}

/// <summary>
/// The ambient caller of in-process work (L01, section 1): a host that calls the knowledge services directly, and a job
/// that runs for a tenant, open a scope; scopes nest, and the innermost wins. An <see cref="IKnowledgeContext"/> reads it
/// before the request's own caller.
/// </summary>
public static class KnowledgeScope
{
    private static readonly AsyncLocal<Frame?> _current = new();

    /// <summary>The innermost open scope's principal, or null.</summary>
    public static KnowledgePrincipal? Current => _current.Value?.Principal;

    /// <summary>The reason of the innermost system scope, or null when the innermost scope is not a system scope.</summary>
    public static string? SystemReason => _current.Value?.SystemReason;

    /// <summary>Opens a scope for a caller. Dispose it to close it.</summary>
    /// <param name="principal">The caller.</param>
    public static IDisposable Begin(KnowledgePrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return Push(new Frame(principal, null, _current.Value));
    }

    /// <summary>Opens a system scope in a tenant, with its reason, which is audited.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="reason">Why the work runs as the system.</param>
    public static IDisposable BeginSystem(TenantId tenant, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return Push(new Frame(KnowledgePrincipal.System(tenant, reason), reason, _current.Value));
    }

    /// <summary>The current scope's principal.</summary>
    /// <exception cref="InvalidOperationException">No scope is open.</exception>
    public static KnowledgePrincipal Require() =>
        Current ?? throw new InvalidOperationException("No knowledge scope is open: open one with KnowledgeScope.Begin or BeginSystem.");

    private static Closer Push(Frame frame)
    {
        _current.Value = frame;
        return new Closer(frame);
    }

    private sealed record Frame(KnowledgePrincipal Principal, string? SystemReason, Frame? Outer);

    private sealed class Closer(Frame frame) : IDisposable
    {
        private bool _closed;

        public void Dispose()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            if (ReferenceEquals(_current.Value, frame))
            {
                _current.Value = frame.Outer;
            }
        }
    }
}

/// <summary>
/// The families of action the role matrix decides (product document 02, section 1.1; design document 07, section 3).
/// Each endpoint names the one it needs.
/// </summary>
public enum Permission
{
    /// <summary>Read or use a resource: every member, for a resource shared with the workspace.</summary>
    Read,

    /// <summary>Create a resource in the workspace: editors and above.</summary>
    Create,

    /// <summary>Edit a resource's content or configuration: its owner, or editors and above when it is shared.</summary>
    Edit,

    /// <summary>Delete a resource or change its sharing scope: its owner (an editor or above), or the workspace's owner and admins.</summary>
    Delete,

    /// <summary>Manage model providers, default models, connectors and channels: owners and admins.</summary>
    ManageIntegrations,

    /// <summary>Invite and remove members, change roles, rename the workspace: owners and admins.</summary>
    ManageMembers,

    /// <summary>View usage and the audit log, set the workspace's retention and export it: owners and admins.</summary>
    ViewUsage,

    /// <summary>Delete or transfer the workspace: its owner only.</summary>
    ManageWorkspace,
}

/// <summary>A resource that has an owner and a sharing scope, so that lists can be filtered by them.</summary>
public interface IShareable
{
    /// <summary>The subject who created the resource, as their credential names it.</summary>
    string OwnerSubject { get; }

    /// <summary>Who may see it.</summary>
    SharingScope SharingScope { get; }
}

/// <summary>
/// What a permission is asked for: a resource of a workspace with its owner and sharing scope, or the workspace
/// itself for the workspace-level actions.
/// </summary>
/// <param name="Workspace">The workspace the resource belongs to.</param>
/// <param name="Kind">The kind of resource, such as <c>dataset</c>; <c>workspace</c> for the workspace itself.</param>
/// <param name="Id">The resource's id.</param>
/// <param name="Owner">The subject who owns the resource; none for the workspace itself.</param>
/// <param name="Scope">The resource's sharing scope; none for the workspace itself.</param>
public sealed record ResourceRef(TenantId Workspace, string Kind, string Id, string? Owner = null, SharingScope? Scope = null)
{
    /// <summary>The kind of the workspace itself.</summary>
    public const string WorkspaceKind = "workspace";

    /// <summary>The workspace itself, for the workspace-level actions.</summary>
    public static ResourceRef ForWorkspace(TenantId workspace) => new(workspace, WorkspaceKind, workspace.Value);

    /// <summary>Whether it is the workspace itself rather than a resource in it.</summary>
    public bool IsWorkspace => Kind == WorkspaceKind;

    /// <summary>
    /// The subject who uploaded the resource, for a document: they keep read, update and delete on it after losing
    /// access to its dataset or its workspace, and gain access to nothing else (FR-ID-022).
    /// </summary>
    public string? Uploader { get; init; }

    /// <summary>
    /// The resource whose explicit grants decide for this one, when not itself: a document's dataset (FR-ID-024). None for
    /// a resource whose own grants decide.
    /// </summary>
    public ResourceKey? GrantSource { get; init; }

    /// <summary>The resource whose grants decide: <see cref="GrantSource"/>, or the resource itself.</summary>
    public ResourceKey GrantKey => GrantSource ?? new ResourceKey(Kind, Id);
}

/// <summary>The outcome of asking for a permission.</summary>
public enum PermissionDecision
{
    /// <summary>The caller may.</summary>
    Allow,

    /// <summary>The caller may see the resource but not do this: answered 403.</summary>
    DenyForbidden,

    /// <summary>The caller may not know the resource exists: answered 404.</summary>
    DenyNotFound,
}

/// <summary>The stable codes of the authorization errors.</summary>
public static class PermissionErrorCodes
{
    /// <summary>The caller's role, or the key's scope, does not allow the action.</summary>
    public const string Forbidden = "permission.forbidden";

    /// <summary>The resource does not exist, or the caller may not know of it.</summary>
    public const string NotFound = "resource.not_found";
}

/// <summary>A resource by its kind and id, such as the dataset whose grants decide for one of its documents.</summary>
/// <param name="Kind">The kind of resource, such as <c>dataset</c>.</param>
/// <param name="Id">Its id.</param>
public readonly record struct ResourceKey(string Kind, string Id);
