using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.AI.Tests.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using static PrismRag.AI.Tests.Runs.RunsTesting;
using RunStatus = PrismRag.AI.Runs.RunStatus;

namespace PrismRag.AI.Tests.Runs;

[Trait("Category", "Component")]
public sealed class SuspendResumeTests
{
    private const string AskNodes = """{"id":"begin","type":"begin"},{"id":"ask","type":"ask","config":{"prompt":"Your name?","schema":{"type":"object","required":["name"],"properties":{"name":{"type":"string"}}}}},{"id":"reply","type":"message","config":{"outputs":{"content":"Hello {{ask.answer.name}}"}}}""";
    private const string AskEdges = """{"from":"begin","to":"ask"},{"from":"ask","to":"reply"}""";

    private static Task<List<RunEvent>> StartAsync(AgentHarness harness, RunRequest request) => InAsync(request.Workspace, () => AllAsync(harness.Runs.StartAsync(request, Cancellation)));

    [Fact]
    public async Task A_request__suspends_the_run_and_closes_the_stream__and_is_persisted()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();

        var events = await StartAsync(harness, harness.Agent(workspace, "ask-1", AskNodes, AskEdges));
        var run = events[0].Run;

        events[^1].Type.Should().Be(RunEventTypes.RunSuspended);
        var asked = events.Should().ContainSingle(runEvent => runEvent.Type == RunEventTypes.InputRequested).Which;
        asked.NodeId.Should().Be("ask");
        asked.Data.GetProperty("portId").GetString().Should().Be("input:ask");
        asked.Data.GetProperty("data").GetProperty("data").GetProperty("prompt").GetString().Should().Be("Your name?");
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM pending_requests WHERE run_id = @run AND answered_at IS NULL", ("run", run.Value))).Should().Be(1);
        await harness.UntilStatusAsync(run, "suspended");
        (await harness.ColumnAsync(run, "suspended_at")).Should().NotBeNull();
        harness.Log.Calls.Should().NotContain("reply");
    }

    [Fact]
    public async Task A_reply__resumes_the_run_to_its_end__and_a_second_reply_is_ignored()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var events = await StartAsync(harness, harness.Agent(workspace, "ask-2", AskNodes, AskEdges));
        var run = events[0].Run;
        var requestId = events.Single(runEvent => runEvent.Type == RunEventTypes.InputRequested).Data.GetProperty("requestId").GetString()!;

        var resumed = await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { name = "Ann" })), Cancellation)));
        var again = await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { name = "Bob" })), Cancellation)));
        await harness.UntilStatusAsync(run, "succeeded");

        resumed.Select(runEvent => runEvent.Type).Should().ContainInOrder(RunEventTypes.RunResumed, RunEventTypes.NodeCompleted, RunEventTypes.NodeStarted, RunEventTypes.NodeCompleted, RunEventTypes.RunCompleted);
        resumed.Where(runEvent => runEvent.Type == RunEventTypes.NodeStarted).Select(runEvent => runEvent.NodeId).Should().Equal("reply");
        harness.Log.Inputs["reply"].GetProperty("outputs").GetProperty("content").GetString().Should().Be("Hello Ann");
        again.Should().BeEmpty("a reply to an answered request changes nothing");
        (await harness.ColumnAsync(run, "suspended_at")).Should().BeNull();
    }

    [Fact]
    public async Task A_reply_of_the_wrong_shape__is_refused__and_the_run_waits_for_a_right_one()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var events = await StartAsync(harness, harness.Agent(workspace, "ask-3", AskNodes, AskEdges));
        var run = events[0].Run;
        var requestId = events.Single(runEvent => runEvent.Type == RunEventTypes.InputRequested).Data.GetProperty("requestId").GetString()!;

        var wrong = () => InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { age = 3 })), Cancellation)));

        (await wrong.Should().ThrowAsync<RunReplyRejectedException>()).Which.Faults.Should().ContainSingle().Which.Should().Contain("name");
        await harness.UntilStatusAsync(run, "suspended");
        await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { name = "Cy" })), Cancellation)));
        await harness.UntilStatusAsync(run, "succeeded");
    }

    [Fact]
    public async Task An_approval__takes_true_or_false__and_its_answer_chooses_the_port()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var request = harness.Agent(workspace, "confirm-1", """{"id":"begin","type":"begin"},{"id":"ok","type":"confirm","config":{"action":"refund"}},{"id":"done","type":"message"},{"id":"stop","type":"message"}""", """{"from":"begin","to":"ok"},{"from":"ok","port":"yes","to":"done"},{"from":"ok","port":"no","to":"stop"}""");
        var events = await StartAsync(harness, request);
        var run = events[0].Run;
        var asked = events.Single(runEvent => runEvent.Type == RunEventTypes.ApprovalRequested);
        var requestId = asked.Data.GetProperty("requestId").GetString()!;

        var vague = () => InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { approved = "yes" })), Cancellation)));
        var reason = () => InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { approved = true, reason = 5 })), Cancellation)));
        await vague.Should().ThrowAsync<RunReplyRejectedException>();
        await reason.Should().ThrowAsync<RunReplyRejectedException>();
        await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { approved = true, reason = "fine" })), Cancellation)));
        await harness.UntilStatusAsync(run, "succeeded");

        asked.NodeId.Should().Be("ok");
        harness.Log.Calls.Should().Contain("done").And.NotContain("stop");
    }

    [Fact]
    public async Task A_cancel_while_suspended__ends_the_run_cancelled__and_a_later_reply_is_ignored()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var events = await StartAsync(harness, harness.Agent(workspace, "ask-4", AskNodes, AskEdges));
        var run = events[0].Run;
        var requestId = events.Single(runEvent => runEvent.Type == RunEventTypes.InputRequested).Data.GetProperty("requestId").GetString()!;

        await InAsync(workspace, async () => { await harness.Runs.CancelAsync(run, Cancellation); return 0; });
        await harness.UntilStatusAsync(run, "cancelled");
        var late = await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { name = "Di" })), Cancellation)));

        late.Should().BeEmpty();
        harness.Log.Calls.Should().NotContain("reply");
    }

    [Fact]
    public async Task A_run_suspended_past_its_limit__expires()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunOptions { SuspensionLimit = TimeSpan.FromHours(1) }));
        var workspace = WorkspaceId.New();
        var events = await StartAsync(harness, harness.Agent(workspace, "ask-5", AskNodes, AskEdges));
        var run = events[0].Run;
        var job = harness.Replica.Provider.GetRequiredService<SuspensionExpiryJob>();
        await harness.UntilStatusAsync(run, "suspended");

        (await job.ExpireAsync(Cancellation)).Should().Be(0, "the run has not waited an hour yet");
        harness.Clock.Advance(TimeSpan.FromHours(2));
        (await job.ExpireAsync(Cancellation)).Should().Be(1);
        await harness.UntilStatusAsync(run, "expired");
        var all = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));

        all[^1].Type.Should().Be(RunEventTypes.RunExpired);
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM pending_requests WHERE run_id = @run", ("run", run.Value))).Should().Be(0);
        (await job.ExpireAsync(Cancellation)).Should().Be(0);
    }
}

[Trait("Category", "Integration")]
public sealed class ResumeAcrossRestartTests
{
    [Fact]
    public async Task A_run_suspended_before_a_restart__resumes_on_the_new_host_with_its_state()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var request = harness.Agent(
            workspace,
            "restart-1",
            """{"id":"begin","type":"begin"},{"id":"first","type":"message","config":{"outputs":{"content":"before the restart"}}},{"id":"ask","type":"ask","config":{"prompt":"Go on?"}},{"id":"after","type":"message","config":{"outputs":{"content":"{{first.content}} / {{ask.answer.word}}"}}}""",
            """{"from":"begin","to":"first"},{"from":"first","to":"ask"},{"from":"ask","to":"after"}""");
        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(request, Cancellation)));
        var run = events[0].Run;
        var requestId = events.Single(runEvent => runEvent.Type == RunEventTypes.InputRequested).Data.GetProperty("requestId").GetString()!;

        await harness.StopAsync(harness.Replica);
        await harness.AddReplicaAsync("after-restart");
        var resumed = await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(requestId, JsonSerializer.SerializeToElement(new { word = "yes" })), Cancellation)));
        await harness.UntilStatusAsync(run, "succeeded");

        harness.Log.Inputs["after"].GetProperty("outputs").GetProperty("content").GetString().Should().Be("before the restart / yes");
        harness.Log.Calls.Count(call => call == "first").Should().Be(1, "the nodes before the suspension are not run again");
        resumed[^1].Type.Should().Be(RunEventTypes.RunCompleted);
    }
}

[Trait("Category", "Integration")]
public sealed class RecoveryIdempotencyTests
{
    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(30);

    private static async Task<(AgentHarness Harness, RunsReplica Dying, RunId Run, WorkspaceId Workspace)> KilledMidEffectAsync(string type, string tag)
    {
        var harness = await AgentHarness.CreateAsync(options: new ReplicaOptions { LeaseDuration = _lease });
        var dying = harness.Replica;
        var workspace = WorkspaceId.New();
        var request = harness.Agent(
            workspace,
            "recover-" + tag,
            $$$"""{"id":"begin","type":"begin"},{"id":"first","type":"message"},{"id":"act","type":"{{{type}}}","config":{"tag":"{{{tag}}}","gate":true}},{"id":"last","type":"message"}""",
            """{"from":"begin","to":"first"},{"from":"first","to":"act"},{"from":"act","to":"last"}""");
        var run = await InAsync(workspace, () => dying.Runs.StartDetachedAsync(request, Cancellation));
        await EffectNodeFactory.EnteredAsync(tag);

        // The second replica starts only once the first holds the run, so that it is the first that dies holding it.
        await harness.AddReplicaAsync("surviving");
        await dying.KillAsync();

        // The surviving replica takes the run over once its lease has run out on the clock; the effect's gate stays shut
        // until then, so that the dying replica cannot finish the effect between its kill and its stop.
        var surviving = harness.Replica;
        harness.Clock.Advance(_lease + TimeSpan.FromSeconds(1));
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                // The clock is not moved again: the survivor's own lease must not run out while it holds the run.
                await surviving.Host.SweepAsync(Cancellation);
                return (string?)await harness.ColumnAsync(run, "lease_owner") == "surviving";
            },
            "the surviving replica takes the run over",
            cancellationToken: Cancellation);
        EffectNodeFactory.Release(tag);
        return (harness, dying, run, workspace);
    }

    [Fact]
    public async Task A_run_killed_mid_effect__repeats_no_finished_node__and_a_repeatable_effect_keeps_its_idempotency_key()
    {
        var tag = "repeatable-" + IdFactory.System.NewGuid().ToString("N");
        var (harness, _, run, _) = await KilledMidEffectAsync("effect", tag);
        await using (harness)
        {
            await harness.UntilStatusAsync(run, "succeeded");

            EffectNodeFactory.Keys[tag].Should().HaveCount(2).And.OnlyContain(key => key == $"{run}/act/3/0", "the repeat is given the same key, (run, node, step, call)");
            EffectNodeFactory.Effects[tag].Should().Be(1);
            harness.Log.Calls.Count(call => call == "first").Should().Be(1, "the node finished before the last checkpoint is not run again");
            harness.Log.Calls.Count(call => call == "last").Should().Be(1);
        }
    }

    [Fact]
    public async Task A_non_repeatable_effect_begun_before_a_crash__asks_for_confirmation_instead_of_repeating()
    {
        var tag = "once-" + IdFactory.System.NewGuid().ToString("N");
        var (harness, _, run, workspace) = await KilledMidEffectAsync("send", tag);
        await using (harness)
        {
            await harness.UntilStatusAsync(run, "suspended");
            var events = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));
            var asked = events.Single(runEvent => runEvent.Type == RunEventTypes.ApprovalRequested);

            EffectNodeFactory.Effects.GetValueOrDefault(tag).Should().Be(0, "the effect is not repeated without a person's say");
            asked.NodeId.Should().Be("act");
            asked.Data.GetProperty("data").GetProperty("data").GetProperty("reason").GetString().Should().Be("repeat");
            await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply(asked.Data.GetProperty("requestId").GetString()!, JsonSerializer.SerializeToElement(new { approved = true })), Cancellation)));
            await harness.UntilStatusAsync(run, "succeeded");
            EffectNodeFactory.Effects[tag].Should().Be(1);
            (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM run_effects WHERE run_id = @run AND completed_at IS NOT NULL", ("run", run.Value))).Should().Be(1);
        }
    }

    [Fact]
    public async Task A_non_repeatable_effect_runs_once_without_asking__when_nothing_was_begun_before()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var tag = "first-time-" + IdFactory.System.NewGuid().ToString("N");
        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "once-ok", $$$"""{"id":"begin","type":"begin"},{"id":"act","type":"send","config":{"tag":"{{{tag}}}"}}""", """{"from":"begin","to":"act"}"""), Cancellation)));

        events[^1].Type.Should().Be(RunEventTypes.RunCompleted);
        events.Should().NotContain(runEvent => runEvent.Type == RunEventTypes.ApprovalRequested);
        EffectNodeFactory.Effects[tag].Should().Be(1);
    }
}

[Trait("Category", "Component")]
public sealed class ChildRunCoordinatorTests
{
    private static (IChildRunCoordinator Coordinator, WorkflowRef Child) Setup(AgentHarness harness) =>
        (harness.Replica.Provider.GetRequiredService<IChildRunCoordinator>(),
         harness.Definitions.Add("child", Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"work","type":"child-work"}""", """{"from":"begin","to":"work"}""")));

    private static List<ChildRun> Children(WorkflowRef child, string tag, int count, Func<int, object>? extra = null) =>
        [.. Enumerable.Range(0, count).Select(value => new ChildRun(child, JsonSerializer.SerializeToElement(extra?.Invoke(value) ?? new { tag, value, wait = 150 })))];

    [Fact]
    public async Task Children__run_with_bounded_concurrency__and_their_results_come_back_in_input_order()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var (coordinator, child) = Setup(harness);
        var parent = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var tag = "bounded-" + IdFactory.System.NewGuid().ToString("N");

        var results = await coordinator.RunAsync(parent, "each", Children(child, tag, 6), new ChildRunOptions(MaximumConcurrency: 2), Cancellation);

        results.Select(result => result.Index).Should().Equal(0, 1, 2, 3, 4, 5);
        results.Should().OnlyContain(result => result.Succeeded);
        results.Select(result => result.Run).Should().Equal(Enumerable.Range(0, 6).Select(index => ChildRunCoordinator.ChildRunId(parent.Run, "each", index)));
        results.Select(result => ChildWorkNodeFactory.Done[tag][result.Run]).Should().Equal(0, 1, 2, 3, 4, 5);
        ChildWorkNodeFactory.MostAtOnce(tag).Should().BeInRange(1, 2);
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs WHERE parent_run_id = @parent AND depth = 1", ("parent", parent.Run.Value))).Should().Be(6);
    }

    [Fact]
    public async Task A_parent_asking_again__re_attaches_to_its_finished_children_instead_of_repeating_them()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var (coordinator, child) = Setup(harness);
        var parent = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var tag = "again-" + IdFactory.System.NewGuid().ToString("N");
        var first = await coordinator.RunAsync(parent, "each", Children(child, tag, 3), new ChildRunOptions(MaximumConcurrency: 3), Cancellation);
        var runsBefore = await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs WHERE parent_run_id = @parent", ("parent", parent.Run.Value));
        ChildWorkNodeFactory.Done[tag].Clear();

        await harness.StopAsync(harness.Replica);
        await harness.AddReplicaAsync("restarted");
        var again = await harness.Replica.Provider.GetRequiredService<IChildRunCoordinator>().RunAsync(parent, "each", Children(child, tag, 3), new ChildRunOptions(MaximumConcurrency: 3), Cancellation);

        again.Select(result => (result.Index, result.Run, result.Status)).Should().Equal(first.Select(result => (result.Index, result.Run, result.Status)));
        ChildWorkNodeFactory.Done[tag].Should().BeEmpty("no child runs a second time");
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs WHERE parent_run_id = @parent", ("parent", parent.Run.Value))).Should().Be(runsBefore);
    }

    [Fact]
    public async Task A_failed_child__fails_the_parent__or_is_collected__as_the_policy_says()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var (coordinator, child) = Setup(harness);
        var tag = "failing-" + IdFactory.System.NewGuid().ToString("N");
        object Input(int value) => new { tag, value, fail = value == 1 };

        var collected = await coordinator.RunAsync(new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty), "each", Children(child, tag, 3, Input), new ChildRunOptions(MaximumConcurrency: 1, OnFailure: ChildFailurePolicy.CollectError), Cancellation);
        var failing = () => coordinator.RunAsync(new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty), "each", Children(child, tag, 3, Input), new ChildRunOptions(MaximumConcurrency: 1), Cancellation);

        collected.Select(result => result.Status).Should().Equal(RunStatus.Succeeded, RunStatus.Failed, RunStatus.Succeeded);
        collected[1].Error!.Value.GetProperty("detail").GetString().Should().Contain("told to fail");
        (await failing.Should().ThrowAsync<ChildRunFailedException>()).Which.Child!.Index.Should().Be(1);
    }

    [Fact]
    public async Task Cancelling_the_parent__cancels_the_children_still_going()
    {
        await using var harness = await AgentHarness.CreateAsync();
        var (coordinator, child) = Setup(harness);
        var parent = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var tag = "held-" + IdFactory.System.NewGuid().ToString("N");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        var running = coordinator.RunAsync(parent, "each", Children(child, tag, 2, value => new { tag, value, hold = true }), new ChildRunOptions(MaximumConcurrency: 2), cancel.Token);
        await Eventually.BecomesTrueAsync(() => ChildWorkNodeFactory.MostAtOnce(tag) == 2, "both children are running", cancellationToken: Cancellation);
        await cancel.CancelAsync();

        await running.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        await Eventually.BecomesTrueAsync(async () => await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs WHERE parent_run_id = @parent AND status = 'cancelled'", ("parent", parent.Run.Value)) == 2, "both children are cancelled", cancellationToken: Cancellation);
    }

    [Fact]
    public async Task Children_deeper_than_the_limit__are_refused()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunLimits { MaximumDepth = 2 }));
        var (coordinator, child) = Setup(harness);

        var deep = () => coordinator.RunAsync(new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty) { Depth = 2 }, "each", Children(child, "deep", 1), new ChildRunOptions(), Cancellation);

        (await deep.Should().ThrowAsync<RunLimitExceededException>()).Which.Code.Should().Be(RunLimits.DepthLimitCode);
        ChildRunCoordinator.ChildRunId(RunId.New(), "a", 0).Should().NotBe(ChildRunCoordinator.ChildRunId(RunId.New(), "a", 0));
        var parent = RunId.New();
        ChildRunCoordinator.ChildRunId(parent, "a", 1).Should().Be(ChildRunCoordinator.ChildRunId(parent, "a", 1)).And.NotBe(ChildRunCoordinator.ChildRunId(parent, "a", 2));
    }
}

[Trait("Category", "Component")]
public sealed class RunAdmissionTests
{
    [Fact]
    public async Task A_workspace_at_its_limit_of_concurrent_runs__is_refused_a_new_one__but_its_child_runs_are_not()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunOptions { MaximumConcurrentRunsPerWorkspace = 1 }));
        var workspace = WorkspaceId.New();
        var tag = "admission-" + IdFactory.System.NewGuid().ToString("N");
        var held = harness.Agent(workspace, "held", $$$"""{"id":"begin","type":"begin"},{"id":"act","type":"effect","config":{"tag":"{{{tag}}}","gate":true}}""", """{"from":"begin","to":"act"}""");
        var run = await InAsync(workspace, () => harness.Runs.StartDetachedAsync(held, Cancellation));
        await EffectNodeFactory.EnteredAsync(tag);

        var second = () => InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Agent(workspace, "other", """{"id":"begin","type":"begin"}""", string.Empty), Cancellation));
        var child = await InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Agent(workspace, "child-of", """{"id":"begin","type":"begin"}""", string.Empty) with { ParentRun = run }, Cancellation));
        var elsewhere = await InAsync(WorkspaceId.New(), async () => 0);

        (await second.Should().ThrowAsync<RunAdmissionException>()).Which.Code.Should().Be(RunAdmissionException.ConcurrencyLimitCode);
        child.Should().NotBe(run);
        EffectNodeFactory.Release(tag);
        await harness.UntilStatusAsync(run, "succeeded");
        await InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Agent(workspace, "later", """{"id":"begin","type":"begin"}""", string.Empty), Cancellation));
        elsewhere.Should().Be(0);
    }

    [Fact]
    public async Task A_quota__refuses_a_run_with_its_reason()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton<IRunQuota>(new RefusingQuota()));
        var workspace = WorkspaceId.New();

        var start = () => InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Agent(workspace, "quota", """{"id":"begin","type":"begin"}""", string.Empty), Cancellation));

        var refused = (await start.Should().ThrowAsync<RunAdmissionException>()).Which;
        refused.Code.Should().Be(RunAdmissionException.QuotaExceededCode);
        refused.Message.Should().Be("The workspace has used its runs for the month.");
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs")).Should().Be(0);
    }

    private sealed class RefusingQuota : IRunQuota
    {
        public ValueTask<string?> RefusalAsync(RunRequest request, CancellationToken cancellationToken) => new("The workspace has used its runs for the month.");
    }
}

[Trait("Category", "Component")]
public sealed class RunLimitCompletionTests
{
    [Fact]
    public async Task The_step_limit__fails_the_run_with_its_code()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunLimits(MaximumSteps: 2)));
        var workspace = WorkspaceId.New();

        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "steps", """{"id":"begin","type":"begin"},{"id":"a","type":"message"},{"id":"b","type":"message"}""", """{"from":"begin","to":"a"},{"from":"a","to":"b"}"""), Cancellation)));
        await harness.UntilStatusAsync(events[0].Run, "failed");

        events.Single(runEvent => runEvent.Type == RunEventTypes.NodeFailed).Data.GetProperty("code").GetString().Should().Be(RunLimits.StepLimitCode);
        harness.Log.Calls.Should().NotContain("b");
        JsonDocument.Parse((string)(await harness.ColumnAsync(events[0].Run, "error"))!).RootElement.GetProperty("code").GetString().Should().Be(RunLimits.StepLimitCode);
    }

    [Fact]
    public async Task The_token_limit__fails_the_run_with_its_code__and_usage_below_it_is_recorded_on_the_run()
    {
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunLimits { MaximumTokens = 1_000 }));
        var workspace = WorkspaceId.New();
        const string Nodes = """{"id":"begin","type":"begin"},{"id":"one","type":"usage","config":{"input":400,"output":200}},{"id":"two","type":"usage","config":{"input":300,"output":200}},{"id":"three","type":"message"}""";
        const string Edges = """{"from":"begin","to":"one"},{"from":"one","to":"two"},{"from":"two","to":"three"}""";
        const string Light = """{"id":"begin","type":"begin"},{"id":"one","type":"usage","config":{"input":100,"output":50}}""";

        var over = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "tokens", Nodes, Edges), Cancellation)));
        var under = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "light", Light, """{"from":"begin","to":"one"}"""), Cancellation)));
        await harness.UntilStatusAsync(over[0].Run, "failed");
        await harness.UntilStatusAsync(under[0].Run, "succeeded");

        over.Single(runEvent => runEvent.Type == RunEventTypes.NodeFailed).Should().Match<RunEvent>(failed => failed.NodeId == "two" && failed.Data.GetProperty("code").GetString() == RunLimits.TokenLimitCode);
        harness.Log.Calls.Should().NotContain("three");
        under.Single(runEvent => runEvent.Type == RunEventTypes.NodeCompleted && runEvent.NodeId == "one").Data.GetProperty("usage").GetProperty("inputTokens").GetInt64().Should().Be(100);
        var usage = JsonDocument.Parse((string)(await harness.ColumnAsync(under[0].Run, "usage"))!).RootElement;
        usage.GetProperty("totalTokens").GetInt64().Should().Be(150);
    }

    [Fact]
    public async Task Model_nodes_that_end_in_the_same_superstep__each_count_their_tokens__and_the_next_node_sees_the_sum()
    {
        // D-R1-60: two executors may not both update one state key in a superstep, so the run-wide usage key failed the run.
        await using var harness = await AgentHarness.CreateAsync(services => services.AddSingleton(new RunLimits { MaximumTokens = 1_000 }));
        var workspace = WorkspaceId.New();
        const string Nodes = """{"id":"begin","type":"begin"},{"id":"one","type":"usage","config":{"input":400,"output":200}},{"id":"two","type":"usage","config":{"input":300,"output":200}},{"id":"three","type":"usage","config":{"input":5,"output":5}},{"id":"four","type":"message"}""";
        const string Edges = """{"from":"begin","to":"one"},{"from":"begin","to":"two"},{"from":"one","to":"three"},{"from":"three","to":"four"}""";
        const string Within = """{"id":"begin","type":"begin"},{"id":"one","type":"usage","config":{"input":100,"output":50}},{"id":"two","type":"usage","config":{"input":100,"output":50}}""";

        var over = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "parallel tokens", Nodes, Edges), Cancellation)));
        var under = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Agent(workspace, "parallel light", Within, """{"from":"begin","to":"one"},{"from":"begin","to":"two"}"""), Cancellation)));
        await harness.UntilStatusAsync(over[0].Run, "failed");
        await harness.UntilStatusAsync(under[0].Run, "succeeded");

        over.Single(runEvent => runEvent.Type == RunEventTypes.NodeFailed).Should().Match<RunEvent>(failed => failed.NodeId == "three" && failed.Data.GetProperty("code").GetString() == RunLimits.TokenLimitCode);
        harness.Log.Calls.Should().NotContain("four");
        JsonDocument.Parse((string)(await harness.ColumnAsync(under[0].Run, "usage"))!).RootElement.GetProperty("totalTokens").GetInt64().Should().Be(300);
    }
}

[Trait("Category", "Unit")]
public sealed class RunEventProjectorAgentTests
{
    private static readonly RunId _run = RunId.New();

    private static HostEvent Hosted(WorkflowEvent workflowEvent, long sequence = 7)
    {
        var data = HostEventMapping.Map(workflowEvent);
        return new HostEvent(_run, sequence, DateTimeOffset.UnixEpoch, data.Kind, data.ExecutorId, data.Payload);
    }

    [Fact]
    public void An_agent_update__becomes_one_event_per_content__with_the_host_s_sequence()
    {
        var update = new AgentResponseUpdate(ChatRole.Assistant, [new TextContent("Hel"), new TextReasoningContent("think"), new FunctionCallContent("c1", "lookup", new Dictionary<string, object?> { ["q"] = "x" }), new FunctionResultContent("c1", "found"), new TextContent(string.Empty)]);

        var events = RunEventProjector.Project(Hosted(new AgentResponseUpdateEvent("agent:answer", update))).ToList();

        events.Select(runEvent => runEvent.Type).Should().Equal(RunEventTypes.ContentDelta, RunEventTypes.ReasoningDelta, RunEventTypes.ToolStarted, RunEventTypes.ToolCompleted);
        events.Should().OnlyContain(runEvent => runEvent.Sequence == 7 && runEvent.NodeId == "answer");
        events[0].Data.GetProperty("text").GetString().Should().Be("Hel");
        events[1].Data.GetProperty("text").GetString().Should().Be("think");
        events[2].Data.GetProperty("name").GetString().Should().Be("lookup");
        events[2].Data.GetProperty("arguments").GetProperty("q").GetString().Should().Be("x");
        events[3].Data.GetProperty("callId").GetString().Should().Be("c1");
        events[3].Data.GetProperty("result").GetString().Should().Be("found");
    }

    [Fact]
    public void Node_events__carry_usage__whether_a_failure_was_handled__and_attachments()
    {
        var completed = RunEventProjector.Project(Hosted(new NodeCompletedEvent("answer", "default", TimeSpan.FromMilliseconds(12), new NodeUsage(10, 5)))).Single();
        var plain = RunEventProjector.Project(Hosted(new NodeCompletedEvent("answer", "default", TimeSpan.FromMilliseconds(12)))).Single();
        var handled = RunEventProjector.Project(Hosted(new NodeFailedEvent("call", "node.failed", "down", TimeSpan.Zero, Handled: true))).Single();
        var attachment = RunEventProjector.Project(Hosted(new NodeAttachmentEvent("doc", "report.pdf", "application/pdf", "ws/x/run/y/report.pdf", 1234))).Single();

        completed.Data.GetProperty("usage").GetProperty("outputTokens").GetInt64().Should().Be(5);
        completed.Data.GetProperty("durationMs").GetInt64().Should().Be(12);
        plain.Data.TryGetProperty("usage", out _).Should().BeFalse();
        handled.Data.GetProperty("handled").GetBoolean().Should().BeTrue();
        attachment.Type.Should().Be(RunEventTypes.Attachment);
        attachment.Data.GetProperty("name").GetString().Should().Be("report.pdf");
        attachment.Data.GetProperty("sizeBytes").GetInt64().Should().Be(1234);
    }

    [Theory]
    [InlineData("input:ask", RunEventTypes.InputRequested, "ask")]
    [InlineData("approval:send", RunEventTypes.ApprovalRequested, "send")]
    [InlineData("loose", RunEventTypes.InputRequested, null)]
    public void A_request__is_an_input_or_an_approval_by_its_port(string portId, string type, string? nodeId)
    {
        var hostEvent = new HostEvent(_run, 3, DateTimeOffset.UnixEpoch, HostEventKinds.Request, null, JsonSerializer.SerializeToElement(new { requestId = "r1", portId, data = new { prompt = "?" } }));

        var projected = RunEventProjector.Project(hostEvent).Single();

        projected.Type.Should().Be(type);
        projected.NodeId.Should().Be(nodeId);
        projected.Data.GetProperty("data").GetProperty("prompt").GetString().Should().Be("?");
    }

    [Theory]
    [InlineData(HostEventKinds.SuperstepStarted)]
    [InlineData(HostEventKinds.SuperstepCompleted)]
    [InlineData(HostEventKinds.ExecutorInvoked)]
    [InlineData(HostEventKinds.ExecutorCompleted)]
    [InlineData(HostEventKinds.ExecutorFailed)]
    [InlineData(HostEventKinds.RunOutput)]
    [InlineData("future.kind")]
    public void Internal_framework_events__are_not_exposed(string kind)
    {
        RunEventProjector.Project(new HostEvent(_run, 1, DateTimeOffset.UnixEpoch, kind, "x:y", HostEventMapping.Empty)).Should().BeEmpty();
    }

    [Fact]
    public void A_stored_event_of_an_older_or_newer_form__is_read_for_what_it_has()
    {
        var older = new HostEvent(_run, 1, DateTimeOffset.UnixEpoch, HostEventKinds.Custom, "message:m", JsonSerializer.SerializeToElement(new { type = typeof(NodeFailedEvent).FullName, data = new { NodeId = "m", Code = "node.failed", Message = "x" } }));
        var newer = new HostEvent(_run, 2, DateTimeOffset.UnixEpoch, HostEventKinds.Custom, "message:m", JsonSerializer.SerializeToElement(new { type = typeof(NodeStartedEvent).FullName, data = new { NodeId = "m", Step = 4, Shard = 9 } }));
        var empty = new HostEvent(_run, 3, DateTimeOffset.UnixEpoch, HostEventKinds.AgentUpdate, "agent:a", JsonSerializer.SerializeToElement(new { Role = "assistant" }));
        var unknown = new HostEvent(_run, 4, DateTimeOffset.UnixEpoch, HostEventKinds.Custom, "x:y", JsonSerializer.SerializeToElement(new { type = "Some.Other.Event", data = new { } }));
        var noData = new HostEvent(_run, 5, DateTimeOffset.UnixEpoch, HostEventKinds.Custom, "x:y", JsonSerializer.SerializeToElement(new { type = typeof(NodeStartedEvent).FullName }));

        RunEventProjector.Project(older).Single().Data.GetProperty("handled").GetBoolean().Should().BeFalse();
        RunEventProjector.Project(newer).Single().Data.GetProperty("step").GetInt32().Should().Be(4);
        RunEventProjector.Project(empty).Should().BeEmpty();
        RunEventProjector.Project(unknown).Should().BeEmpty();
        RunEventProjector.Project(noData).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class CheckpointEnvelopeTests
{
    [Fact]
    public void The_current_envelope__round_trips__and_its_payload_is_checked()
    {
        var payload = """{"a":1}"""u8.ToArray();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var json = CheckpointEnvelopeMigrator.Write(new CheckpointEnvelope("json", "1.28.0", "abc", Compressed: true) { PayloadSha256 = hash });

        var envelope = CheckpointEnvelopeMigrator.Read(json, "c1");

        envelope.Version.Should().Be(CheckpointEnvelopeMigrator.CurrentVersion);
        envelope.PayloadSha256.Should().Be(hash);
        envelope.Compressed.Should().BeTrue();
        CheckpointEnvelopeMigrator.Open(envelope, payload, "c1").Should().Equal(payload);
        var corrupt = () => CheckpointEnvelopeMigrator.Open(envelope, """{"a":2}"""u8.ToArray(), "c1");
        corrupt.Should().Throw<CheckpointFormatException>().Which.Code.Should().Be(CheckpointFormatException.CorruptCode);
    }

    [Fact]
    public void An_older_envelope__is_read_in_the_current_form()
    {
        var older = """{"format":"json","frameworkVersion":"1.16.0","definitionHash":"abc","compressed":false}""";

        var envelope = CheckpointEnvelopeMigrator.Read(older, "c1");

        envelope.Version.Should().Be(CheckpointEnvelopeMigrator.CurrentVersion);
        envelope.PayloadSha256.Should().BeNull("a version 1 envelope has no hash to check");
        envelope.FrameworkVersion.Should().Be("1.16.0");
        CheckpointEnvelopeMigrator.Open(envelope, [1, 2, 3], "c1").Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData("""{"format":"protobuf","frameworkVersion":"x","compressed":false}""", "protobuf")]
    [InlineData("""{"format":"json","frameworkVersion":"x","compressed":false,"version":3}""", "version 3")]
    [InlineData("""{"format":"json","frameworkVersion":"x","compressed":false,"version":0}""", "version 0")]
    [InlineData("not json", "not valid")]
    [InlineData("null", "no envelope")]
    public void An_unsupported_envelope__is_refused_with_its_code(string json, string message)
    {
        var read = () => CheckpointEnvelopeMigrator.Read(json, "c1");

        read.Should().Throw<CheckpointFormatException>().WithMessage($"*{message}*").Which.Code.Should().Be(CheckpointFormatException.UnsupportedCode);
    }
}

[Trait("Category", "Perf")]
public sealed class SuspendedRunScaleTests
{
    [Fact]
    public async Task A_hundred_thousand_suspended_runs__take_storage_only__no_execution_timer_or_memory_in_the_hosts()
    {
        await using var harness = await AgentHarness.CreateAsync();
        const int Count = 100_000;
        await RunsServer.ScalarAsync(
            harness.Database,
            """
            INSERT INTO runs (id, workspace_id, kind, definition_ref, definition_hash, status, inputs, step_count, cancel_requested, created_at, host_state, depth, suspended_at)
            SELECT gen_random_uuid(), gen_random_uuid(), 'agent', 'scale', 'hash', 'suspended', '{}'::jsonb, 1, false, now(), 'suspended', 0, now()
            FROM generate_series(1, @count)
            """,
            ("count", Count));
        await RunsServer.ScalarAsync(harness.Database, "INSERT INTO pending_requests (run_id, request_id, workspace_id, port_id, kind, payload, created_at) SELECT id, 'r1', workspace_id, 'input:ask', 'input', '{}'::jsonb, now() FROM runs");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var watch = Stopwatch.StartNew();

        await harness.Replica.Host.SweepAsync(Cancellation);
        await harness.AddReplicaAsync("second");
        await harness.Replica.Host.SweepAsync(Cancellation);
        await harness.Replica.Host.IdleAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var after = GC.GetTotalMemory(forceFullCollection: true);

        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM runs WHERE host_state = 'suspended' AND lease_owner IS NULL")).Should().Be(Count, "no replica takes a suspended run");
        (after - before).Should().BeLessThan(16 * 1024 * 1024, "a suspended run costs a host no memory");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "a look for work does not walk the suspended runs");
    }
}
