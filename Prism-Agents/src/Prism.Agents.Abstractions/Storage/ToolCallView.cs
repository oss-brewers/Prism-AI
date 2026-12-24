using System.Text.Json;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Storage;

/// <summary>A call as the journal holds it: what T1 to T4 wrote (design 02, section 4.5).</summary>
public sealed record ToolCallView
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The step.</summary>
    public required int Step { get; init; }

    /// <summary>The provider's identifier of the call.</summary>
    public required string CallId { get; init; }

    /// <summary>The call's place in the response.</summary>
    public int Ordinal { get; init; }

    /// <summary>The tool's name.</summary>
    public required string Tool { get; init; }

    /// <summary>The tool's risk class.</summary>
    public ToolRisk Risk { get; init; }

    /// <summary>Where the call came from.</summary>
    public ToolCallOrigin Origin { get; init; }

    /// <summary>The arguments the model gave.</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>The SHA-256 of the arguments, in lower-case hexadecimal.</summary>
    public required string ArgumentsSha256 { get; init; }

    /// <summary>The arguments the call runs with, where screening (T1) or an approver (T2) changed them; the model's when null.</summary>
    public JsonElement? EffectiveArguments { get; init; }

    /// <summary>What screening decided.</summary>
    public ToolVerdict Verdict { get; init; }

    /// <summary>Why.</summary>
    public string? VerdictReason { get; init; }

    /// <summary>The reference of the approval request.</summary>
    public string? ApprovalRef { get; init; }

    /// <summary>The decision, for a call that waited.</summary>
    public ToolDecisionKind? Decision { get; init; }

    /// <summary>Who decided.</summary>
    public string? DecidedBy { get; init; }

    /// <summary>Why, as the decider said: the comment of a rejection, which the model reads (HIL-2).</summary>
    public string? DecisionReason { get; init; }

    /// <summary>The terms of the approval the call waits or waited for (WP-4.6).</summary>
    public Approvals.ApprovalTerms? Approval { get; init; }

    /// <summary>The arguments an approver last proposed for a call that waits (<c>IRunControl.ProposeArgumentsAsync</c>; design 08, section 4.2;
    /// WP-4.7), validated against the tool's schema; a decision that approves with an edit names them by <see cref="ProposedArgumentsSha256"/>.
    /// Cleared when the call is decided: the edit that runs is then <see cref="EffectiveArguments"/>.</summary>
    public JsonElement? ProposedArguments { get; init; }

    /// <summary>The SHA-256 of <see cref="ProposedArguments"/> in canonical form (<see cref="Approvals.ApprovalArguments.Sha256"/>).</summary>
    public string? ProposedArgumentsSha256 { get; init; }

    /// <summary>Whether the decision that approved the call carried an approver's edit of its arguments (design 08, section 4.2): the call runs with
    /// <see cref="EffectiveArguments"/>, and the result the model reads says that an approver changed them. Written with the decision (T2).</summary>
    public bool ArgumentsEditedByApprover { get; init; }

    /// <summary>Where the call is.</summary>
    public ToolCallState State { get; init; }

    /// <summary>The attempts started (T3).</summary>
    public int Attempts { get; init; }

    /// <summary>The result.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>The SHA-256 of the result.</summary>
    public string? ResultSha256 { get; init; }

    /// <summary>The file the result was stored in.</summary>
    public FileId? ResultFile { get; init; }

    /// <summary>Whether the result was cut.</summary>
    public bool Truncated { get; init; }

    /// <summary>The error code of a failure.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>When the last attempt started.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When the call returned.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Whether the call has an outcome that the step can commit with: a result, a denial or a rejection.</summary>
    public bool IsSettled => State is ToolCallState.Completed or ToolCallState.Failed or ToolCallState.Denied or ToolCallState.Rejected;
}
