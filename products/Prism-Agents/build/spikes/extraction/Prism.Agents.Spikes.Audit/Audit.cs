using Prism.Agents.Tenancy;

// Lifted from Prism-RAG src/Modules/Platform/PrismRag.Platform.Contracts/Audit.cs. What changed, and why, is marked "Spike:".
namespace Prism.Agents.Spikes.Audit;

/// <summary>
/// A security-relevant action (FR-ID-040): who did what to what, in which workspace, from where, and how it ended.
/// </summary>
/// <param name="Action">The action, such as <c>auth.sign_in</c> or <c>workspace.member_removed</c>.</param>
/// <param name="Outcome">How it ended: <c>success</c> or <c>failure</c>.</param>
/// <param name="Tenant">The tenant it happened in, if any.</param>
/// <param name="Actor">The user who did it, if known.</param>
/// <param name="TargetKind">The kind of thing it was done to, if any.</param>
/// <param name="TargetId">The id of that thing.</param>
/// <param name="SourceAddress">The client's address.</param>
/// <param name="Details">More about it, as a flat map; never a secret.</param>
public sealed record AuditRecord(
    string Action,
    string Outcome,
    TenantId? Tenant = null, // Spike: WorkspaceId? Workspace became TenantId? Tenant (design 01 section 11).
    UserId? Actor = null, // Spike: Prism-RAG's UserId (a Guid) became WP-0.3's UserId (a string subject).
    string? TargetKind = null,
    string? TargetId = null,
    string? SourceAddress = null,
    IReadOnlyDictionary<string, string>? Details = null)
{
    /// <summary>The outcome of an action that succeeded.</summary>
    public const string Success = "success";

    /// <summary>The outcome of an action that failed.</summary>
    public const string Failure = "failure";
}

/// <summary>
/// The audit log: append-only, each record chained to the one before it by a hash, so that a changed or removed
/// record is evident. The Platform module implements it.
/// </summary>
public interface IAuditLog
{
    /// <summary>Appends a record, in its own transaction.</summary>
    Task AppendAsync(AuditRecord record, CancellationToken cancellationToken);
}

/// <summary>An audit record as the administration endpoints show it.</summary>
/// <param name="Sequence">Its place in the log.</param>
/// <param name="At">When.</param>
/// <param name="Action">The action.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Tenant">The tenant, if any.</param>
/// <param name="Actor">The user, if known.</param>
/// <param name="TargetKind">The kind of target, if any.</param>
/// <param name="TargetId">The target's id.</param>
/// <param name="SourceAddress">The client's address.</param>
/// <param name="Details">More about it.</param>
/// <param name="Hash">The record's hash, which the next record carries.</param>
public sealed record AuditEventResponse(
    long Sequence,
    DateTimeOffset At,
    string Action,
    string Outcome,
    TenantId? Tenant, // Spike: WorkspaceId? Workspace became TenantId? Tenant.
    UserId? Actor, // Spike: Prism-RAG's Guid UserId became WP-0.3's UserId.
    string? TargetKind,
    string? TargetId,
    string? SourceAddress,
    IReadOnlyDictionary<string, string> Details,
    string Hash);

/// <summary>What a verification of the hash chain found.</summary>
/// <param name="Checked">The records checked.</param>
/// <param name="Intact">Whether every record's hash holds and follows the one before.</param>
/// <param name="FirstBroken">The first record that does not, if any.</param>
public sealed record AuditVerification(long Checked, bool Intact, long? FirstBroken);
