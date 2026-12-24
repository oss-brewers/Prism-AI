using Prism.Agents.Hosting;

namespace Prism.Agents.Approvals;

/// <summary>The approver that <see cref="PrismAgentsBuilderApprovalExtensions.UseInlineApprover"/> registered: the in-process host asks it about
/// each approval as the run parks on it (WP-4.11).</summary>
/// <param name="decide">Decides a request, or answers null to leave it to a person.</param>
internal sealed class InlineApprover(Func<ApprovalRequestSpec, CancellationToken, ValueTask<ApprovalOutcome?>> decide)
{
    public ValueTask<ApprovalOutcome?> DecideAsync(ApprovalRequestSpec request, CancellationToken ct) => decide(request, ct);
}
