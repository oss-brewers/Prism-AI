using Prism.Agents.Events;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using Prism.Agents.Tools.Results;

namespace Prism.Agents.Hooks;

/// <summary>The after-tool-call hooks in execution (design 04, section 8; WP-1.10): when the tool has returned, or failed, and before its result
/// is recorded (T4), so that what the hooks left is what the journal holds and a replay returns, without asking them again. A change replaces
/// the result; a veto, or a hook that fails, records the call as failed with <c>hook.vetoed</c>, and the model reads the reason in place of the
/// result. The hooks see the result as the tool pipeline bounded and masked it, so that no hook is shown a credential the result policy
/// removes.</summary>
internal static class ToolResultHooks
{
    /// <summary>Applies the after-call hooks to a call's result.</summary>
    /// <param name="hooks">The hooks.</param>
    /// <param name="execution">The step's segment.</param>
    /// <param name="call">The call.</param>
    /// <param name="result">What the execution gave.</param>
    /// <param name="ct">Cancels the hooks.</param>
    /// <returns>The result to record.</returns>
    public static async ValueTask<ToolExecutionResult> ApplyAsync(HookPipeline hooks, StepExecution execution, ToolCallView call, ToolExecutionResult result, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(result);
        var outcome = await hooks.AfterToolCallAsync(new ToolCallHookContext
        {
            Tenant = execution.Run.Tenant,
            Run = execution.Run.Id,
            Agent = execution.Agent,
            Step = execution.Index,
            CallId = call.CallId,
            Tool = call.Tool,
            Risk = call.Risk,
            Arguments = call.EffectiveArguments ?? call.Arguments,
            Services = execution.Services ?? EmptyServices.Instance,
        }, new ToolResult
        {
            Outcome = result.Succeeded ? ToolCallOutcome.Succeeded : ToolCallOutcome.Failed,
            Content = result.Content,
            ErrorCode = result.ErrorCode,
            Truncated = result.Truncated,
            ResultFile = result.ResultFile,
        }, ct);
        if (outcome.Veto is { } reason)
        {
            return result with { Content = ToolResultPolicy.Str(DenialResult.Text(AgentErrorCodes.HookVetoed, reason)), ErrorCode = AgentErrorCodes.HookVetoed, Truncated = false, ResultFile = null };
        }

        return outcome.Changed ? result with { Content = outcome.Value.Content } : result;
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
