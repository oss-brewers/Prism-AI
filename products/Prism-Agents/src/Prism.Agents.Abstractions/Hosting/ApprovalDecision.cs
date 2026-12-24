namespace Prism.Agents.Hosting;

/// <summary>What was decided on a tool call that waited (design 08, section 4.7).</summary>
public enum ApprovalDecision
{
    /// <summary>The call may run.</summary>
    Approved,

    /// <summary>The call is refused.</summary>
    Rejected,

    /// <summary>No decision came in time; the call is refused (HIL-5).</summary>
    Expired,

    /// <summary>The request was withdrawn, such as when its run was cancelled; the call is refused.</summary>
    Cancelled,
}
