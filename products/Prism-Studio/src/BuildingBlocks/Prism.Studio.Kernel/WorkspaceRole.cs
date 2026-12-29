namespace Prism.Studio.Kernel;

/// <summary>
/// The role of a member in a workspace. The values are ordered from least to most privilege, so roles can be compared.
/// </summary>
public enum WorkspaceRole
{
    /// <summary>Can read and use shared resources. It is the default, so that an unset role grants the least.</summary>
    Viewer = 0,

    /// <summary>Can also create resources and edit shared ones: designs, catalogue items, apps (Studio's builder; Prism-RAG's editor).</summary>
    Builder = 1,

    /// <summary>Can also manage members, sharing and workspace configuration.</summary>
    Admin = 2,

    /// <summary>Can do everything, including deleting the workspace.</summary>
    Owner = 3,
}

/// <summary>The names of the workspace roles as they appear in the API and in storage, and how roles compare.</summary>
public static class WorkspaceRoles
{
    /// <summary>The stable lower-case name of a role.</summary>
    public static string ToWireName(this WorkspaceRole role) => role switch
    {
        WorkspaceRole.Viewer => "viewer",
        WorkspaceRole.Builder => "builder",
        WorkspaceRole.Admin => "admin",
        WorkspaceRole.Owner => "owner",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown workspace role."),
    };

    /// <summary>True when <paramref name="role"/> has at least the privileges of <paramref name="minimum"/>.</summary>
    public static bool IsAtLeast(this WorkspaceRole role, WorkspaceRole minimum) => role >= minimum;

    /// <summary>Reads a role from its name, ignoring case and surrounding white space.</summary>
    public static bool TryParse(string? text, out WorkspaceRole role)
    {
        switch (text?.Trim().ToUpperInvariant())
        {
            case "VIEWER":
                role = WorkspaceRole.Viewer;
                return true;
            case "BUILDER":
            case "EDITOR": // the name of the role in Prism-RAG, which moved data may still carry
                role = WorkspaceRole.Builder;
                return true;
            case "ADMIN":
                role = WorkspaceRole.Admin;
                return true;
            case "OWNER":
                role = WorkspaceRole.Owner;
                return true;
            default:
                role = default;
                return false;
        }
    }

    /// <summary>Reads a role from its name, or returns a validation failure for <paramref name="field"/>.</summary>
    public static Result<WorkspaceRole> Parse(string? text, string field = "role") =>
        TryParse(text, out var role) ? role : new ValidationError(field, "The role must be 'viewer', 'editor', 'admin' or 'owner'.");

    /// <summary>The prefix of a role as a group and as an assignee: <c>role:&lt;role&gt;</c>.</summary>
    public const string GroupPrefix = "role:";

    /// <summary>The group a member carries for their role in a workspace, <c>role:&lt;role&gt;</c> (L08, section 2), by which an approval assigned
    /// to the role is decided: in Studio's inbox, in Prism AI Workflow (an assignee <c>group:role:&lt;role&gt;</c>, checked by the caller's roles)
    /// and in Prism-Agents (likewise, checked by the caller's <c>role</c> claims).</summary>
    public static string ToGroup(this WorkspaceRole role) => GroupPrefix + role.ToWireName();

    /// <summary>An assignee as the components name it: a role, <c>role:&lt;role&gt;</c>, becomes the group of its members,
    /// <c>group:role:&lt;role&gt;</c>, by the role's wire name (so <c>role:editor</c> is <c>group:role:builder</c>); anything else is as written.</summary>
    public static string ToComponentAssignee(string assignee)
    {
        ArgumentNullException.ThrowIfNull(assignee);
        if (!assignee.StartsWith(GroupPrefix, StringComparison.Ordinal))
        {
            return assignee;
        }

        return "group:" + (TryParse(assignee[GroupPrefix.Length..], out var role) ? role.ToGroup() : assignee);
    }
}
