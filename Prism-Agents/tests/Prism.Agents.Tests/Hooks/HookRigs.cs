using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Hooks;

/// <summary>A hook of each kind in one, whose decisions are given by functions, that records each operation it was asked about (in a log
/// shared with other hooks, as <c>name:operation</c>), and that can throw or hang instead of answering.</summary>
internal sealed class ScriptedHook(string name, ConcurrentQueue<string>? log = null) : IRunHook, IModelCallHook, IToolCallHook
{
    public string Name { get; } = name;

    public ConcurrentQueue<string> Log { get; } = log ?? new();

    public Func<RunHookContext, HookDecision<RunEdit>>? BeforeRun { get; init; }

    public Func<RunHookContext, RunResult, HookDecision<RunOutputEdit>>? AfterRun { get; init; }

    public Func<ModelCallHookContext, HookDecision<ModelRequestEdit>>? BeforeModel { get; init; }

    public Func<ModelCallHookContext, ChatResponse, HookDecision<ModelResponseEdit>>? AfterModel { get; init; }

    public Func<ToolCallHookContext, HookDecision<ToolCallEdit>>? BeforeTool { get; init; }

    public Func<ToolCallHookContext, ToolResult, HookDecision<ToolResultEdit>>? AfterTool { get; init; }

    /// <summary>The operation at which the hook throws, such as <c>before-tool</c>.</summary>
    public string? ThrowsAt { get; init; }

    /// <summary>The operation at which the hook never answers until it is cancelled.</summary>
    public string? HangsAt { get; init; }

    /// <summary>Set when the hook is asked about <see cref="HangsAt"/>.</summary>
    public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RunHookContext? LastRun { get; private set; }

    public RunResult? LastResult { get; private set; }

    public ModelCallHookContext? LastModelCall { get; private set; }

    public ChatResponse? LastResponse { get; private set; }

    public ToolCallHookContext? LastToolCall { get; private set; }

    public ToolResult? LastToolResult { get; private set; }

    /// <summary>The operations the hook was asked about, without its name, in order.</summary>
    public IReadOnlyList<string> Seen => [.. Log.Where(e => e.StartsWith(Name + ":", StringComparison.Ordinal)).Select(e => e[(Name.Length + 1)..])];

    public ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct)
    {
        LastRun = context;
        return AnswerAsync("before-run", () => BeforeRun?.Invoke(context) ?? HookDecision<RunEdit>.Continue, ct);
    }

    public ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct)
    {
        LastResult = result;
        return AnswerAsync("after-run", () => AfterRun?.Invoke(context, result) ?? HookDecision<RunOutputEdit>.Continue, ct);
    }

    public ValueTask<HookDecision<ModelRequestEdit>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct)
    {
        LastModelCall = context;
        return AnswerAsync("before-model", () => BeforeModel?.Invoke(context) ?? HookDecision<ModelRequestEdit>.Continue, ct);
    }

    public ValueTask<HookDecision<ModelResponseEdit>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct)
    {
        LastResponse = response;
        return AnswerAsync("after-model", () => AfterModel?.Invoke(context, response) ?? HookDecision<ModelResponseEdit>.Continue, ct);
    }

    public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct)
    {
        LastToolCall = context;
        return AnswerAsync("before-tool", () => BeforeTool?.Invoke(context) ?? HookDecision<ToolCallEdit>.Continue, ct);
    }

    public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct)
    {
        LastToolResult = result;
        return AnswerAsync("after-tool", () => AfterTool?.Invoke(context, result) ?? HookDecision<ToolResultEdit>.Continue, ct);
    }

    private async ValueTask<HookDecision<TEdit>> AnswerAsync<TEdit>(string operation, Func<HookDecision<TEdit>> decide, CancellationToken ct)
        where TEdit : class
    {
        Log.Enqueue($"{Name}:{operation}");
        if (operation == ThrowsAt)
        {
            throw new InvalidOperationException("secret-hook-store.internal refused the connection");
        }

        if (operation == HangsAt)
        {
            Asked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        return decide();
    }
}

internal static class HookRigs
{
    /// <summary>Registers a hook of each kind on the agent.</summary>
    public static AgentBuilder AddHooks(this AgentBuilder agent, ScriptedHook hook) =>
        agent.AddHook((IRunHook)hook).AddHook((IModelCallHook)hook).AddHook((IToolCallHook)hook);

    /// <summary>A response with the text given in place of the model's.</summary>
    public static ChatResponse Saying(string text) => new(new ChatMessage(ChatRole.Assistant, text));
}
