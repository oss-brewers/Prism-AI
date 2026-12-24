using System.Text.Json;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Approvals;

/// <summary>What an approver is shown (design 08, section 4.1; HIL-6): the tool, its risk class, the arguments as the call will run with them,
/// the reason, the run and its agent, the user it acts for, the expiry and what happens then, and who may decide. It is built from the journal
/// each time it is asked for, so that it is the same after a restart, and its arguments are read under the caller's content permission: they
/// are never copied into a run host's stores. Equal by value, the arguments by their JSON.</summary>
public sealed record ApprovalRequestSpec
{
    /// <summary>The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, stable across a resume.</summary>
    public required string RequestId { get; init; }

    /// <summary>The policy subject: <c>tool:&lt;name&gt;</c>.</summary>
    public required string Subject { get; init; }

    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The agent whose step asked for the call.</summary>
    public required string Agent { get; init; }

    /// <summary>The agent's version the run started with.</summary>
    public required string AgentVersion { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The step that waits.</summary>
    public required int Step { get; init; }

    /// <summary>The call.</summary>
    public required string CallId { get; init; }

    /// <summary>The tool.</summary>
    public required string Tool { get; init; }

    /// <summary>The arguments as the call will run with them: the model's, or those a stage of screening changed. JSON <c>null</c> for a caller
    /// without <c>runs.read_content</c> (<see cref="ArgumentsWithheld"/>).</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>Whether the arguments were left out because the caller may not read the run's content.</summary>
    public bool ArgumentsWithheld { get; init; }

    /// <summary>The SHA-256 of the model's arguments, in lower-case hexadecimal, which an event or a queue may show in their place.</summary>
    public required string ArgumentsSha256 { get; init; }

    /// <summary>The tool's risk class.</summary>
    public required ToolRisk Risk { get; init; }

    /// <summary>The user the run acts for.</summary>
    public string? RequestedFor { get; init; }

    /// <summary>When the request expires.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>What happens when it expires.</summary>
    public ApprovalExpiryAction OnExpiry => Approvers.OnExpiry;

    /// <summary>Who may decide, and how.</summary>
    public required ApproverRules Approvers { get; init; }

    /// <summary>The rule that asked.</summary>
    public required string Rule { get; init; }

    /// <summary>Why the call needs approval.</summary>
    public string? Reason { get; init; }

    /// <inheritdoc />
    public bool Equals(ApprovalRequestSpec? other) =>
        other is not null && string.Equals(RequestId, other.RequestId, StringComparison.Ordinal) && string.Equals(Subject, other.Subject, StringComparison.Ordinal)
        && Tenant == other.Tenant && string.Equals(Agent, other.Agent, StringComparison.Ordinal) && string.Equals(AgentVersion, other.AgentVersion, StringComparison.Ordinal)
        && Run == other.Run && Step == other.Step && string.Equals(CallId, other.CallId, StringComparison.Ordinal) && string.Equals(Tool, other.Tool, StringComparison.Ordinal)
        && JsonElement.DeepEquals(Arguments, other.Arguments) && ArgumentsWithheld == other.ArgumentsWithheld
        && string.Equals(ArgumentsSha256, other.ArgumentsSha256, StringComparison.Ordinal) && Risk == other.Risk
        && string.Equals(RequestedFor, other.RequestedFor, StringComparison.Ordinal) && ExpiresAt == other.ExpiresAt && Approvers.Equals(other.Approvers)
        && string.Equals(Rule, other.Rule, StringComparison.Ordinal) && string.Equals(Reason, other.Reason, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(RequestId, Run, Step, CallId, Tool, ExpiresAt);
}
