using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Models;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Tests.Runtime;

/// <summary>What the tests of WP-1.5 share: a host with a scripted model and an agent with fake tools, a run admitted by the runner, a new
/// stepper for every step, a segment, and a journal that records its writes and can stop the process between them.</summary>
internal static class Steppers
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A host whose agent <c>support</c> answers from the scripted model <c>helper</c>, with a read-only tool <c>find_order</c>, a
    /// state-changing tool <c>refund_order</c> and a destructive tool <c>close_account</c>, each a <see cref="FakeTool"/>.</summary>
    public static async Task<Rig> RigAsync(ScriptedResponse[] script, Action<AgentBuilder>? agent = null, Action<AgentTestHost.Builder>? host = null)
    {
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday");
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("refunded");
        var close = new FakeTool("close_account", "Closes an account.").Returns("closed");
        var recording = new RecordingGateway();
        var builder = AgentTestHost.Create()
            .WithModel("helper", script)
            .WithTool(find).WithTool(refund).WithTool(close)
            .WithAgent("support", a =>
            {
                a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                    .AddTool(find, ToolRisk.ReadOnly).AddTool(refund, ToolRisk.StateChanging).AddTool(close, ToolRisk.Destructive);
                agent?.Invoke(a);
            })
            .RecordingRequests(recording);
        host?.Invoke(builder);
        return new Rig(await builder.BuildAsync(Ct), recording, find, refund, close);
    }

    public static ChatMessage Ask(string text = "Where is my order 42?") => new(ChatRole.User, text);
}

/// <summary>A host, its gateway's requests and its tools.</summary>
internal sealed class Rig(AgentTestHost host, RecordingGateway gateway, FakeTool find, FakeTool refund, FakeTool close) : IAsyncDisposable
{
    public AgentTestHost Host { get; } = host;

    public RecordingGateway Gateway { get; } = gateway;

    public FakeTool Find { get; } = find;

    public FakeTool Refund { get; } = refund;

    public FakeTool Close { get; } = close;

    public IStepJournal Journal => Host.Services.GetRequiredService<IStepJournal>();

    public IRunStore Runs => Host.Services.GetRequiredService<IRunStore>();

    public ScriptedChatClient Model => Host.Model("helper");

    /// <summary>The model calls made so far: every request the gateway was asked for a client for.</summary>
    public int ModelCalls => Gateway.Requests.Count;

    /// <summary>Admits a run, as WP-1.6 does, and returns the cursor of its first step.</summary>
    public async Task<RunCursor> StartAsync(string text = "Where is my order 42?")
    {
        var handle = await Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask(text)] }, Steppers.Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }

    /// <summary>A new stepper, as any process would make, over the host's stores or a journal given.</summary>
    public RunStepper Stepper(IStepJournal? journal = null, bool streaming = false) =>
        new(Host.Services, journal ?? Journal, Host.Services.GetRequiredService<ISessionStore>(), Host.Services.GetRequiredService<ITenantStore>(),
            Host.Services.GetRequiredService<IAgentCatalog>(), Host.Time)
        {
            Streaming = streaming,
        };

    /// <summary>Advances the run with a new stepper for every step until it finishes, waits, is suspended or is superseded.</summary>
    public async Task<List<StepOutcome>> RunAsync(RunCursor cursor, TestSegment? segment = null, IStepJournal? journal = null, bool streaming = false)
    {
        var outcomes = new List<StepOutcome>();
        segment ??= new TestSegment();
        for (var i = 0; i < 40; i++)
        {
            var outcome = await Stepper(journal, streaming).AdvanceAsync(cursor, segment, Steppers.Ct);
            outcomes.Add(outcome);
            if (outcome is not StepOutcome.Continue next)
            {
                return outcomes;
            }

            cursor = next.Next;
        }

        throw new InvalidOperationException("The run did not stop within 40 steps.");
    }

    public async Task<RunRecord> RecordAsync(RunCursor cursor) => (await Runs.GetAsync(cursor.Tenant, cursor.Run, Steppers.Ct))!;

    public async Task<StepRecord?> StepAsync(RunCursor cursor, int step) => (await Journal.ReadAsync(cursor.Tenant, cursor.Run, step, Steppers.Ct)).Step;

    /// <summary>The session's messages, in order.</summary>
    public async Task<List<ChatMessage>> HistoryAsync(RunCursor cursor)
    {
        var run = await RecordAsync(cursor);
        var messages = new List<ChatMessage>();
        await foreach (var message in Host.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(cursor.Tenant, run.Session, MessageRange.All, Steppers.Ct))
        {
            messages.Add(message.ToChatMessage());
        }

        return messages;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>A segment of a host: an instance name and the answers it resumes a step with.</summary>
internal sealed class TestSegment(string instance = "instance-1") : IRunSegment
{
    public string HostInstance { get; } = instance;

    public bool StopRequested { get; set; }

    public IReadOnlyList<RequestAnswer> Answers { get; set; } = [];
}

/// <summary>The process stopped: thrown by <see cref="RecordingJournal"/> between two writes of a step.</summary>
internal sealed class SimulatedCrashException(string point) : Exception($"The process stopped at {point}.");

/// <summary>A journal that records each write of a step as T1 to T5, and can stop the process once just before or just after one, or hold
/// a write until it is released.</summary>
internal sealed class RecordingJournal(IStepJournal inner) : IStepJournal
{
    private readonly ConcurrentQueue<string> _writes = new();

    public StoreDescriptor Descriptor => inner.Descriptor;

    /// <summary>The writes, in order: <c>T1:0</c>, <c>T3:0:call</c>, and so on.</summary>
    public IReadOnlyList<string> Writes => [.. _writes];

    /// <summary>The write to stop before, such as <c>T1</c> or <c>T4</c>; once.</summary>
    public string? CrashBefore { get; set; }

    /// <summary>The write to stop after, once it is durable; once.</summary>
    public string? CrashAfter { get; set; }

    /// <summary>A write that waits until <see cref="Release"/>, such as <c>T1</c>; it then proceeds.</summary>
    public string? HoldBefore { get; set; }

    public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _release.TrySetResult();

    public ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct) => inner.ReadAsync(tenant, run, stepIndex, ct);

    public ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct) =>
        WriteAsync("T1", $"T1:{stepIndex}", () => inner.RecordResponseAsync(tenant, run, stepIndex, response, calls, ct));

    public ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct) =>
        WriteAsync("T2", $"T2:{stepIndex}", () => inner.RecordDecisionsAsync(tenant, run, stepIndex, decisions, ct));

    public async ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct)
    {
        var attempt = 0;
        await WriteAsync("T3", $"T3:{stepIndex}:{callId}", async () => attempt = await inner.MarkCallStartedAsync(tenant, run, stepIndex, callId, startedAt, ct));
        return attempt;
    }

    public ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct) =>
        WriteAsync("T4", $"T4:{stepIndex}:{callId}", () => inner.RecordResultAsync(tenant, run, stepIndex, callId, result, audit, ct));

    public async ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct)
    {
        var result = StepCommitResult.Committed;
        await WriteAsync("T5", $"T5:{stepIndex}", async () => result = await inner.CommitStepAsync(tenant, run, stepIndex, commit, ct));
        return result;
    }

    private async ValueTask WriteAsync(string kind, string name, Func<ValueTask> write)
    {
        if (string.Equals(HoldBefore, kind, StringComparison.Ordinal))
        {
            HoldBefore = null;
            Held.TrySetResult();
            await _release.Task;
        }

        if (string.Equals(CrashBefore, kind, StringComparison.Ordinal))
        {
            CrashBefore = null;
            throw new SimulatedCrashException($"before {name}");
        }

        await write();
        _writes.Enqueue(name);
        if (string.Equals(CrashAfter, kind, StringComparison.Ordinal))
        {
            CrashAfter = null;
            throw new SimulatedCrashException($"after {name}");
        }
    }
}
