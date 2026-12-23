namespace Prism.Agents.Hosting;

/// <summary>What a step waits for (design 08, section 1): a decision on a tool call, or a user's answer.</summary>
/// <param name="RequestId">The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c> for a call, stable across a resume.</param>
/// <param name="Kind">Whether a decision or an answer is awaited.</param>
/// <remarks>The approval's subject, its arguments and its approver rules (<c>ApprovalRequestSpec</c>) join with WP-4.6, and a question to the
/// user with WP-4.10.</remarks>
public sealed record PendingRequest(string RequestId, PendingRequestKind Kind)
{
    /// <summary>The step that waits.</summary>
    public int Step { get; init; }

    /// <summary>The call the request is about, for an approval.</summary>
    public string? CallId { get; init; }

    /// <summary>The tool the call is for, for an approval.</summary>
    public string? Tool { get; init; }
}
