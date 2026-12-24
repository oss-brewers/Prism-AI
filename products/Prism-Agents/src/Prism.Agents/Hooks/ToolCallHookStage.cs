using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Hooks;

/// <summary>The before-tool-call hooks as a stage of screening (design 04, section 8; design 06, section 3): after the allow-list, before argument
/// validation and the policy, so that a hook is never shown a call of a tool the step does not have, and everything after it judges the
/// arguments it left. A change becomes the call's arguments, validated again and written at T1 (<c>ToolCallRecord.EffectiveArguments</c>); a
/// veto denies the call with <c>hook.vetoed</c>, and the model reads the reason. The verdict is written with the step's response, so a replay
/// never asks a hook again. Every container's screening seams hold it first among the hooks.</summary>
internal sealed class ToolCallHookStage : IToolScreeningStage
{
    private ToolCallHookStage()
    {
    }

    public static ToolCallHookStage Instance { get; } = new();

    public string Name => "the tool-call hooks";

    public string FailureCode => AgentErrorCodes.HookVetoed;

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        var hooks = HookPipeline.For(call.Agent, call.Services);
        if (!hooks.HasToolCallHooks)
        {
            return ToolVerdict.Allow.Unchanged;
        }

        var outcome = await hooks.BeforeToolCallAsync(new ToolCallHookContext
        {
            Tenant = call.Run.Tenant,
            Run = call.Run.Id,
            Agent = call.Agent,
            Step = call.Step,
            CallId = call.CallId,
            Tool = call.Tool,
            Risk = call.Binding?.Descriptor.Risk ?? ToolRisk.Destructive,
            Arguments = call.Arguments,
            Services = call.Services,
        }, ct);
        if (outcome.Veto is { } reason)
        {
            return new ToolVerdict.Deny(AgentErrorCodes.HookVetoed, reason);
        }

        return outcome.Changed ? new ToolVerdict.Allow(outcome.Value) : ToolVerdict.Allow.Unchanged;
    }
}
