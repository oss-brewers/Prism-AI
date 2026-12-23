namespace Prism.Agents.Storage;

/// <summary>Leave to read across tenants (design 02, section 7; TEN-14). Only the authorisation service makes one, after it has checked the
/// permission and written the audit record; that service arrives with WP-3.6, and until then nothing can make a scope.</summary>
public sealed class ManagementScope
{
    internal ManagementScope(string grantedTo, string permission, string auditRecordId)
    {
        GrantedTo = grantedTo;
        Permission = permission;
        AuditRecordId = auditRecordId;
    }

    /// <summary>Who the scope was granted to.</summary>
    public string GrantedTo { get; }

    /// <summary>The permission that was checked, such as <c>runs.read_all_tenants</c>.</summary>
    public string Permission { get; }

    /// <summary>The audit record of the grant.</summary>
    public string AuditRecordId { get; }
}
