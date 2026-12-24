using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Orchestration;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>What the tests of WP-7.1 share: a rig whose agents <c>support</c> and <c>researcher</c> answer from the one scripted model, in the
/// order their steps ask it, and each have a tool <c>delegate</c> that starts a child run of another agent inside the step and advances it to its
/// end (<see cref="Delegator"/>), as the delegation of WP-7.2 will; and a tool <c>wait_forever</c> that waits until it is cancelled.</summary>
internal static class Trees
{
    public static async Task<(Rig Rig, Delegator Delegator)> RigAsync(ScriptedResponse[] script, Action<AgentBuilder>? root = null,
        Action<AgentBuilder>? researcher = null, bool runHost = false, Action<ToolOptions>? delegateTool = null, Delegator? delegator = null)
    {
        delegator ??= new Delegator();
        var waiting = ToolFunctions.Create(WaitForeverAsync, "wait_forever", "Waits until it is cancelled.");
        var note = ToolFunctions.Create(() => "noted", "note", "Takes a note.");
        var rig = await Steppers.RigAsync(script, a =>
            {
                a.AddTool(delegator.Function, ToolRisk.ReadOnly, delegateTool ?? (static _ => { })).WithParameters(p => p with { MaxOutputTokens = 50 });
                root?.Invoke(a);
            },
            h => h.WithTool(delegator.Function).WithTool(waiting).WithTool(note).WithAgent("researcher", a =>
            {
                a.WithInstructions("You find sources.").UseModel("scripted/helper").WithParameters(p => p with { MaxOutputTokens = 50 })
                    .AddTool(delegator.Function, ToolRisk.ReadOnly).AddTool(waiting, ToolRisk.ReadOnly).AddTool(note, ToolRisk.ReadOnly);
                researcher?.Invoke(a);
            }),
            runHost);
        return (rig, delegator);
    }

    /// <summary>A call of <c>delegate</c> asking for the task.</summary>
    public static ScriptedResponse Delegate(string callId, string task = "Find the order's history.") => ScriptedSteps.ToolCall("delegate", new { task }, callId);

    public static ScriptedResponse Note(string callId) => ScriptedSteps.ToolCall("note", null, callId);

    public static ScriptedResponse Wait(string callId) => ScriptedSteps.ToolCall("wait_forever", null, callId);

    /// <summary>The runs of the tree of a root, by depth then creation.</summary>
    public static async Task<List<RunRecord>> TreeAsync(this Rig rig, RunCursor root) =>
        [.. (await rig.Runs.ListAsync(root.Tenant, new RunQuery { RootRun = root.Run, Limit = 200 }, Ct)).Items.OrderBy(r => r.Depth).ThenBy(r => r.CreatedAt)];

    public static TreeBudget Budget(this Rig rig) => new(rig.Runs, rig.Journal);

    public static ChildRuns Children(this Rig rig) => new(rig.Host.Services);

    private static async Task<string> WaitForeverAsync(ToolContext context)
    {
        WaitStarted.TrySetResult();
        await Task.Delay(Timeout.Infinite, context.Cancellation);
        return "unreachable";
    }

    /// <summary>Set when a <c>wait_forever</c> call has started; one test uses it (<see cref="TreeCancellationTests"/>).</summary>
    public static TaskCompletionSource WaitStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>A tool that delegates a task to another agent as a child run of the calling run (design 04, section 10.2), through
/// <see cref="ChildRuns"/>: a refused start, or a child that did not complete, is a result with the reason, which the calling model reads; with
/// <see cref="ThrowOnFailure"/> a child that did not complete fails the call instead.</summary>
internal sealed class Delegator
{
    /// <summary>The agent each call delegates to.</summary>
    public string Target { get; set; } = "researcher";

    public bool ThrowOnFailure { get; set; }

    /// <summary>Every start, in order.</summary>
    public ConcurrentQueue<ChildStart> Starts { get; } = new();

    public AIFunction Function => field ??= ToolFunctions.Create(DelegateAsync, "delegate", "Delegates a task to another agent and returns its answer.");

    private async Task<string> DelegateAsync(string task, ToolContext context)
    {
        var scope = RunScope.Current ?? throw new InvalidOperationException("A delegation runs inside a step.");
        var children = new ChildRuns(context.Services);
        var start = await children.StartAsync(context.Tenant, context.Run, context.Step, context.CallId, Target, [new ChatMessage(ChatRole.User, task)], context.Cancellation);
        Starts.Enqueue(start);
        if (start.Error is { } refused)
        {
            return $"refused: {refused.Code}: {refused.Message}";
        }

        var outcome = await children.RunAsync(start.Run!, scope.Segment, context.Cancellation);
        var completion = outcome is StepOutcome.Finished finished ? finished.Completion : throw new InvalidOperationException($"The child stopped with {outcome}.");
        if (completion.Status == RunStatus.Completed)
        {
            return completion.Output ?? string.Empty;
        }

        var reason = $"failed: {completion.Error?.Code}: {completion.Error?.Message}";
        return ThrowOnFailure ? throw new InvalidOperationException(reason) : reason;
    }
}
