namespace Prism.Agents.Hosting;

/// <summary>What a pending request awaits (design 08, section 1).</summary>
public enum PendingRequestKind
{
    /// <summary>A decision on a tool call.</summary>
    Approval,

    /// <summary>A user's answer to a question.</summary>
    Input,
}
