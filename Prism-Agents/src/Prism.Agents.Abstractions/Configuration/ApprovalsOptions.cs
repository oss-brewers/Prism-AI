namespace Prism.Agents;

/// <summary>The deployment's approval settings, under <c>Prism:Agents:Approvals</c> (design 08, sections 4.1 and 4.4; HIL-1, HIL-5, HIL-10).</summary>
public sealed class ApprovalsOptions
{
    /// <summary>The deployment's own approval rules, for every agent. They are tried before an agent's, and are always locked: no tenant can relax
    /// them.</summary>
    public IList<DeploymentApprovalRule> Rules { get; set; } = [];

    /// <summary>Whether every author's rule is locked as well, so that no tenant can relax it. Default: false.</summary>
    public bool LockAuthorRules { get; set; }

    /// <summary>Whether a rule may approve a call when nobody decided in time (<c>ApprovalExpiryAction.Approve</c>). Default: false; an agent or a
    /// rule that asks for it is refused when the host starts.</summary>
    public bool AllowApproveOnExpiry { get; set; }

    /// <summary>How long a request waits for a decision when its rule sets no expiry. Default: 24 hours.</summary>
    public TimeSpan DefaultExpiry { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How long a question to the user (<c>ask_user</c>) waits for its answer, from the response that asked it (design 08, section 4.6;
    /// HIL-4). When it passes, the run host's own sweep answers the question with "no answer was given in time", which the model reads as the
    /// call's result, and the run goes on. Default: null, and a question waits until it is answered or the run ends.</summary>
    public TimeSpan? QuestionExpiry { get; set; }

    /// <summary>Whether the caller of a framework run (<c>PrismAgent</c>, <c>PrismRunOptions.Caller</c>) may answer the framework's approval
    /// content itself where the run host keeps a queue of approvals (design 04, section 3.1; WP-4.8). The decision then goes through the approver
    /// rules as the caller's, as any other does. Default: false; with a host that keeps no queue, the caller always decides.</summary>
    public bool AllowCallerDecisions { get; set; }
}
