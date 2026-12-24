using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>What the tests of WP-2.1, WP-2.2 and WP-2.5 share: runs started with a user, the seams of screening, and stages that answer,
/// throw, hang or record the order they were asked in.</summary>
internal static class ToolRigs
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts a run of the agent <c>support</c>, for a user where one is given.</summary>
    public static async Task<RunCursor> StartAsync(this Rig rig, RunPrincipal? user, string text = "Where is my order 42?")
    {
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, text)], User = user }, Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }

    /// <summary>The seams of screening of the rig's container.</summary>
    public static ToolScreeningSeams Seams(this Rig rig) => ToolScreeningSeams.Of(rig.Host.Services);

    /// <summary>The text of the tool result that the model received for a call, from the session's history.</summary>
    public static async Task<string> ResultTextAsync(this Rig rig, RunCursor cursor, string callId) =>
        (await rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single(r => r.CallId == callId).Result?.ToString() ?? string.Empty;
}

/// <summary>A stage that answers with what its function decides, and records each call it was asked about, in the order of every stage that
/// shares its log.</summary>
internal sealed class StubStage(string name, Func<ToolScreeningCall, ToolVerdict> decide, ConcurrentQueue<string>? log = null) : IToolScreeningStage
{
    public string Name { get; } = name;

    public string FailureCode { get; init; } = AgentErrorCodes.PolicyUnavailable;

    public ConcurrentQueue<ToolScreeningCall> Seen { get; } = new();

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        Seen.Enqueue(call);
        log?.Enqueue(Name);
        return ValueTask.FromResult(decide(call));
    }

    public static StubStage Allowing(string name, ConcurrentQueue<string>? log = null) => new(name, _ => ToolVerdict.Allow.Unchanged, log);
}

/// <summary>A stage that throws.</summary>
internal sealed class ThrowingStage(string name) : IToolScreeningStage
{
    public string Name { get; } = name;

    public string FailureCode { get; init; } = AgentErrorCodes.PolicyUnavailable;

    public ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct) => throw new InvalidOperationException("secret-db.internal:5432 refused the connection");
}

/// <summary>A stage that never answers, and says when it was asked.</summary>
internal sealed class HangingStage(string name, bool ignoresCancellation = false) : IToolScreeningStage
{
    public string Name { get; } = name;

    public string FailureCode { get; init; } = AgentErrorCodes.PolicyUnavailable;

    public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask<ToolVerdict> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        Asked.TrySetResult();
        await Task.Delay(Timeout.Infinite, ignoresCancellation ? CancellationToken.None : ct);
        return ToolVerdict.Allow.Unchanged;
    }
}

/// <summary>A selector that offers what its function decides, and counts how often it was asked.</summary>
internal sealed class StubSelector(Func<ToolSelectionContext, ToolSelection> select) : IToolSelector
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public ConcurrentQueue<ToolSelectionContext> Contexts { get; } = new();

    public ValueTask<ToolSelection> SelectAsync(ToolSelectionContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        Contexts.Enqueue(context);
        return ValueTask.FromResult(select(context));
    }
}

/// <summary>A tool that keeps the context of every call it receives.</summary>
internal sealed class ContextProbe
{
    public ConcurrentQueue<ToolContext> Contexts { get; } = new();

    /// <summary>Completes when the probe has received the number of calls it waits for; null waits for none.</summary>
    public TaskCompletionSource? Gate { get; init; }

    public int GateCount { get; init; }

    public AIFunction Function => ToolFunctions.Create(WhoAmIAsync, "whoami", "Tells who the call is for.");

    private async Task<string> WhoAmIAsync(ToolContext context)
    {
        Contexts.Enqueue(context);
        if (Gate is { } gate)
        {
            if (Contexts.Count >= GateCount)
            {
                gate.TrySetResult();
            }

            await gate.Task.WaitAsync(context.Cancellation);
        }

        return $"{context.Run}/{context.Step}/{context.CallId}";
    }
}

/// <summary>Services of the rig's container.</summary>
internal static class RigServices
{
    public static T Get<T>(this Rig rig)
        where T : notnull => rig.Host.Services.GetRequiredService<T>();
}
