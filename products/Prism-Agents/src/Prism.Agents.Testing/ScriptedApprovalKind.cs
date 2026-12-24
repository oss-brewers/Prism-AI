namespace Prism.Agents.Testing;

/// <summary>How a <see cref="ScriptedApprover"/> decides one request.</summary>
public enum ScriptedApprovalKind
{
    /// <summary>Approve the call as it is.</summary>
    Approve,

    /// <summary>Reject the call, with a reason.</summary>
    Reject,

    /// <summary>Approve the call with changed arguments.</summary>
    Modify,

    /// <summary>Never answer: the request waits until it is cancelled or expires.</summary>
    Never,
}
