using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The allow-list (design 06, sections 1 and 3; SEC-2): a call may run only if its tool is one of the agent's and one the step
/// offered. A function that exists in the process and is not in the agent's set cannot be reached; the model is told the tool does not
/// exist.</summary>
internal sealed class ToolAllowList : IToolScreeningStage
{
    public static ToolAllowList Instance { get; } = new();

    public string Name => "the allow-list";

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ToolVerdict verdict = call.Binding is null ? DenialResult.Unknown(call.Tool)
            : call.Offered is { } offered && !offered.Contains(call.Tool) ? DenialResult.NotOffered(call.Tool)
            : ToolVerdict.Allow.Unchanged;
        return ValueTask.FromResult(verdict);
    }
}

/// <summary>Argument validation (design 06, sections 3 and 4.1; TOOL-2): the arguments are checked against the tool's schema before anything
/// else may ask a person about them, and a call whose arguments the tool would refuse never runs.</summary>
internal sealed class ToolArgumentValidation : IToolScreeningStage
{
    public static ToolArgumentValidation Instance { get; } = new();

    public string Name => "argument validation";

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var schema = (call.Binding ?? throw new InvalidOperationException("Validation follows the allow-list.")).Descriptor.ParameterSchema;
        var errors = JsonSchemaChecker.Check(schema, call.Arguments);
        return ValueTask.FromResult<ToolVerdict>(errors.Count == 0 ? ToolVerdict.Allow.Unchanged : new ToolVerdict.Invalid(errors));
    }
}

/// <summary>The tool policy (design 06, section 3; design 09, section 2; TEN-5): the deployment's <c>Prism:Agents:Tools</c> narrowed by the
/// tenant's settings, at the settings version the run started with: the tools allowed, and the highest risk class. Admission refused a run
/// whose agent had a forbidden tool; this stage holds the rule at each call, where a tool joined later (a provider's) or the deployment's
/// policy changed. A store that cannot be read fails the stage, which denies the call.</summary>
internal sealed class ToolPolicyStage : IToolScreeningStage
{
    public static ToolPolicyStage Instance { get; } = new();

    public string Name => "the tool policy";

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var descriptor = (call.Binding ?? throw new InvalidOperationException("The policy follows the allow-list.")).Descriptor;
        var settings = await PolicyServices.Of(call.Services).Settings.GetAsync(call.Run.Tenant, call.Run.SettingsVersion, ct);
        return settings.Settings.Tools.Permits(descriptor) ? ToolVerdict.Allow.Unchanged : DenialResult.NotPermitted(call.Tool);
    }
}

/// <summary>The agent's approval rules (design 06, section 3; design 08, section 4.1; HIL-1): the first rule that covers the tool, by name or
/// by risk class, makes the call wait for its approvers. The deployment's rules before it and the tenant's overrides after it join with WP-4.6
/// and WP-4.9, behind the same seam.</summary>
internal sealed class AgentApprovalRules : IToolScreeningStage
{
    public static AgentApprovalRules Instance { get; } = new();

    public string Name => "the approval rules";

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var descriptor = (call.Binding ?? throw new InvalidOperationException("Approval follows the allow-list.")).Descriptor;
        ToolVerdict verdict = call.Agent.Approvals.Rules.FirstOrDefault(r => r.Covers(descriptor)) is { } rule
            ? new ToolVerdict.NeedsApproval(new ApprovalRequestSpec(rule.Approvers, rule.Expiry, $"A call of '{call.Tool}' needs the approval of {string.Join(", ", rule.Approvers)}."))
            : ToolVerdict.Allow.Unchanged;
        return ValueTask.FromResult(verdict);
    }
}
