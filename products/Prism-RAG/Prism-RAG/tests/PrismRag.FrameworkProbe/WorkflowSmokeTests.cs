using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace PrismRag.FrameworkProbe;

/// <summary>
/// The workflow behaviour the design relies on, run against the pinned framework: edges, conditions, fan-out
/// and fan-in, requests for outside input, checkpoints and shared state. Lockstep execution makes the order
/// of events deterministic.
/// </summary>
public class WorkflowSmokeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_executors__run_in_lockstep__yield_the_output_of_the_second()
    {
        ExecutorBinding upper = new UpperCaseExecutor();
        Func<string, string> reverse = text => new string([.. text.Reverse()]);
        var reverser = reverse.BindAsExecutor("reverse");
        var workflow = new WorkflowBuilder(upper).AddEdge(upper, reverser).WithOutputFrom(reverser).Build();

        var outputs = await RunAsync<string, string>(workflow, "abc");

        outputs.Should().Equal("CBA");
    }

    [Theory]
    [InlineData(4, "even")]
    [InlineData(7, "odd")]
    public async Task Conditional_edges__route_a_message_by_predicate(int number, string expected)
    {
        Func<int, int> passThrough = value => value;
        Func<int, string> sayEven = _ => "even";
        Func<int, string> sayOdd = _ => "odd";
        var start = passThrough.BindAsExecutor("start");
        var even = sayEven.BindAsExecutor("even");
        var odd = sayOdd.BindAsExecutor("odd");
        var workflow = new WorkflowBuilder(start)
            .AddEdge<int>(start, even, value => value % 2 == 0)
            .AddEdge<int>(start, odd, value => value % 2 != 0)
            .WithOutputFrom(even, odd)
            .Build();

        var outputs = await RunAsync<int, string>(workflow, number);

        outputs.Should().Equal(expected);
    }

    [Fact]
    public async Task Fan_out_and_fan_in_barrier__deliver_every_branch_to_the_join()
    {
        Func<string, string> passThrough = text => text;
        Func<string, string> left = text => $"left:{text}";
        Func<string, string> right = text => $"right:{text}";
        // Finding 2 in ProbeFindings.md: an executor may yield only the types it declares. A delegate that returns a
        // value declares that type; one that returns nothing and calls YieldOutputAsync is refused at run time.
        Func<string, string> collect = text => text;
        var start = passThrough.BindAsExecutor("start");
        ExecutorBinding[] branches = [left.BindAsExecutor("left"), right.BindAsExecutor("right")];
        var join = collect.BindAsExecutor("join");
        var workflow = new WorkflowBuilder(start)
            .AddFanOutEdge(start, branches)
            .AddFanInBarrierEdge(branches, join)
            .WithOutputFrom(join)
            .Build();

        var outputs = await RunAsync<string, string>(workflow, "x");

        outputs.Should().BeEquivalentTo("left:x", "right:x");
    }

    [Fact]
    public async Task RequestPort__raises_a_request_and_resumes_when_the_response_arrives()
    {
        var workflow = BuildApprovalWorkflow(out _);
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "delete the dataset", cancellationToken: Cancellation);

        var requests = new List<ExternalRequest>();
        var outputs = new List<string>();
        await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
        {
            if (workflowEvent is RequestInfoEvent request)
            {
                requests.Add(request.Request);
                request.Request.TryGetDataAs<string>(out var question).Should().BeTrue();
                question.Should().Be("Approve: delete the dataset?");
                await run.SendResponseAsync(request.Request.CreateResponse(true));
            }
            else if (workflowEvent is WorkflowOutputEvent output)
            {
                outputs.Add(output.As<string>()!);
            }
        }

        requests.Should().ContainSingle();
        outputs.Should().Equal("approved");
    }

    [Fact]
    public async Task Checkpoint__in_a_json_store__lets_a_new_run_resume_from_the_pending_request()
    {
        var store = new InMemoryJsonCheckpointStore();
        var manager = CheckpointManager.CreateJson(store);
        var workflow = BuildApprovalWorkflow(out _);
        const string sessionId = "probe-session";

        // First run: stop as soon as the request for approval is raised, as a host that is shut down would.
        CheckpointInfo? checkpoint = null;
        await using (var first = await InProcessExecution.Lockstep.WithCheckpointing(manager)
                         .RunStreamingAsync(workflow, "delete the dataset", sessionId, Cancellation))
        {
            await foreach (var workflowEvent in first.WatchStreamAsync(blockOnPendingRequest: false, Cancellation))
            {
                if (workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved })
                {
                    checkpoint = saved;
                }
            }
        }

        checkpoint.Should().NotBeNull();
        store.Count.Should().BePositive();
        (await manager.GetLatestCheckpointAsync(sessionId, Cancellation))!.CheckpointId.Should().Be(checkpoint!.CheckpointId);

        // Second run, as a new host would start it: the request is raised again and the answer completes the run.
        var resumedWorkflow = BuildApprovalWorkflow(out _);
        await using var resumed = await InProcessExecution.Lockstep.WithCheckpointing(manager)
            .ResumeStreamingAsync(resumedWorkflow, checkpoint, Cancellation);

        var outputs = new List<string>();
        await foreach (var workflowEvent in resumed.WatchStreamAsync(Cancellation))
        {
            if (workflowEvent is RequestInfoEvent request)
            {
                await resumed.SendResponseAsync(request.Request.CreateResponse(false));
            }
            else if (workflowEvent is WorkflowOutputEvent output)
            {
                outputs.Add(output.As<string>()!);
            }
        }

        outputs.Should().Equal("rejected");
    }

    [Fact]
    public async Task State__queued_under_a_scope_name_in_one_superstep__is_readable_by_another_executor_in_the_next()
    {
        const string Scope = "run";
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> write = async (text, context, ct) =>
        {
            await context.QueueStateUpdateAsync("length", text.Length, Scope, ct);
            return text;
        };
        Func<string, IWorkflowContext, CancellationToken, ValueTask<int>> read = (_, context, ct) => context.ReadStateAsync<int>("length", Scope, ct);
        var writer = write.BindAsExecutor("writer");
        var reader = read.BindAsExecutor("reader");
        var workflow = new WorkflowBuilder(writer).AddEdge(writer, reader).WithOutputFrom(reader).Build();

        var outputs = await RunAsync<string, int>(workflow, "four");

        outputs.Should().Equal(4);
    }

    [Fact]
    public async Task State__queued_without_a_scope_name__is_private_to_the_executor_that_wrote_it()
    {
        // Finding 3 in ProbeFindings.md: without a scope name, state belongs to one executor. Another executor
        // reading the same key sees nothing. Values that nodes share must be written under a named scope.
        Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> write = async (text, context, ct) =>
        {
            await context.QueueStateUpdateAsync("length", text.Length, ct);
            return text;
        };
        Func<string, IWorkflowContext, CancellationToken, ValueTask<int>> read = (_, context, ct) => context.ReadStateAsync<int>("length", ct);
        var writer = write.BindAsExecutor("writer");
        var reader = read.BindAsExecutor("reader");
        var workflow = new WorkflowBuilder(writer).AddEdge(writer, reader).WithOutputFrom(reader).Build();

        var outputs = await RunAsync<string, int>(workflow, "four");

        outputs.Should().Equal(0);
    }

    /// <summary>start asks for approval through a request port; finish turns the answer into the output.</summary>
    private static Workflow BuildApprovalWorkflow(out RequestPort port)
    {
        Func<string, string> ask = action => $"Approve: {action}?";
        Func<bool, string> decide = approved => approved ? "approved" : "rejected";
        var approval = RequestPort.Create<string, bool>("approval");
        port = approval;

        var start = ask.BindAsExecutor("start");
        var gate = approval.BindAsExecutor();
        var finish = decide.BindAsExecutor("finish");
        return new WorkflowBuilder(start).AddEdge(start, gate).AddEdge(gate, finish).WithOutputFrom(finish).Build();
    }

    private static async Task<List<TOutput>> RunAsync<TInput, TOutput>(Workflow workflow, TInput input)
        where TInput : notnull
    {
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, input, cancellationToken: Cancellation);

        var outputs = new List<TOutput>();
        await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
        {
            switch (workflowEvent)
            {
                case WorkflowOutputEvent output:
                    outputs.Add(output.As<TOutput>()!);
                    break;
                case WorkflowErrorEvent error:
                    throw new InvalidOperationException($"The workflow failed: {error.Data}");
            }
        }

        return outputs;
    }

    /// <summary>A class-based executor, to probe that form as well as the delegate-bound one.</summary>
    private sealed class UpperCaseExecutor() : Executor<string, string>("upper")
    {
        public override ValueTask<string> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            new(message.ToUpperInvariant());
    }

    /// <summary>The smallest checkpoint store: what the PostgreSQL store of WP-3.6 does, in a dictionary.</summary>
    private sealed class InMemoryJsonCheckpointStore : ICheckpointStore<JsonElement>
    {
        private readonly ConcurrentDictionary<(string Session, string Checkpoint), (JsonElement Value, CheckpointInfo? Parent)> _checkpoints = new();
        private int _sequence;

        public int Count => _checkpoints.Count;

        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
        {
            var info = new CheckpointInfo(sessionId, $"checkpoint-{Interlocked.Increment(ref _sequence):D4}");
            _checkpoints[(sessionId, info.CheckpointId)] = (value.Clone(), parent);
            return new(info);
        }

        public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key) =>
            _checkpoints.TryGetValue((sessionId, key.CheckpointId), out var entry)
                ? new(entry.Value)
                : throw new KeyNotFoundException($"There is no checkpoint '{key.CheckpointId}' for session '{sessionId}'.");

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) =>
            new(_checkpoints
                .Where(pair => pair.Key.Session == sessionId && (withParent is null || pair.Value.Parent?.CheckpointId == withParent.CheckpointId))
                .Select(pair => new CheckpointInfo(pair.Key.Session, pair.Key.Checkpoint))
                .OrderBy(info => info.CheckpointId, StringComparer.Ordinal)
                .ToList());
    }
}
