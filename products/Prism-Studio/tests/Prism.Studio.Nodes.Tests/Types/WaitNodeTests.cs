using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests.Types;

/// <summary>T7.3: the nodes that wait for something outside their run (delay, wait-event, subflow) ask on their port <c>wait:&lt;node&gt;</c> and
/// take up their work with the runtime's answer; on a bare workflow the test answers as the runtime would.</summary>
public sealed class WaitNodeTests
{
    private static readonly RunActivationContext Run = new(new RunId("run_parent"), Acme, EnvironmentVariables.Empty) { InstanceId = "inst-1" };

    private static NodeFactories WithWaits => new([.. FinalFactories, new DelayNodeFactory(), new WaitEventNodeFactory(), new SubflowNodeFactory()], NodesHarness.Containers, Catalogue);

    private static string Straight(string id, string type, object config) => Flow([Begin(), Node(id, type, config), Node("say", "message", new { text = "after" })],
        [Edge("begin", id), Edge(id, "say")]);

    [Fact]
    public async Task A_delay_schedules_its_timer_asks_on_its_wait_port_and_continues_when_it_fires()
    {
        var timers = new RecordingTimers();
        JsonElement? asked = null;

        var result = await RunAsync(Straight("pause", "delay", new { duration = "00:00:02" }), reply: question =>
        {
            asked = question;
            return JsonSerializer.SerializeToElement(new { firedAt = "2026-12-27T10:00:02.0000000+00:00" });
        }, services: new Services(timers), factories: WithWaits, run: Run);

        timers.Scheduled.Should().ContainSingle().Which.Should().Match<(string Node, int Step, DateTimeOffset Due)>(t => t.Node == "pause" && t.Step == 2);
        asked!.Value.GetProperty("kind").GetString().Should().Be(NodeRequestKinds.Wait);
        NodeWaits.KindOf(asked.Value).Should().Be(NodeWaits.Timer);
        NodeWaits.NodeOf(asked.Value).Should().Be("pause");
        NodeWaits.Time(NodeWaits.Data(asked.Value), "due").Should().NotBeNull();
        result.Completed.Should().Equal("begin:default", "pause:default", "say:default");
        result.Outputs("pause").GetProperty("firedAt").GetString().Should().Be("2026-12-27T10:00:02.0000000+00:00");
    }

    [Fact]
    public async Task A_delay_whose_time_has_passed_does_not_wait()
    {
        var timers = new RecordingTimers();

        var result = await RunAsync(Straight("pause", "delay", new { until = "2001-01-01T00:00:00Z" }), reply: _ => throw new InvalidOperationException("It must not ask."),
            services: new Services(timers), factories: WithWaits, run: Run);

        result.Completed.Should().Equal("begin:default", "pause:default", "say:default");
        timers.Scheduled.Should().BeEmpty();
    }

    [Fact]
    public async Task A_delay_until_a_value_that_is_not_a_time_fails_and_a_run_that_is_no_instance_cannot_wait()
    {
        var notATime = await RunAsync(Straight("pause", "delay", new { until = "soon" }), services: new Services(new RecordingTimers()), factories: WithWaits, run: Run);
        var noInstance = await RunAsync(Straight("pause", "delay", new { duration = "00:01:00" }), services: new Services(new RecordingTimers()), factories: WithWaits);
        var noTimers = await RunAsync(Straight("pause", "delay", new { duration = "00:01:00" }), factories: WithWaits, run: Run);

        notATime.Failures.Should().ContainSingle().Which.Should().StartWith(RunLimits.InputFailedCode);
        noInstance.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
        noTimers.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
    }

    [Fact]
    public async Task A_wait_for_an_event_writes_the_event_or_takes_its_timeout_port()
    {
        var timers = new RecordingTimers();
        var flow = Flow([Begin(), Node("wait", "wait-event", new { topic = "order.paid", correlationKey = "order-7", timeout = "00:05:00" }), Node("paid", "message", new { text = "paid" }),
            Node("late", "message", new { text = "late" })], [Edge("begin", "wait"), Edge("wait", "paid"), Edge("wait", "late", "timeout")]);
        JsonElement? asked = null;

        var received = await RunAsync(flow, reply: question =>
        {
            asked = question;
            return JsonSerializer.SerializeToElement(new { @event = new { amount = 12 } });
        }, services: new Services(timers), factories: WithWaits, run: Run);
        var timedOut = await RunAsync(flow, reply: _ => JsonSerializer.SerializeToElement(new { timeout = true }), services: new Services(timers), factories: WithWaits, run: Run);

        var data = NodeWaits.Data(asked!.Value);
        (NodeWaits.KindOf(asked.Value), NodeWaits.Text(data, "topic"), NodeWaits.Text(data, "correlationKey")).Should().Be((NodeWaits.Event, "order.paid", "order-7"));
        NodeWaits.Time(data, "expires").Should().NotBeNull("the timeout is a timer the runtime answers with timeout");
        timers.Scheduled.Should().HaveCount(2);
        received.Completed.Should().Equal("begin:default", "wait:default", "paid:default");
        received.Outputs("wait").GetProperty("event").GetProperty("amount").GetInt32().Should().Be(12);
        timedOut.Completed.Should().Equal("begin:default", "wait:timeout", "late:default");
    }

    [Fact]
    public async Task A_wait_for_an_event_keeps_its_rule_with_what_it_reads_of_the_run_resolved_and_what_it_reads_of_the_event_left_for_the_event()
    {
        var rule = new { all = new object[] { new { left = "{{event.order}}", @operator = "equals", right = "{{sys.query}}" }, new { left = "{{event.amount}}", @operator = "gt", right = 10 } } };
        JsonElement? asked = null;

        await RunAsync(Straight("wait", "wait-event", new { topic = "order.paid", match = rule }), reply: question =>
        {
            asked = question;
            return JsonSerializer.SerializeToElement(new { @event = new { } });
        }, services: new Services(new RecordingTimers()), factories: WithWaits, run: Run, input: new AgentRunInput { Query = "A-7" });

        var match = NodeWaits.Data(asked!.Value).GetProperty("match");
        match.GetProperty("rule").GetProperty("all").GetArrayLength().Should().Be(2);
        var values = match.GetProperty("values");
        values.GetProperty("\"{{sys.query}}\"").GetString().Should().Be("A-7", "what the rule reads of the run is resolved when it parks");
        values.TryGetProperty("\"{{event.order}}\"", out _).Should().BeFalse("what it reads of the event waits for the event");
        var kept = values.EnumerateObject().ToDictionary(v => v.Name, v => v.Value.Clone());
        FlowRules.EventHolds(match.GetProperty("rule"), kept, JsonElement.Parse("""{"order":"A-7","amount":12}""")).Should().BeTrue();
        FlowRules.EventHolds(match.GetProperty("rule"), kept, JsonElement.Parse("""{"order":"B-2","amount":12}""")).Should().BeFalse();
        FlowRules.EventHolds(match.GetProperty("rule"), kept, JsonElement.Parse("""{"order":"A-7"}""")).Should().BeFalse("a member the event lacks is nothing");
        FlowRules.EventHolds(JsonElement.Parse("[]"), kept, JsonElement.Parse("{}")).Should().BeTrue("what is not a rule takes every event");
        FlowRules.EventHolds(JsonElement.Parse("""{"all":[{"left":"{{event}}","operator":"is_not_empty"}]}"""), kept, JsonElement.Parse("""{"x":1}""")).Should().BeTrue();
    }

    [Fact]
    public async Task A_wait_for_an_event_without_a_timeout_schedules_nothing()
    {
        var timers = new RecordingTimers();

        var result = await RunAsync(Straight("wait", "wait-event", new { topic = "order.paid" }), reply: _ => JsonSerializer.SerializeToElement(new { }),
            services: new Services(timers), factories: WithWaits, run: Run);

        timers.Scheduled.Should().BeEmpty();
        result.Completed.Should().Contain("wait:default");
        result.Outputs("wait").GetProperty("event").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task A_subflow_starts_its_child_once_with_the_key_of_its_step_one_level_deeper_and_resumes_with_its_result()
    {
        var launcher = new RecordingLauncher();
        var flow = Straight("child", "subflow", new { flow = "support--refund", flowVersion = "2.0.0", inputs = new { order = "{{sys.query}}" } });
        JsonElement? asked = null;

        var result = await RunAsync(flow, new AgentRunInput { Query = "order 7", UserId = "dana" }, question =>
        {
            asked = question;
            return JsonSerializer.SerializeToElement(new { status = "Completed", result = new { node = "say", text = "Refunded.", output = new { text = "Refunded.", amount = 12 } } });
        }, new Services(launcher: launcher), WithWaits, Run);

        var (flowRef, input, key) = launcher.Started.Should().ContainSingle().Subject;
        flowRef.Should().Be(new ArtefactRef(ArtefactKind.Workflow, "support--refund", "2.0.0"));
        key.Should().Be("run_parent/child/2");
        var child = AgentRunInput.From(input);
        (child.Depth, child.Query, child.UserId).Should().Be((1, "order 7", "dana"));
        child.Parent.Should().Be(new FlowParent("run_parent", "inst-1", "child"));
        child.Inputs.GetProperty("order").GetString().Should().Be("order 7");
        NodeWaits.Text(NodeWaits.Data(asked!.Value), "instance").Should().Be("child-instance-1");
        result.Completed.Should().Equal("begin:default", "child:default", "say:default");
        var outputs = result.Outputs("child");
        outputs.GetProperty("text").GetString().Should().Be("Refunded.");
        outputs.GetProperty("output").GetProperty("amount").GetInt32().Should().Be(12);
    }

    [Fact]
    public async Task A_child_that_did_not_complete_follows_the_nodes_on_error()
    {
        var failed = JsonSerializer.SerializeToElement(new { status = "DeadStopped", reason = "The refund was refused." });
        var plain = Straight("child", "subflow", new { flow = "support--refund", flowVersion = "2.0.0" });
        var branching = Flow([Begin(), Node("child", "subflow", new { flow = "support--refund", flowVersion = "2.0.0", onError = new { action = "branch" } }),
            Node("say", "message", new { text = "done" }), Node("sorry", "message", new { text = "sorry" })],
            [Edge("begin", "child"), Edge("child", "say"), Edge("child", "sorry", "error")]);

        var failing = await RunAsync(plain, reply: _ => failed, services: new Services(launcher: new RecordingLauncher()), factories: WithWaits, run: Run);
        var handled = await RunAsync(branching, reply: _ => failed, services: new Services(launcher: new RecordingLauncher()), factories: WithWaits, run: Run);

        failing.Failures.Should().ContainSingle().Which.Should().StartWith(NodeWaits.ChildFailedCode).And.Contain("The refund was refused.");
        handled.Completed.Should().Equal("begin:default", "child:error", "sorry:default");
    }

    [Fact]
    public async Task A_subflow_deeper_than_the_runs_limit_fails_the_run_with_the_depth_limit()
    {
        var launcher = new RecordingLauncher();
        var deep = Run with { Depth = RunLimits.DefaultMaximumDepth };

        var result = await RunAsync(Straight("child", "subflow", new { flow = "support--refund", flowVersion = "2.0.0", onError = new { action = "branch" } }),
            services: new Services(launcher: launcher), factories: WithWaits, run: deep);

        result.Failures.Should().ContainSingle().Which.Should().StartWith(RunLimits.DepthLimitCode, "a limit is not an error the node's policy handles");
        launcher.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task A_subflow_without_a_launcher_or_a_version_fails()
    {
        var noLauncher = await RunAsync(Straight("child", "subflow", new { flow = "support--refund", flowVersion = "2.0.0" }), factories: WithWaits, run: Run);
        var noVersion = await RunAsync(Straight("child", "subflow", new { flow = "support--refund" }), services: new Services(launcher: new RecordingLauncher()), factories: WithWaits, run: Run);

        noLauncher.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
        noVersion.Failures.Should().ContainSingle().Which.Should().StartWith(RunLimits.InputFailedCode);
    }

    [Fact]
    public async Task A_flow_yields_its_result_from_the_node_that_ended_it()
    {
        var result = await RunAsync(Flow([Begin(), Node("say", "message", new { text = "Hello {{sys.query}}" })], [Edge("begin", "say")]), new AgentRunInput { Query = "Dana" });

        var yielded = Results(result).Should().ContainSingle().Subject;
        yielded.GetProperty("node").GetString().Should().Be("say");
        yielded.GetProperty("text").GetString().Should().Be("Hello Dana");
        yielded.GetProperty("output").GetProperty("text").GetString().Should().Be("Hello Dana");
        yielded.GetProperty("sources").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void A_result_of_a_node_without_outputs_is_empty_and_keeps_its_sources()
    {
        var bare = FlowResultExecutor.Of("x", null);
        var sourced = FlowResultExecutor.Of("y", JsonSerializer.SerializeToElement(new { text = 3, sources = new[] { new { id = "s1" } } }));

        bare.GetProperty("text").GetString().Should().BeEmpty();
        bare.GetProperty("output").ValueKind.Should().Be(JsonValueKind.Object);
        sourced.GetProperty("text").GetString().Should().BeEmpty("a text that is not a string is not the result's text");
        sourced.GetProperty("sources").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void A_plans_limits_go_over_the_deployments_where_it_sets_them()
    {
        var deployment = new RunLimits(40) { MaximumTokens = 1000, MaximumCost = 2m, MaximumDepth = 2 };

        FlowLimits.Of(null, deployment).Should().Be(deployment);
        FlowLimits.Of(new LimitSettings { MaxSteps = 9, MaxDepth = 1 }, deployment).Should().Be(deployment with { MaximumSteps = 9, MaximumDepth = 1 });
        FlowLimits.Of(new LimitSettings { MaxTokens = 5, MaxCost = 0.5m }).Should().Be(new RunLimits() with { MaximumTokens = 5, MaximumCost = 0.5m });
        FlowLimits.ChildDepth(null, new RunLimits(), "n").Should().Be(1);
        FluentActions.Invoking(() => FlowLimits.ChildDepth(Run with { Depth = 1 }, new RunLimits() with { MaximumDepth = 1 }, "n"))
            .Should().Throw<RunLimitExceededException>().Which.Code.Should().Be(RunLimits.DepthLimitCode);
    }

    [Fact]
    public void A_childs_key_is_its_parents_run_node_and_step_or_a_digest_of_them()
    {
        NodeWaits.ChildKey(new RunId("run_1"), "sub", 3).Should().Be("run_1/sub/3");
        NodeWaits.ChildKey(new RunId("run_1"), "loop", 3, 4).Should().Be("run_1/loop/3/4");
        var digest = NodeWaits.ChildKey(new RunId(new string('r', 125)), "sub", 3);
        digest.Should().StartWith("child_").And.HaveLength(38);
        NodeWaits.ChildKey(new RunId(new string('r', 125)), "sub", 3).Should().Be(digest);
        NodeWaits.KindOf(JsonSerializer.SerializeToElement(new { kind = "wait" })).Should().BeNull();
        NodeWaits.NodeOf(JsonSerializer.SerializeToElement(1)).Should().BeNull();
        NodeWaits.Time(JsonSerializer.SerializeToElement(new { due = "never" }), "due").Should().BeNull();
    }

    [Fact]
    public async Task Await_response_asks_on_its_input_port_and_asks_again_until_the_answer_fits_its_form()
    {
        var factories = new NodeFactories([.. FinalFactories, new AwaitResponseNodeFactory()], NodesHarness.Containers, Catalogue);
        var flow = Straight("ask", "await-response", new { prompt = "Which order?", schema = new { type = "object", required = new[] { "order" } } });
        var questions = new List<JsonElement>();

        var result = await RunAsync(flow, reply: question =>
        {
            questions.Add(question.Clone());
            return questions.Count == 1 ? JsonSerializer.SerializeToElement(new { colour = "blue" }) : JsonSerializer.SerializeToElement(new { order = "A-7" });
        }, factories: factories);

        questions.Should().HaveCount(2);
        questions[0].GetProperty("kind").GetString().Should().Be(NodeRequestKinds.Input);
        questions[0].GetProperty("data").GetProperty("prompt").GetString().Should().Be("Which order?");
        questions[0].GetProperty("data").TryGetProperty("faults", out _).Should().BeFalse();
        questions[1].GetProperty("data").GetProperty("faults").GetArrayLength().Should().BeGreaterThan(0, "the first answer did not fit the form");
        result.Completed.Should().Equal("begin:default", "ask:default", "say:default");
        result.Outputs("ask").GetProperty("answer").GetProperty("order").GetString().Should().Be("A-7");
        AwaitResponseNodeFactory.Faults(JsonSerializer.SerializeToElement(new { prompt = "x" }), JsonSerializer.SerializeToElement(1)).Should().BeEmpty();
    }

    private sealed class RecordingTimers : INodeTimers
    {
        public List<(string Node, int Step, DateTimeOffset Due)> Scheduled { get; } = [];

        public ValueTask ScheduleAsync(RunActivationContext run, string nodeId, int step, DateTimeOffset due, CancellationToken cancellationToken)
        {
            run.InstanceId.Should().Be("inst-1");
            Scheduled.Add((nodeId, step, due));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingLauncher : ISubflowLauncher
    {
        public List<(ArtefactRef Flow, JsonElement Input, string Key)> Started { get; } = [];

        public ValueTask<string> StartAsync(RunActivationContext parent, ArtefactRef flow, JsonElement input, string key, CancellationToken cancellationToken)
        {
            Started.Add((flow, input.Clone(), key));
            return ValueTask.FromResult("child-instance-" + Started.Count);
        }
    }

    private sealed class Services(INodeTimers? timers = null, ISubflowLauncher? launcher = null) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(INodeTimers) ? timers : serviceType == typeof(ISubflowLauncher) ? launcher : null;
    }
}
