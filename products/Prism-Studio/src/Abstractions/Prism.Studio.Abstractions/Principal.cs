using System.Collections.Frozen;

namespace Prism.Studio;

/// <summary>Who a call to a component is made for (L01, section 1; L06, section 2): the workspace, which is the tenant, the subject, its
/// kind, its groups, and the permissions it holds in the component being called. A plane takes the tenant from here and nowhere else.</summary>
public sealed record Principal(WorkspaceId Workspace, string Subject, PrincipalKind Kind)
{
    /// <summary>The subject's groups, as the identity provider named them.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>The permissions of the component being called, from the role map (L08, section 3).</summary>
    public IReadOnlySet<string> Permissions { get; init; } = FrozenSet<string>.Empty;

    /// <summary>A copy with the permissions for one component.</summary>
    public Principal WithPermissions(IEnumerable<string> permissions) => this with { Permissions = permissions.ToFrozenSet(StringComparer.Ordinal) };
}

/// <summary>What kind of subject a principal is.</summary>
public enum PrincipalKind
{
    /// <summary>A person, signed in.</summary>
    User,

    /// <summary>An app, acting for a visitor, a key, a schedule, a webhook or a channel. Its subject is <c>app:&lt;id&gt;</c>.</summary>
    App,

    /// <summary>Studio itself, acting for no one in particular, such as a runtime host reading artefacts.</summary>
    Service,

    /// <summary>The scheduler, retention, provisioning or offboarding, each with a named reason.</summary>
    System,
}
