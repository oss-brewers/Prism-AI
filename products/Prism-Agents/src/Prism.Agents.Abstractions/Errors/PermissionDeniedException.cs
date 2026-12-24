namespace Prism.Agents;

/// <summary>The caller lacks the permission for an operation (design 01, section 8). Its code is <c>auth.forbidden</c>.</summary>
public sealed class PermissionDeniedException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="permission">The permission that was needed, such as <c>runs.start</c>.</param>
    /// <param name="message">A message; the catalogue's when null.</param>
    public PermissionDeniedException(string permission, string? message = null)
        : base(AgentErrorCatalogue.Create(AgentErrorCodes.AuthForbidden, message,
            metadata: new Dictionary<string, object?> { ["permission"] = permission ?? throw new ArgumentNullException(nameof(permission)) }))
    {
        Permission = permission;
    }

    /// <summary>The permission that was needed.</summary>
    public string Permission { get; }
}
