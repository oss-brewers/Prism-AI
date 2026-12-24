using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>A tenant's approval policy on Prism AI Workflow (design 08, section 4.5; HIL-10; WP-4.9): the policy a tenant stored for a gate
/// declaration of the run graph (<c>tool:&lt;name&gt;</c>, <c>risk:&lt;class&gt;</c>) through Prism AI Workflow's node configuration, the tenant's
/// own over the host's, and for a subject that has none there, the rule of the tenant's settings (the core's source, which this one wraps). A
/// mode of <c>RequireApproval</c>, or <c>Conditional</c>, whose predicate a stored policy cannot carry, asks for approval; <c>Autonomous</c> asks
/// for none where no locked rule does. The approvers, the quorum and the expiry go with it; an action on expiry that a stored policy sets is not
/// read, so that the rule's own stands and approval on expiry is never taken from a tenant. The evaluator applies the floor of a locked rule and
/// refuses a request with no approver. A store that cannot be read throws, and the policy fails closed.</summary>
internal sealed class GatePolicyOverrides(IServiceProvider services, IApprovalPolicyOverrides? settings) : IApprovalPolicyOverrides
{
    public async ValueTask<IReadOnlyList<TenantApprovalRule>> GetAsync(TenantId tenant, string agent, string? version, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        var rules = new Dictionary<string, TenantApprovalRule>(StringComparer.Ordinal);
        if (version is not null)
        {
            var store = services.GetRequiredService<IGatePolicyStore>();
            var workflow = AgentRunWorkflow.NameOf(agent);
            using var scope = TenantScope.Begin(tenant.Value);
            foreach (var scoped in new[] { await store.ListAsync(null, workflow, version, ct), await store.ListAsync(tenant.Value, workflow, version, ct) })
            {
                foreach (var (subject, gate) in scoped)
                {
                    if (subject.StartsWith("tool:", StringComparison.Ordinal) || subject.StartsWith("risk:", StringComparison.Ordinal))
                    {
                        rules[subject] = Rule(subject, gate);
                    }
                }
            }
        }

        foreach (var rule in settings is null ? [] : await settings.GetAsync(tenant, agent, version, ct))
        {
            rules.TryAdd(rule.Subject, rule);
        }

        return [.. rules.Values];
    }

    private static TenantApprovalRule Rule(string subject, ApprovalGate gate) => new()
    {
        Subject = subject,
        Mode = gate.Mode == ExecutionMode.Autonomous ? ApprovalOverrideMode.Autonomous : ApprovalOverrideMode.RequireApproval,
        Assignees = gate.Assignees,
        RequiredApprovers = Math.Max(1, gate.RequiredApprovers),
        ExpiresAfter = gate.Expiry > TimeSpan.Zero ? gate.Expiry : null,
    };
}
