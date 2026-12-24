using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace Prism.Agents.FrameworkProbe;

/// <summary>
/// The framework behaviours Prism AI Workflow relies on (its change plan, work package W0.2): executor
/// binding, a checkpoint per superstep and the resume from one, the request and response ports, a halt in
/// the middle of a superstep, and the protected lifecycle hooks its framework-executor adapter forwards.
/// One probe, run by every component at the suite's pinned version.
/// </summary>
public static class WorkflowProbe
{
    public static async Task RunAsync()
    {
        Console.WriteLine();
        Console.WriteLine("==================== WF: Prism AI Workflow's reliance on Microsoft.Agents.AI.Workflows ====================");

        Hooks();
        await BindingAsync();
        await CheckpointsAsync();
        await RequestPortAsync();
        await HaltAsync();
    }

    /// <summary>WF1: the five hooks the adapter forwards by reflection exist, are not public, and keep their signature.</summary>
    private static void Hooks()
    {
        string[] hooks = ["InitializeAsync", "OnMessageDeliveryStartingAsync", "OnMessageDeliveryFinishedAsync", "OnCheckpointingAsync", "OnCheckpointRestoredAsync"];
        foreach (string hook in hooks)
        {
            MethodInfo? method = typeof(Executor).GetMethod(
                hook, BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IWorkflowContext), typeof(CancellationToken)]);
            Checks.Record("WF1", $"Executor.{hook}(IWorkflowContext, CancellationToken) exists and is not public", method is not null);

            MethodInfo? publicEquivalent = typeof(Executor).GetMethod(hook, BindingFlags.Public | BindingFlags.Instance);
            Checks.Record("WF1", $"Executor.{hook} has a public equivalent the adapter could call instead", publicEquivalent is not null);
        }
    }

    /// <summary>WF2: a typed executor is bound by its message type, and its result travels the edge.</summary>
    private static async Task BindingAsync()
    {
        var counts = new ConcurrentDictionary<string, int>();
        Workflow workflow = Chain(counts);
        var store = new MemoryCheckpointStore();

        List<WorkflowEvent> events = await DrainAsync(
            await InProcessExecution.RunStreamingAsync(workflow, 1, CheckpointManager.CreateJson(store), "wf2"));

        Checks.Record("WF2", "an int sent to the first executor reaches the second as its return value (1 -> 2 -> 3)",
            events.OfType<WorkflowOutputEvent>().Any(e => e.Data is 3));
        Checks.Record("WF2", "DescribeProtocol reports the typed route the adapter re-creates",
            new AddOne("probe", counts).DescribeProtocol().Accepts.Contains(typeof(int)));
    }

    /// <summary>WF3: one checkpoint per superstep, ordered by commit; a resume from the first runs only what follows it.</summary>
    private static async Task CheckpointsAsync()
    {
        var counts = new ConcurrentDictionary<string, int>();
        var store = new MemoryCheckpointStore();
        List<WorkflowEvent> events = await DrainAsync(
            await InProcessExecution.RunStreamingAsync(Chain(counts), 1, CheckpointManager.CreateJson(store), "wf3"));

        CheckpointInfo[] committed = [.. events.OfType<SuperStepCompletedEvent>().Select(e => e.CompletionInfo?.Checkpoint).OfType<CheckpointInfo>()];
        Checks.Record("WF3", "every completed superstep reports the checkpoint it committed", committed.Length == events.OfType<SuperStepCompletedEvent>().Count());
        Checks.Record("WF3", "the checkpoint store was asked for one checkpoint per superstep", store.Created == committed.Length);

        counts.Clear();
        List<WorkflowEvent> resumed = await DrainAsync(
            await InProcessExecution.ResumeStreamingAsync(Chain(counts), committed[0], CheckpointManager.CreateJson(store)));

        Checks.Record("WF3", "a resume from the first checkpoint does not run the first executor again", counts.GetValueOrDefault("first") == 0);
        Checks.Record("WF3", "a resume from the first checkpoint runs the second executor once", counts.GetValueOrDefault("second") == 1);
        Checks.Record("WF3", "the resumed run yields the same output", resumed.OfType<WorkflowOutputEvent>().Any(e => e.Data is 3));
    }

    /// <summary>WF4: a request port raises its request, the stream ends without blocking, and a response resumes the run.</summary>
    private static async Task RequestPortAsync()
    {
        var counts = new ConcurrentDictionary<string, int>();
        ExecutorBinding start = new AddOne("start", counts);
        ExecutorBinding ask = RequestPort.Create<int, string>("ask");
        ExecutorBinding answer = new Echo("answer");
        Workflow workflow = new WorkflowBuilder(start).AddEdge(start, ask).AddEdge(ask, answer).WithOutputFrom(answer).Build();

        StreamingRun run = await InProcessExecution.RunStreamingAsync(workflow, 1, CheckpointManager.CreateJson(new MemoryCheckpointStore()), "wf4");
        await using (run)
        {
            List<WorkflowEvent> first = await DrainAsync(run, dispose: false);
            RequestInfoEvent? request = first.OfType<RequestInfoEvent>().FirstOrDefault();
            Checks.Record("WF4", "the port raises a RequestInfoEvent with the message it was sent", request is not null && request.Request.TryGetDataAs(out int asked) && asked == 2);
            Checks.Record("WF4", "the stream ends with the request pending, when not blocking on it", first.OfType<WorkflowOutputEvent>().Any() == false);

            if (request is not null)
            {
                await run.SendResponseAsync(request.Request.CreateResponse("two"));
                List<WorkflowEvent> second = await DrainAsync(run, dispose: false);
                Checks.Record("WF4", "the response is delivered to the port's successor", second.OfType<WorkflowOutputEvent>().Any(e => e.Data is "two"));
            }
        }
    }

    /// <summary>WF5: a halt asked for inside a delivery ends the stream with no further superstep.</summary>
    private static async Task HaltAsync()
    {
        var counts = new ConcurrentDictionary<string, int>();
        ExecutorBinding halt = new Halts("halts", counts);
        ExecutorBinding after = new AddOne("after", counts);
        Workflow workflow = new WorkflowBuilder(halt).AddEdge(halt, after).WithOutputFrom(after).Build();

        List<WorkflowEvent> events = await DrainAsync(
            await InProcessExecution.RunStreamingAsync(workflow, 1, CheckpointManager.CreateJson(new MemoryCheckpointStore()), "wf5"));

        Checks.Record("WF5", "RequestHaltAsync ends the stream", counts.GetValueOrDefault("halts") == 1);
        Checks.Record("WF5", "no executor after the halting one runs", counts.GetValueOrDefault("after") == 0);
        Checks.Record("WF5", "the halted run yields no output", !events.OfType<WorkflowOutputEvent>().Any());
    }

    private static Workflow Chain(ConcurrentDictionary<string, int> counts)
    {
        ExecutorBinding first = new AddOne("first", counts);
        ExecutorBinding second = new AddOne("second", counts);
        return new WorkflowBuilder(first).AddEdge(first, second).WithOutputFrom(second).Build();
    }

    private static async Task<List<WorkflowEvent>> DrainAsync(StreamingRun run, bool dispose = true)
    {
        var events = new List<WorkflowEvent>();
        try
        {
            await foreach (WorkflowEvent evt in run.WatchStreamAsync(blockOnPendingRequest: false))
            {
                events.Add(evt);
            }
        }
        finally
        {
            if (dispose)
            {
                await run.DisposeAsync();
            }
        }

        return events;
    }

    private sealed class AddOne(string id, ConcurrentDictionary<string, int> counts) : Executor<int, int>(id)
    {
        public override ValueTask<int> HandleAsync(int message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            counts.AddOrUpdate(Id, 1, (_, n) => n + 1);
            return ValueTask.FromResult(message + 1);
        }
    }

    private sealed class Echo(string id) : Executor<string, string>(id)
    {
        public override ValueTask<string> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(message);
    }

    private sealed class Halts(string id, ConcurrentDictionary<string, int> counts) : Executor<int, int>(id)
    {
        public override async ValueTask<int> HandleAsync(int message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            counts.AddOrUpdate(Id, 1, (_, n) => n + 1);
            await context.RequestHaltAsync();
            return message;
        }
    }

    /// <summary>The smallest checkpoint store: in memory, oldest first.</summary>
    private sealed class MemoryCheckpointStore : ICheckpointStore<JsonElement>
    {
        private readonly ConcurrentDictionary<string, (int Order, JsonElement Value, string? Parent)> _checkpoints = new();
        private int _order;

        public int Created => _checkpoints.Count;

        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
        {
            string id = $"cp-{Interlocked.Increment(ref _order):D4}";
            _checkpoints[$"{sessionId}/{id}"] = (_order, value.Clone(), parent?.CheckpointId);
            return ValueTask.FromResult(new CheckpointInfo(sessionId, id));
        }

        public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
            => ValueTask.FromResult(_checkpoints[$"{sessionId}/{key.CheckpointId}"].Value);

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null)
            => ValueTask.FromResult<IEnumerable<CheckpointInfo>>([.. _checkpoints
                .Where(c => c.Key.StartsWith(sessionId + "/", StringComparison.Ordinal))
                .Where(c => withParent is null || c.Value.Parent == withParent.CheckpointId)
                .OrderBy(c => c.Value.Order)
                .Select(c => new CheckpointInfo(sessionId, c.Key[(sessionId.Length + 1)..]))]);
    }
}
