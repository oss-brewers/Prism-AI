namespace Prism.Agents.Storage;

/// <summary>A person's decision on a call that waited (design 02, section 6, T2).</summary>
public enum ToolDecisionKind
{
    /// <summary>The call may run.</summary>
    Approved,

    /// <summary>The call is refused.</summary>
    Rejected,

    /// <summary>No decision came in time.</summary>
    Expired,
}
