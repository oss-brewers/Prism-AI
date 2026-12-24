using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Approvals;
using Prism.Agents.Guardrails;
using Prism.Agents.Hosting;

namespace Prism.Agents;

/// <summary>Registers what approvals and guardrails need beyond an agent's own definition (design 06, section 9; design 08, section 4.7).</summary>
public static class PrismAgentsBuilderApprovalExtensions
{
    /// <summary>Decides approvals inline with the in-process host (design 08, section 4.7; WP-4.11): as a run parks on an approval, the host gives
    /// the approver the full request, read from the journal, and applies the decision it returns through the approver rules, as a decision of the
    /// name it gives. An approver that returns null leaves the request to a person. For tests, samples and a host's own policy code; another
    /// run host does not ask it.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="approver">Decides a request, or returns null.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseInlineApprover(this PrismAgentsBuilder builder, Func<ApprovalRequestSpec, CancellationToken, ValueTask<ApprovalOutcome?>> approver)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(approver);
        builder.Services.Replace(ServiceDescriptor.Singleton(new InlineApprover(approver)));
        return builder;
    }

    /// <summary>Adds an input guardrail for every agent of the deployment: it runs before the agent's own (design 06, section 9).</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="guardrail">The guardrail.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddGuardrail(this PrismAgentsBuilder builder, IInputGuardrail guardrail)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(guardrail);
        builder.Services.AddSingleton(guardrail);
        return builder;
    }

    /// <summary>Adds a tool-call guardrail for every agent of the deployment: it runs before the agent's own. A deployment's guardrail that
    /// escalates has its call denied, since it names no approver.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="guardrail">The guardrail.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddGuardrail(this PrismAgentsBuilder builder, IToolCallGuardrail guardrail)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(guardrail);
        builder.Services.AddSingleton(guardrail);
        return builder;
    }

    /// <summary>Adds an output guardrail for every agent of the deployment: it runs before the agent's own.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="guardrail">The guardrail.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddGuardrail(this PrismAgentsBuilder builder, IOutputGuardrail guardrail)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(guardrail);
        builder.Services.AddSingleton(guardrail);
        return builder;
    }
}
