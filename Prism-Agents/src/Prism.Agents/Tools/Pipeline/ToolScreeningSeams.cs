using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The places in screening that later work packages fill, one set for each container (design 06, section 3): the before-call hooks
/// (WP-1.10), which run after the allow-list; the tool-call guardrails (WP-2.8), after the policy; and the approval policy (WP-4.6), after the agent's rules.
/// Each is a list of stages, empty until its work package registers its own; a stage that throws or does not answer within
/// <see cref="StageTimeout"/> denies the call. Like <c>PolicyServices</c>, the set is not a registration of the container, because each
/// registration of the core is a replaceable extension point and these are its own machinery.</summary>
internal sealed class ToolScreeningSeams
{
    private static readonly ConditionalWeakTable<object, ToolScreeningSeams> Sets = [];

    /// <summary>The before-call hooks: each may change the arguments or veto the call (<c>hook.vetoed</c>).</summary>
    public List<IToolScreeningStage> Hooks { get; } = [];

    /// <summary>The tool-call guardrails: each may allow, change, block or escalate; a failure is <c>guardrail.unavailable</c>.</summary>
    public List<IToolScreeningStage> Guardrails { get; } = [];

    /// <summary>The approval policy beyond the agent's own rules: the deployment's rules and the tenant's overrides.</summary>
    public List<IToolScreeningStage> Approvals { get; } = [];

    /// <summary>How long a stage may take before the call is denied (design 06, section 9: ten seconds).</summary>
    public TimeSpan StageTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The stages of screening, in the order of design 06, section 3: the allow-list, the hooks, argument validation, the tool policy,
    /// the guardrails, and the approval rules. The allow-list comes first (plan 03, WP-2.1), so that no hook, which is the host's code, is shown
    /// a call of a tool the step does not have.</summary>
    /// <returns>The stages.</returns>
    public IReadOnlyList<IToolScreeningStage> Stages() =>
        [ToolAllowList.Instance, .. Hooks, ToolArgumentValidation.Instance, ToolPolicyStage.Instance, .. Guardrails, AgentApprovalRules.Instance, .. Approvals];

    /// <summary>The set of a container: every provider of one container, its root and its scopes, shares it.</summary>
    /// <param name="services">A provider of the container.</param>
    /// <returns>The set.</returns>
    public static ToolScreeningSeams Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var key = (object?)services.GetService<IServiceScopeFactory>() ?? services;
        return Sets.GetValue(key, _ => new ToolScreeningSeams());
    }
}
