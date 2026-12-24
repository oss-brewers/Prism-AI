using Prism.Agents.Runs;

namespace Prism.Agents.Hooks;

/// <summary>A hook before and after a run (design 04, section 8; AGT-9). Before: after admission, before the run and its input are written; a
/// change replaces the input, a veto ends the run failed with <c>hook.vetoed</c>. After: when the final answer has passed its schema, before the
/// output guardrails and the last commit; a change replaces the output, a veto ends the run failed and withholds the output. For a run that ends
/// without an answer the after-run hook is called to observe, and its decision is ignored.</summary>
/// <remarks>A hook that throws, or does not answer within the agent's hook time limit, vetoes: a check that cannot be made never passes
/// (SEC-9).</remarks>
public interface IRunHook
{
    /// <summary>Decides on a run before it starts.</summary>
    /// <param name="context">The run, with its input.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct);

    /// <summary>Decides on a run's output, or observes how a run without an answer ended.</summary>
    /// <param name="context">The run.</param>
    /// <param name="result">The run's result as it stands before the last commit: its status, reason, output and usage. Its events, messages and
    /// model calls are not filled in.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct);
}

/// <summary>A hook before and after a model call (design 04, section 8; AGT-9). Before: after the limits are checked, before the gateway; a
/// change replaces the messages or the options and is recorded in the step's request manifest. After: before the response is recorded; a change
/// replaces the response and the journal holds what the hook returned. A veto of either ends the run failed with <c>hook.vetoed</c>.</summary>
/// <remarks>A replayed step is answered from the journal and asks neither hook again.</remarks>
public interface IModelCallHook
{
    /// <summary>Decides on a model call before it is made.</summary>
    /// <param name="context">The call, with its messages and options.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct);

    /// <summary>Decides on a model's response before it is recorded.</summary>
    /// <param name="context">The call.</param>
    /// <param name="response">The response, as the hooks after this one left it.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, Microsoft.Extensions.AI.ChatResponse response, CancellationToken ct);
}

/// <summary>A hook before and after a tool call (design 04, section 8; AGT-9). Before: at screening, after the allow-list and before validation
/// and the policy; a change replaces the arguments, which the policy, the guardrails and an approver then see; a veto denies the call and the
/// model reads the reason. After: when the tool has returned, before its result is limited and recorded; a change replaces the result, a veto
/// gives the model the reason in its place.</summary>
/// <remarks>The before-call decision is written with the step's response and the result with the call, so a replayed step asks neither hook
/// again. A hook cannot widen what policy allows: everything after it in screening still judges the call.</remarks>
public interface IToolCallHook
{
    /// <summary>Decides on a tool call at screening.</summary>
    /// <param name="context">The call, with its arguments.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct);

    /// <summary>Decides on a tool's result before it is recorded.</summary>
    /// <param name="context">The call, with the arguments it ran with.</param>
    /// <param name="result">What the tool gave, as the hooks after this one left it.</param>
    /// <param name="ct">Cancelled when the hook's time is up.</param>
    /// <returns>The decision.</returns>
    ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, Tools.ToolResult result, CancellationToken ct);
}
