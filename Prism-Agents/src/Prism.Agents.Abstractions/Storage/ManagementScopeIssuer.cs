namespace Prism.Agents.Storage;

/// <summary>The one way to make a <see cref="ManagementScope"/> (design 02, section 7; design 09, section 4; TEN-14): the core's authorisation
/// service derives this type, and issues a scope only after it has checked <c>runs.read_all_tenants</c> in the system scope and written the
/// audit record of the grant in the system chain. No other type of Prism-Agents derives it; a host that does takes on that check itself.</summary>
public abstract class ManagementScopeIssuer
{
    /// <summary>Makes a scope.</summary>
    /// <param name="grantedTo">Who it is granted to.</param>
    /// <param name="permission">The permission that was checked.</param>
    /// <param name="auditRecordId">The audit record of the grant.</param>
    /// <returns>The scope.</returns>
    protected static ManagementScope Issue(string grantedTo, string permission, string auditRecordId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(grantedTo);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditRecordId);
        return new ManagementScope(grantedTo, permission, auditRecordId);
    }
}
