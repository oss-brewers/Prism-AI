namespace Prism.Agents.Storage;

/// <summary>The result of verifying a tenant's audit chain (design 09, section 8).</summary>
/// <param name="Intact">Whether every record checked links to the one before and matches its hash.</param>
/// <param name="Checked">The records checked.</param>
/// <param name="FirstBrokenSequence">The sequence of the first record that does not, where one does not.</param>
/// <param name="Reason">Why it does not.</param>
public sealed record AuditVerification(bool Intact, long Checked, long? FirstBrokenSequence = null, string? Reason = null);
