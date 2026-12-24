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

    /// <summary>Stages after the deployment's and the agent's before-call hooks (<see cref="global::Prism.Agents.Hooks.ToolCallHookStage"/>, WP-1.10): each may change
    /// the arguments or veto the call (<c>hook.vetoed</c>).</summary>
    public List<IToolScreeningStage> Hooks { get; } = [];

    /// <summary>Stages after the agent's and the deployment's tool-call guardrails (<see cref="global::Prism.Agents.Guardrails.ToolCallGuardrailStage"/>, WP-2.8): each
    /// may allow, change, block or escalate; a failure is <c>guardrail.unavailable</c>.</summary>
    public List<IToolScreeningStage> Guardrails { get; } = [];

    /// <summary>Stages after the approval policy (<see cref="global::Prism.Agents.Approvals.ApprovalPolicyEvaluator"/>, which applies the deployment's rules and the
    /// agent's since WP-4.6): the tenant's overrides of WP-4.9.</summary>
    public List<IToolScreeningStage> Approvals { get; } = [];

    /// <summary>Which origins may call which tools (WP-2.10): the model's calls alone by default.</summary>
    public OriginPolicy Origins { get; set; } = OriginPolicy.ModelOnly;

    /// <summary>How long a stage may take before the call is denied (design 06, section 9: ten seconds).</summary>
    public TimeSpan StageTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The stages of screening, in the order of design 06, section 3: the allow-list, the hooks, argument validation, the tool policy,
    /// the guardrails, the approval rules, and last the question to the user of the built-in <c>ask_user</c> (WP-2.9). The allow-list comes first (plan 03, WP-2.1), so that no hook, which is the host's code, is shown
    /// a call of a tool the step does not have. The origin policy follows it (WP-2.10), so that no hook is shown a call from an origin that may
    /// not make it either.</summary>
    /// <returns>The stages.</returns>
    public IReadOnlyList<IToolScreeningStage> Stages() =>
        [ToolAllowList.Instance, ToolOriginStage.Instance, global::Prism.Agents.Hooks.ToolCallHookStage.Instance, .. Hooks, ToolArgumentValidation.Instance, ToolPolicyStage.Instance, global::Prism.Agents.Guardrails.ToolCallGuardrailStage.Instance, .. Guardrails,
            global::Prism.Agents.Approvals.ApprovalPolicyEvaluator.Instance, .. Approvals, AskUserStage.Instance];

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
