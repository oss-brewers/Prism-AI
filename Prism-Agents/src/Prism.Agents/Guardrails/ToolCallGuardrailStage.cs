using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Approvals;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Guardrails;

/// <summary>The tool-call guardrails as a stage of screening (design 06, sections 3 and 9; SEC-1, SEC-9): after the tool policy and before the
/// approval policy. The deployment's guardrails and then the agent's judge the call in order: a change replaces the arguments (validated again
/// before the call may run), a block denies the call with its reason, and an escalation makes it wait for the approvers of the rule that the
/// guardrail's registration names, under the request's rule <c>guardrail:&lt;id&gt;</c>. A guardrail that escalates with no rule named has its
/// call denied. A guardrail that throws or does not answer within the stage's time denies the call with <c>guardrail.unavailable</c>. A replayed
/// step reads the verdict from the journal and does not ask the guardrails again.</summary>
internal sealed class ToolCallGuardrailStage : IToolScreeningStage
{
    public static ToolCallGuardrailStage Instance { get; } = new();

    public string Name => "the tool-call guardrails";

    public string FailureCode => AgentErrorCodes.GuardrailUnavailable;

    // Each guardrail has the stage's time of its own; the stage as a whole may take as long as all of them, and a little more, so that the
    // runner's own verdict on a guardrail that did not answer is the one given.
    public TimeSpan TimeLimit(ToolScreeningCall call, TimeSpan standard) =>
        standard * Math.Max(1, GuardrailServices.ToolCalls(call.Services, call.Agent).Count) + TimeSpan.FromSeconds(1);

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var guardrails = GuardrailServices.ToolCalls(call.Services, call.Agent);
        if (guardrails.Count == 0)
        {
            return ToolVerdict.Allow.Unchanged;
        }

        var descriptor = (call.Binding ?? throw new InvalidOperationException("The guardrails follow the allow-list.")).Descriptor;
        var context = new ToolCallGuardrailContext(call.Run.Tenant, call.Run.Id, call.Agent.Name, call.Step, call.CallId, descriptor, call.Arguments,
            call.Run.User is { } user ? new RunPrincipal(user) : null);
        var outcome = await GuardrailServices.Runner(call.Services, ToolScreeningSeams.Of(call.Services).StageTimeout)
            .RunAsync(GuardrailStage.ToolCall, guardrails, context, static (c, replacement) => c with { Arguments = replacement }, ct);
        await GuardrailServices.AuditAsync(call.Services, call.Run.Tenant, call.Run.Id, GuardrailStage.ToolCall, call.Tool, outcome.Notes, call.CallId, call.Step, ct);
        var arguments = outcome.Context.Arguments;
        return outcome.Stop switch
        {
            null => new ToolVerdict.Allow(JsonElement.DeepEquals(arguments, call.Arguments) ? null : arguments),
            { Verdict: "escalate" } stop when call.Agent.Guardrails.Escalations.TryGetValue(stop.Guardrail, out var rule) => Escalation(call, stop, rule),
            { Verdict: "escalate" } stop => new ToolVerdict.Deny(AgentErrorCodes.GuardrailBlocked,
                $"A guardrail asked for a person's approval of the call of '{call.Tool}', and no approver is named for it; the call did not run."),
            { } stop => new ToolVerdict.Deny(stop.Code, stop.Failed
                ? $"The call of '{call.Tool}' could not be checked by a guardrail, so it did not run."
                : $"A guardrail blocked the call of '{call.Tool}': {stop.Reason}"),
        };
    }

    // The escalation's request is raised under the rule that the guardrail's registration names, with the deployment's default expiry and its
    // rule on approval at expiry (design 08, section 4.1).
    private static ToolVerdict.NeedsApproval Escalation(ToolScreeningCall call, GuardrailNote stop, ApprovalRule rule)
    {
        var options = call.Services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Approvals ?? new ApprovalsOptions();
        var approvers = rule.ToApproverRules(options.DefaultExpiry);
        if (approvers.OnExpiry == ApprovalExpiryAction.Approve && !options.AllowApproveOnExpiry)
        {
            approvers = approvers with { OnExpiry = ApprovalExpiryAction.Reject };
        }

        return new ToolVerdict.NeedsApproval(new ApprovalNeed($"guardrail:{stop.Guardrail}", approvers, stop.Reason));
    }
}
