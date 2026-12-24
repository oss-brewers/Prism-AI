using Prism.Agents.Approvals;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Definition;

/// <summary>Writes an approval rule (design 04, section 2), such as <c>rule =&gt; rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads")</c>.</summary>
public sealed class ApprovalRuleBuilder
{
    private readonly List<string> _tools = [];
    private readonly List<string> _approvers = [];
    private readonly List<string> _escalation = [];
    private readonly List<ToolCallOrigin> _origins = [];
    private ToolRisk? _minimumRisk;
    private TimeSpan? _expiry;
    private Func<ApprovalCall, bool>? _when;
    private int _requiredApprovers = 1;
    private ApprovalExpiryAction _onExpiry;
    private bool _allowEdit;
    private bool _separate;
    private bool _locked;
    private string? _reason;

    /// <summary>Covers tools by name.</summary>
    /// <param name="tools">The tools' names.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ForTool(params string[] tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools.AddRange(tools);
        return this;
    }

    /// <summary>Covers every tool of a risk class or above.</summary>
    /// <param name="minimum">The lowest risk class covered.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ForRisk(ToolRisk minimum)
    {
        _minimumRisk = minimum;
        return this;
    }

    /// <summary>Names who may approve.</summary>
    /// <param name="approvers">The approvers, such as <c>group:support-leads</c>.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder AssignTo(params string[] approvers)
    {
        ArgumentNullException.ThrowIfNull(approvers);
        _approvers.AddRange(approvers);
        return this;
    }

    /// <summary>Sets how long a request waits for a decision.</summary>
    /// <param name="expiry">The wait.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder ExpiresAfter(TimeSpan expiry)
    {
        _expiry = expiry;
        return this;
    }

    /// <summary>Covers only the calls for which a predicate over the call holds, such as a refund above an amount. A predicate that throws is taken
    /// to hold. The predicate is code: it is not part of the agent's version.</summary>
    /// <param name="predicate">The predicate.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder When(Func<ApprovalCall, bool> predicate)
    {
        _when = predicate ?? throw new ArgumentNullException(nameof(predicate));
        return this;
    }

    /// <summary>Covers only the calls of some origins, such as calls from code in a sandbox.</summary>
    /// <param name="origins">The origins.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder FromOrigin(params ToolCallOrigin[] origins)
    {
        ArgumentNullException.ThrowIfNull(origins);
        _origins.AddRange(origins);
        return this;
    }

    /// <summary>Requires a number of distinct approvers (a quorum); one rejection rejects.</summary>
    /// <param name="count">How many must approve.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder RequireApprovers(int count)
    {
        _requiredApprovers = count;
        return this;
    }

    /// <summary>Sets what happens when nobody decides in time. <see cref="ApprovalExpiryAction.Approve"/> needs the deployment's
    /// <c>Prism:Agents:Approvals:AllowApproveOnExpiry</c>.</summary>
    /// <param name="action">The action.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder OnExpiry(ApprovalExpiryAction action)
    {
        _onExpiry = action;
        return this;
    }

    /// <summary>Names who joins the approvers when a request first expires; the request then waits once more.</summary>
    /// <param name="assignees">The escalation approvers.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder EscalateTo(params string[] assignees)
    {
        ArgumentNullException.ThrowIfNull(assignees);
        _escalation.AddRange(assignees);
        return this;
    }

    /// <summary>Lets an approver edit the arguments the call runs with.</summary>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder AllowEdit()
    {
        _allowEdit = true;
        return this;
    }

    /// <summary>Refuses the user the run acts for as an approver (segregation of duties).</summary>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder SeparateFromRequester()
    {
        _separate = true;
        return this;
    }

    /// <summary>Locks the rule: a tenant may tighten it, never relax it.</summary>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder Locked()
    {
        _locked = true;
        return this;
    }

    /// <summary>Says why the rule asks, for the approver.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>This builder.</returns>
    public ApprovalRuleBuilder WithReason(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        _reason = reason;
        return this;
    }

    internal ApprovalRule Build() => new()
    {
        Tools = _tools,
        MinimumRisk = _minimumRisk,
        Approvers = _approvers,
        Expiry = _expiry,
        When = _when,
        Origins = _origins,
        RequiredApprovers = _requiredApprovers,
        OnExpiry = _onExpiry,
        EscalationAssignees = _escalation,
        AllowEdit = _allowEdit,
        SeparateFromRequester = _separate,
        Locked = _locked,
        Reason = _reason,
    };
}
