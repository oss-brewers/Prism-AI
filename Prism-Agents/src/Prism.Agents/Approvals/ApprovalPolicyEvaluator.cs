using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Audit;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Approvals;

/// <summary>The approval policy, the last screening stage (design 06, section 3; design 08, sections 4.1 and 4.5; HIL-1, HIL-10): the
/// deployment's rules (<c>Prism:Agents:Approvals:Rules</c>, always locked) and then the agent's are matched against the call, by tool, by risk
/// class, by origin and by a predicate on the arguments; a tenant's overrides are applied after them. When several rules match, the stricter
/// always wins: the first match names the approvers, and every other tightens the quorum, the expiry, the action on expiry, the edit
/// permission and the separation of duties. A tenant can tighten any rule, and can relax one only where neither the deployment nor the author
/// locked it (<c>Prism:Agents:Approvals:LockAuthorRules</c> locks every author's rule). A predicate that throws matches, so that the call
/// waits (SEC-9). <c>ApprovalExpiryAction.Approve</c> stands only where <c>Prism:Agents:Approvals:AllowApproveOnExpiry</c> is set; otherwise
/// the request is rejected on expiry.</summary>
internal sealed class ApprovalPolicyEvaluator : IToolScreeningStage
{
    public static ApprovalPolicyEvaluator Instance { get; } = new();

    public string Name => "the approval policy";

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var descriptor = (call.Binding ?? throw new InvalidOperationException("Approval follows the allow-list.")).Descriptor;
        var options = call.Services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Approvals ?? new ApprovalsOptions();
        var subject = new ApprovalCall(call.Run.Tenant, call.Run.Id, call.Agent.Name, call.Step, call.CallId, descriptor, call.Arguments, call.Origin, call.Run.User?.ToString());
        IReadOnlyList<ApprovalRule> deployment = [.. options.Rules.Select(r => r.ToRule())];

        // A tenant's policy (WP-4.9). One that cannot be read fails closed: a call that a rule covers waits under the rules that matched, and any
        // other is refused, since the tenant may have asked for approval of it; either way the failure is audited.
        IReadOnlyList<ApprovalOverride> tenant = [];
        if (call.Services.GetService<IApprovalPolicyOverrides>() is { } overrides)
        {
            try
            {
                tenant = [.. (await overrides.GetAsync(call.Run.Tenant, call.Agent.Name, call.Run.AgentVersion, ct)).Select(ApprovalOverride.From)];
            }
            catch (Exception failure) when (failure is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                await UnavailableAsync(call, failure, ct);
                return Evaluate(subject, deployment, call.Agent.Approvals.Rules, [], options) switch
                {
                    ApprovalEvaluation.Needed needed => new ToolVerdict.NeedsApproval(needed.Need),
                    _ => new ToolVerdict.Deny(AgentErrorCodes.PolicyUnavailable,
                        $"The tenant's approval policy could not be read, so the call of '{descriptor.Name}' did not run; it may be asked for again later."),
                };
            }
        }

        return Evaluate(subject, deployment, call.Agent.Approvals.Rules, tenant, options) switch
        {
            ApprovalEvaluation.Needed needed => new ToolVerdict.NeedsApproval(needed.Need),
            ApprovalEvaluation.Refused refused => new ToolVerdict.Deny(AgentErrorCodes.PolicyDenied, refused.Reason),
            _ => ToolVerdict.Allow.Unchanged,
        };
    }

    // policy.unavailable (design 09, section 8.1; WP-4.9): the tenant's approval policy could not be read for a call. A record that cannot be
    // written is logged: the call already fails closed.
    private static async ValueTask UnavailableAsync(ToolScreeningCall call, Exception failure, CancellationToken ct)
    {
        var logger = call.Services.GetService<ILoggerFactory>()?.CreateLogger<ApprovalPolicyEvaluator>();
        logger?.LogWarning(failure, "The approval policy of the tenant {Tenant} could not be read for the call {Call} of the run {Run}.", call.Run.Tenant, call.CallId, call.Run.Id);
        if (call.Services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        try
        {
            await audit.WriteAsync(call.Run.Tenant, new Storage.AuditRecordDraft
            {
                ActorKind = AuditActorKinds.Agent,
                ActorId = call.Agent.Name,
                Action = AuditActions.PolicyUnavailable,
                TargetKind = "tool",
                TargetId = call.Tool,
                Outcome = AuditOutcomes.Failed,
                Run = call.Run.Id,
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["step"] = call.Step.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["call_id"] = call.CallId,
                    ["error"] = failure.GetType().Name,
                },
                At = (call.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogError(e, "The audit record of an unreadable approval policy could not be written.");
        }
    }

    /// <summary>The policy's answer for a call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="deployment">The deployment's rules, in order; each is locked.</param>
    /// <param name="author">The agent's rules, in order.</param>
    /// <param name="tenant">The tenant's overrides.</param>
    /// <param name="options">The deployment's approval settings.</param>
    /// <returns>Whether the call needs approval, and under which approver rules.</returns>
    public static ApprovalEvaluation Evaluate(ApprovalCall call, IReadOnlyList<ApprovalRule> deployment, IReadOnlyList<ApprovalRule> author,
        IReadOnlyList<ApprovalOverride> tenant, ApprovalsOptions options)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(options);
        var matches = deployment.Select((rule, i) => (Rule: rule, Id: $"deployment:{i}", Locked: true))
            .Concat(author.Select((rule, i) => (Rule: rule, Id: $"agent:{i}", Locked: rule.Locked || options.LockAuthorRules)))
            .Where(m => Matches(m.Rule, call))
            .ToList();
        Effective? effective = null;
        foreach (var (rule, id, locked) in matches)
        {
            var approvers = rule.ToApproverRules(options.DefaultExpiry);
            effective = effective is null
                ? new Effective(id, approvers, rule.Reason, locked)
                : effective with { Approvers = Tighten(effective.Approvers, approvers), Locked = effective.Locked || locked };
        }

        var tool = call.Tool;
        if ((tenant.FirstOrDefault(o => o.NamesTool(tool)) ?? tenant.FirstOrDefault(o => o.NamesRisk(tool))) is { } chosen)
        {
            effective = Apply(effective, chosen, options);
            if (effective is { Approvers.Assignees.Count: 0 })
            {
                // The one floor Prism AI Workflow's reconciliation does not keep (design 08, section 4.5): a request nobody may decide is refused.
                return new ApprovalEvaluation.Refused($"The approval policy for '{tool.Name}' names no approver, so the call cannot be approved; it did not run.");
            }
        }

        if (effective is null)
        {
            return ApprovalEvaluation.NotNeeded.Instance;
        }

        var final = effective.Approvers.OnExpiry == ApprovalExpiryAction.Approve && !options.AllowApproveOnExpiry
            ? effective.Approvers with { OnExpiry = ApprovalExpiryAction.Reject }
            : effective.Approvers;
        var reason = effective.Reason ?? $"A call of '{tool.Name}' needs the approval of {string.Join(", ", final.Assignees)}.";
        return new ApprovalEvaluation.Needed(new ApprovalNeed(effective.Rule, final, reason));
    }

    /// <summary>Whether a rule covers a call: its tool, by name or risk class; its origin; and its predicate, which matches when it throws.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="call">The call.</param>
    /// <returns>Whether the rule asks for approval of the call.</returns>
    public static bool Matches(ApprovalRule rule, ApprovalCall call)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(call);
        if (!rule.Covers(call.Tool) || (rule.Origins.Count > 0 && !rule.Origins.Contains(call.Origin)))
        {
            return false;
        }

        try
        {
            return rule.When?.Invoke(call) ?? true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A predicate that cannot be evaluated asks for approval: screening never lets a call through because a check failed (SEC-9).
            return true;
        }
    }

    /// <summary>The stricter of two sets of approver rules: the first's approvers and escalation, with the higher quorum, the shorter expiry,
    /// the stricter action on expiry, an edit only where both allow it, and separation where either asks for it.</summary>
    /// <param name="first">The rules of the first match.</param>
    /// <param name="other">The rules of another.</param>
    /// <returns>The combined rules.</returns>
    public static ApproverRules Tighten(ApproverRules first, ApproverRules other)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(other);
        return first with
        {
            RequiredApprovers = Math.Max(first.RequiredApprovers, other.RequiredApprovers),
            ExpiresAfter = Shorter(first.ExpiresAfter, other.ExpiresAfter),
            OnExpiry = Strictness(first.OnExpiry) >= Strictness(other.OnExpiry) ? first.OnExpiry : other.OnExpiry,
            AllowEdit = first.AllowEdit && other.AllowEdit,
            SeparateFromRequester = first.SeparateFromRequester || other.SeparateFromRequester,
        };
    }

    // How strict an action on expiry is: approving is the loosest, ending the run the strictest.
    private static int Strictness(ApprovalExpiryAction action) => action switch
    {
        ApprovalExpiryAction.Approve => 0,
        ApprovalExpiryAction.Reject => 1,
        _ => 2,
    };

    private static TimeSpan? Shorter(TimeSpan? a, TimeSpan? b) => a is null ? b : b is null ? a : a < b ? a : b;

    // A tenant's override: it may require approval where no rule did, tighten a rule, replace the approvers and expiry of a rule that is not
    // locked, and leave autonomous only what no locked rule covers.
    private static Effective? Apply(Effective? effective, ApprovalOverride chosen, ApprovalsOptions options)
    {
        if (chosen.Mode == ApprovalOverrideMode.Autonomous)
        {
            return effective is { Locked: true } ? effective : null;
        }

        var asked = new ApproverRules
        {
            Assignees = chosen.Assignees,
            RequiredApprovers = chosen.RequiredApprovers ?? 1,
            ExpiresAfter = chosen.ExpiresAfter ?? options.DefaultExpiry,
        };
        if (effective is null)
        {
            return new Effective($"tenant:{chosen.Subject}", asked, null, false);
        }

        var tightened = Tighten(effective.Approvers, asked);
        if (!effective.Locked)
        {
            tightened = tightened with
            {
                Assignees = chosen.Assignees.Count > 0 ? chosen.Assignees : tightened.Assignees,
                ExpiresAfter = chosen.ExpiresAfter ?? tightened.ExpiresAfter,
            };
        }

        return effective with { Approvers = tightened };
    }

    private sealed record Effective(string Rule, ApproverRules Approvers, string? Reason, bool Locked);
}

/// <summary>What the approval policy answers for a call.</summary>
internal abstract record ApprovalEvaluation
{
    private ApprovalEvaluation()
    {
    }

    /// <summary>The call needs no approval.</summary>
    public sealed record NotNeeded : ApprovalEvaluation
    {
        public static NotNeeded Instance { get; } = new();
    }

    /// <summary>The call waits for approval.</summary>
    /// <param name="Need">Under which rule and approver rules.</param>
    public sealed record Needed(ApprovalNeed Need) : ApprovalEvaluation;

    /// <summary>The call is refused: its approval could never be given.</summary>
    /// <param name="Reason">What the model reads.</param>
    public sealed record Refused(string Reason) : ApprovalEvaluation;
}
