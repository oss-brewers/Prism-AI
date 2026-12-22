namespace PrismRag.SharedKernel;

/// <summary>Who in a workspace can see a shareable resource such as a dataset or an agent.</summary>
public enum SharingScope
{
    /// <summary>Only the creator. It is the default, so that nothing is shared by accident.</summary>
    Private = 0,

    /// <summary>Every member of the workspace, with the rights of their role.</summary>
    Workspace = 1,
}

/// <summary>The names of the sharing scopes as they appear in the API and in storage.</summary>
public static class SharingScopes
{
    /// <summary>The stable lower-case name of a scope.</summary>
    public static string ToWireName(this SharingScope scope) => scope switch
    {
        SharingScope.Private => "private",
        SharingScope.Workspace => "workspace",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown sharing scope."),
    };

    /// <summary>Reads a scope from its name, ignoring case and surrounding white space.</summary>
    public static bool TryParse(string? text, out SharingScope scope)
    {
        switch (text?.Trim().ToUpperInvariant())
        {
            case "PRIVATE":
                scope = SharingScope.Private;
                return true;
            case "WORKSPACE":
                scope = SharingScope.Workspace;
                return true;
            default:
                scope = default;
                return false;
        }
    }

    /// <summary>Reads a scope from its name, or returns a validation failure for <paramref name="field"/>.</summary>
    public static Result<SharingScope> Parse(string? text, string field = "sharingScope") =>
        TryParse(text, out var scope) ? scope : new ValidationError(field, "The sharing scope must be 'private' or 'workspace'.");
}
