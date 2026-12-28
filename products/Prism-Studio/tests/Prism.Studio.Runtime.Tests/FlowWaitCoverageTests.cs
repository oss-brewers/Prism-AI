using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Prism.Studio.Artefacts;
using Prism.Studio.Effects;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Executors;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.3: an event reaches only the waits of its topic, its workspace and its correlation key; the job keeps running when a pass fails;
/// a subflow's child and an iteration's children start and end as Prism AI Workflow says; the observer asks the linker only for what parks or ends.</summary>
[Trait("Category", "Unit")]
public sealed class FlowWaitCoverageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private readonly IInstanceStore _instances = Substitute.For<IInstanceStore>();
    private readonly IExternalRequestStore _requests = Substitute.For<IExternalRequestStore>();
    private readonly IInstanceControl _control = Substitute.For<IInstanceControl>();
    private readonly List<(string Instance, string Request, JsonElement Answer)> _answers = [];

    public FlowWaitCoverageTests()
    {
        _control.RespondAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement>(), Arg.Any<ClaimsPrincipal?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                var request = c.ArgAt<string>(1);
                lock (_answers)
                {
                    _answers.Add((c.ArgAt<string>(0), request, c.ArgAt<JsonElement>(2).Clone()));
                }

                return Task.FromResult(request.StartsWith("refused", StringComparison.Ordinal)
                    ? new ControlResult(ControlResultKind.AlreadyAnswered)
                    : ControlResult.Accepted(Instance("w1", InstanceStatus.AwaitingInput)));
            });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WorkflowInstance Instance(string id, InstanceStatus status, string tenant = "acme", string? result = null, string? reason = null) => new()
    {
        InstanceId = id,
        TenantId = tenant,
        WorkflowName = "support--flow",
        WorkflowVersion = "1.0.0",
        Status = status,
        ResultJson = result,
        TerminalReason = reason,
        CreatedAt = Now,
        UpdatedAt = Now,
    };

    private static ExternalRequestRecord Request(string instance, string id, string port, object? question, ExternalRequestState state = ExternalRequestState.Pending) => new()
    {
        InstanceId = instance,
        RequestId = id,
        TenantId = Plans.Acme.Value,
        PortId = port,
        RequestJson = question is null ? null : JsonSerializer.Serialize(question),
        State = state,
        CreatedAt = Now,
    };

    private static object Wait(string node, object data) => new { kind = "wait", nodeId = node, data };

    private static object Event(string node, string topic, string? key = null) => Wait(node, key is null ? new { wait = "event", topic } : new { wait = "event", topic, correlationKey = key });

    private ServiceProvider Services(Action<ServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_instances).AddSingleton(_requests).AddSingleton(_control);
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private FlowWaitLinker Linker(IServiceProvider? services = null) => new(services ?? Services(), new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now));

    [Fact]
    public async Task An_event_answers_the_waits_of_its_topic_and_key_in_its_workspace_and_no_other()
    {
        _instances.QueryAsync(Arg.Any<InstanceQuery>(), Arg.Any<CancellationToken>())
            .Returns(new Page<WorkflowInstance>([Instance("w1", InstanceStatus.AwaitingInput), Instance("other", InstanceStatus.AwaitingInput, tenant: "globex")], 2));
        _requests.ListForInstanceAsync("w1", Arg.Any<CancellationToken>()).Returns(
        [
            Request("w1", "any", "wait:any", Event("any", "order.paid")),
            Request("w1", "keyed", "wait:keyed", Event("keyed", "order.paid", "A-7")),
            Request("w1", "wrong-key", "wait:wrong-key", Event("wrong-key", "order.paid", "B-8")),
            Request("w1", "empty-key", "wait:empty-key", Event("empty-key", "order.paid", string.Empty)),
            Request("w1", "wrong-topic", "wait:wrong-topic", Event("wrong-topic", "order.shipped")),
            Request("w1", "timer", "wait:timer", Wait("timer", new { wait = "timer", due = Now.ToString("O") })),
            Request("w1", "answered", "wait:answered", Event("answered", "order.paid"), ExternalRequestState.Answered),
            Request("w1", "approval", "approval:x", Event("x", "order.paid")),
            Request("w1", "empty", "wait:empty", question: null),
            Request("w1", "refused", "wait:refused", Event("refused", "order.paid")),
        ]);
        _requests.ListForInstanceAsync("other", Arg.Any<CancellationToken>()).Returns([Request("other", "foreign", "wait:foreign", Event("foreign", "order.paid"))]);
        var payload = JsonElement.Parse("""{"amount":12}""");

        var answered = await new FlowEvents(Linker()).PublishAsync(Plans.Acme, "order.paid", "A-7", payload, Ct);

        answered.Should().Be(3);
        _answers.Select(a => a.Request).Should().Equal("any", "keyed", "empty-key", "refused");
        _answers[0].Answer.GetProperty("event").GetProperty("amount").GetInt32().Should().Be(12);
        await _requests.DidNotReceive().ListForInstanceAsync("other", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_event_without_a_topic_is_refused_and_one_without_a_key_reaches_only_the_waits_without_one()
    {
        await FluentActions.Awaiting(() => Linker().DeliverAsync(Plans.Acme, " ", null, default, Ct).AsTask()).Should().ThrowAsync<ArgumentException>();
        _instances.QueryAsync(Arg.Any<InstanceQuery>(), Arg.Any<CancellationToken>()).Returns(new Page<WorkflowInstance>([Instance("w1", InstanceStatus.Running)], 1));
        _requests.ListForInstanceAsync("w1", Arg.Any<CancellationToken>()).Returns([Request("w1", "keyed", "wait:keyed", Event("keyed", "t", "A-7")), Request("w1", "any", "wait:any", Event("any", "t"))]);

        (await Linker().DeliverAsync(Plans.Acme, "t", null, JsonElement.Parse("{}"), Ct)).Should().Be(1);
        _answers.Should().ContainSingle().Which.Request.Should().Be("any");
    }

    [Fact]
    public async Task An_event_reaches_only_the_waits_whose_rule_it_holds_with_what_each_read_of_its_run_when_it_parked()
    {
        _instances.QueryAsync(Arg.Any<InstanceQuery>(), Arg.Any<CancellationToken>()).Returns(new Page<WorkflowInstance>([Instance("w1", InstanceStatus.AwaitingInput)], 1));
        object Matching(string node, object rule, object values) => Wait(node, new { wait = "event", topic = "order.paid", match = new { rule, values } });
        var bigOrder = new { all = new object[] { new { left = "{{event.amount}}", @operator = "gt", right = 10 } } };
        var thisOrder = new { all = new object[] { new { left = "{{event.order}}", @operator = "equals", right = "{{conv.order}}" } } };
        _requests.ListForInstanceAsync("w1", Arg.Any<CancellationToken>()).Returns(
        [
            Request("w1", "big", "wait:big", Matching("big", bigOrder, new { })),
            Request("w1", "small", "wait:small", Matching("small", new { all = new object[] { new { left = "{{event.amount}}", @operator = "lt", right = 10 } } }, new { })),
            Request("w1", "mine", "wait:mine", Matching("mine", thisOrder, new Dictionary<string, string> { ["\"{{conv.order}}\""] = "A-7" })),
            Request("w1", "theirs", "wait:theirs", Matching("theirs", thisOrder, new Dictionary<string, string> { ["\"{{conv.order}}\""] = "B-2" })),
            Request("w1", "any", "wait:any", Event("any", "order.paid")),
        ]);

        var answered = await Linker().DeliverAsync(Plans.Acme, "order.paid", null, JsonElement.Parse("""{"amount":12,"order":"A-7"}"""), Ct);

        answered.Should().Be(3);
        _answers.Select(a => a.Request).Should().Equal("big", "mine", "any");
    }

    [Fact]
    public async Task A_timer_without_a_due_time_waits_for_its_fire_and_an_event_wait_without_a_timeout_is_not_timed_out()
    {
        _instances.GetAsync("w1", Arg.Any<CancellationToken>()).Returns(Instance("w1", InstanceStatus.AwaitingInput));
        _requests.ListForInstanceAsync("w1", Arg.Any<CancellationToken>()).Returns(
        [
            Request("w1", "bare", "wait:bare", Wait("bare", new { wait = "timer" })),
            Request("w1", "open", "wait:open", Event("open", "t")),
        ]);

        (await Linker().LinkAsync("w1", Plans.Acme.Value, Ct)).Should().Be(0);
        (await Linker().LinkAsync("w1", Plans.Acme.Value, Ct, fired: "bare")).Should().Be(1);
        (await Linker().LinkAsync("w1", Plans.Acme.Value, Ct, fired: "open")).Should().Be(0);
        _answers.Should().ContainSingle().Which.Request.Should().Be("bare");
    }

    [Fact]
    public async Task An_answer_stands_when_the_dispatcher_cannot_claim_the_instance_at_once()
    {
        _instances.GetAsync("w1", Arg.Any<CancellationToken>()).Returns(_ => Instance("w1", InstanceStatus.AwaitingInput), _ => throw new InvalidOperationException("The store is down."));
        _requests.ListForInstanceAsync("w1", Arg.Any<CancellationToken>()).Returns([Request("w1", "r1", "wait:t", Wait("t", new { wait = "timer", due = Now.ToString("O") }))]);
        using var dispatcher = new Prism.Workflows.Dispatch.DispatcherService(_instances, Substitute.For<Prism.Workflows.Dispatch.IWorkflowRunnerFactory>(),
            new Prism.Workflows.Dispatch.ConcurrencyLimiter(1), Options.Create(new WorkflowHostOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Prism.Workflows.Dispatch.DispatcherService>.Instance);

        var answered = await Linker(Services(s => s.AddSingleton(dispatcher))).LinkAsync("w1", Plans.Acme.Value, Ct);

        answered.Should().Be(1, "the dispatcher takes the instance later");
        await _instances.Received(2).GetAsync("w1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_observer_passes_every_event_on_and_asks_for_an_instance_that_parks_and_the_parent_of_one_that_ends()
    {
        var inner = Substitute.For<INotificationSink>();
        var linker = Linker();
        var observer = new FlowWaitObserver(inner, linker);
        EventEnvelope Envelope(string type, string instance) => new() { InstanceId = instance, Sequence = 1, EventType = type, TenantId = Plans.Acme.Value, PayloadJson = "{}", OccurredAt = Now };

        await observer.PublishAsync(Envelope(WorkflowEventTypes.WorkflowWaiting, "parked"), Ct);
        await observer.PublishAsync(Envelope(WorkflowEventTypes.WorkflowTerminated, "ended"), Ct);
        await observer.PublishAsync(Envelope(WorkflowEventTypes.RequestPending, "other"), Ct);
        await FluentActions.Awaiting(() => observer.PublishAsync(null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();

        await inner.Received(3).PublishAsync(Arg.Any<EventEnvelope>(), Arg.Any<CancellationToken>());
        (await linker.TakeAsync(Ct)).Should().Be(("parked", Plans.Acme.Value, false));
        (await linker.TakeAsync(Ct)).Should().Be(("ended", Plans.Acme.Value, true));
    }

    [Fact]
    public async Task The_job_logs_a_link_that_fails_and_a_pass_that_fails_and_runs_on_until_it_stops()
    {
        var linked = new TaskCompletionSource();
        var parented = new TaskCompletionSource();
        var swept = new TaskCompletionSource();
        var claimed = new TaskCompletionSource();
        _instances.GetAsync("broken", Arg.Any<CancellationToken>()).Returns<WorkflowInstance?>(_ =>
        {
            linked.TrySetResult();
            throw new InvalidOperationException("The store is down.");
        });
        _instances.GetAsync("orphan", Arg.Any<CancellationToken>()).Returns<WorkflowInstance?>(_ =>
        {
            parented.TrySetResult();
            throw new InvalidOperationException("The store is down.");
        });
        _instances.QueryAsync(Arg.Any<InstanceQuery>(), Arg.Any<CancellationToken>()).Returns<Page<WorkflowInstance>>(_ =>
        {
            swept.TrySetResult();
            throw new InvalidOperationException("The store is down.");
        });
        var timers = Substitute.For<IRuntimeTimerStore>();
        timers.ClaimDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<IReadOnlyList<RuntimeTimer>>(_ =>
        {
            claimed.TrySetResult();
            throw new InvalidOperationException("The timers are down.");
        });
        var services = Services(s => s.AddSingleton(timers));
        var linker = new FlowWaitLinker(services, TimeProvider.System);
        using var job = new FlowWaitService(linker, services, TimeProvider.System,
            Options.Create(new FlowWaitOptions { TimerInterval = TimeSpan.FromMilliseconds(20), SweepInterval = TimeSpan.FromMilliseconds(20) }));

        await job.StartAsync(Ct);
        linker.Request("broken", Plans.Acme.Value);
        linker.Request("orphan", Plans.Acme.Value, ended: true);
        await Task.WhenAll(linked.Task, parented.Task, swept.Task, claimed.Task).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await job.StopAsync(Ct);

        job.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("a failure of a link or a pass does not stop the job");
    }

    [Fact]
    public async Task A_timer_goes_to_the_hosts_timer_service_where_there_is_one()
    {
        var host = Substitute.For<ITimerService>();
        var store = new InMemoryRuntimeTimerStore();
        var run = new RunActivationContext(new RunId("r"), Plans.Acme, EnvironmentVariables.Empty) { InstanceId = "i1" };

        await new NodeTimers(new ServiceCollection().AddSingleton(host).AddSingleton<IRuntimeTimerStore>(store).BuildServiceProvider()).ScheduleAsync(run, "pause", 3, Now, Ct);
        await new NodeTimers(new ServiceCollection().AddSingleton<IRuntimeTimerStore>(store).BuildServiceProvider()).ScheduleAsync(run, "later", 4, Now, Ct);
        await FluentActions.Awaiting(() => new NodeTimers(new ServiceCollection().BuildServiceProvider()).ScheduleAsync(null!, "n", 1, Now, Ct).AsTask())
            .Should().ThrowAsync<ArgumentNullException>();

        await host.Received(1).ScheduleAsync("i1", "pause#3", Now, Arg.Any<CancellationToken>());
        store.Timers.Should().ContainSingle().Which.Node.Should().Be("later");
        (await store.ClaimDueAsync(Now, 0, Ct)).Should().BeEmpty("no more than the most asked for are claimed");
        (await store.ClaimDueAsync(Now, 10, Ct)).Should().ContainSingle();
        (await store.ClaimDueAsync(Now, 10, Ct)).Should().BeEmpty("a timer fires once");
    }

    [Fact]
    public async Task A_subflow_starts_its_child_once_and_an_unknown_flow_or_a_refusal_is_the_nodes_failure()
    {
        var launcher = Substitute.For<IInstanceLauncher>();
        var parent = new RunActivationContext(new RunId("run_p"), Plans.Acme, EnvironmentVariables.Empty);
        var flow = new ArtefactRef(ArtefactKind.Workflow, "support--child", "1.0.0");
        var subflows = new SubflowLauncher(launcher);
        Task<string> Start(StartResult result)
        {
            launcher.StartAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<StartInstanceRequest>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(result);
            return subflows.StartAsync(parent, flow, default, "run_p/sub/1", Ct).AsTask();
        }

        (await Start(new StartResult(StartResultKind.Accepted, Instance("c1", InstanceStatus.Dispatchable)))).Should().Be("c1");
        (await Start(new StartResult(StartResultKind.Duplicate, Instance("c1", InstanceStatus.Running)))).Should().Be("c1");
        (await FluentActions.Awaiting(() => Start(new StartResult(StartResultKind.UnknownWorkflow))).Should().ThrowAsync<NodeFailedException>()).Which.Code.Should().Be(SubflowLauncher.UnknownCode);
        (await FluentActions.Awaiting(() => Start(new StartResult(StartResultKind.InvalidContext))).Should().ThrowAsync<NodeFailedException>()).Which.Code.Should().Be(SubflowLauncher.RefusedCode);
        (await FluentActions.Awaiting(() => Start(new StartResult(StartResultKind.Accepted))).Should().ThrowAsync<NodeFailedException>()).Which.Code.Should().Be(SubflowLauncher.RefusedCode);
        await launcher.Received().StartAsync("support--child", "1.0.0", Arg.Is<StartInstanceRequest>(r => r.CorrelationId == "run_p"), "acme", "run_p/sub/1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_iterations_children_end_as_their_instances_did_and_a_failure_fails_the_parent_where_the_policy_says()
    {
        var launcher = Substitute.For<IInstanceLauncher>();
        var parent = new RunActivationContext(new RunId("run_i"), Plans.Acme, EnvironmentVariables.Empty);
        var ends = new WorkflowInstance?[]
        {
            Instance("c0", InstanceStatus.Completed, result: """[{"a":1}]"""),
            Instance("c1", InstanceStatus.Completed, result: """{"a":2}"""),
            Instance("c2", InstanceStatus.Completed),
            Instance("c3", InstanceStatus.Cancelled, reason: "Stopped by a clerk."),
            null,
            Instance("c5", InstanceStatus.DeadStopped, reason: "It broke."),
            Instance("c6", InstanceStatus.DeadStopped),
        };
        launcher.StartAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<StartInstanceRequest>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                var index = int.Parse(c.ArgAt<string?>(4)!.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
                return index == 7 ? new StartResult(StartResultKind.InvalidContext) : new StartResult(StartResultKind.Accepted, Instance($"c{index}", InstanceStatus.Dispatchable));
            });
        launcher.WaitForTerminalAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(c => ends[int.Parse(c.ArgAt<string>(0)[1..], System.Globalization.CultureInfo.InvariantCulture)]);
        var children = Enumerable.Range(0, 8).Select(i => new ChildRun(new ArtefactRef(ArtefactKind.Workflow, "support--each", "1.0.0:each"), JsonSerializer.SerializeToElement(i))).ToList();
        var coordinator = new InstanceChildRunCoordinator(launcher);

        var results = await coordinator.RunAsync(parent, "each", children, new ChildRunOptions(0, ChildFailurePolicy.CollectError) { Step = 2 }, Ct);

        results.Select(r => r.Status).Should().Equal(ChildRunStatus.Completed, ChildRunStatus.Completed, ChildRunStatus.Completed, ChildRunStatus.Cancelled,
            ChildRunStatus.Failed, ChildRunStatus.Failed, ChildRunStatus.Failed, ChildRunStatus.Failed);
        results[0].Outputs[0].GetProperty("a").GetInt32().Should().Be(1);
        results[1].Outputs[0].GetProperty("a").GetInt32().Should().Be(2);
        results[2].Outputs[0].ValueKind.Should().Be(JsonValueKind.Object);
        (results[3].Error, results[5].Error, results[6].Error).Should().Be(("Stopped by a clerk.", "It broke.", "DeadStopped"));
        results[4].Error.Should().Contain("did not end within");
        results[7].Error.Should().Contain("InvalidContext");
        await FluentActions.Awaiting(() => coordinator.RunAsync(parent, "each", children, new ChildRunOptions(4, ChildFailurePolicy.FailParent), Ct))
            .Should().ThrowAsync<ChildRunFailedException>();
        (await coordinator.RunAsync(parent, "each", children.Take(2).ToList(), new ChildRunOptions(2, ChildFailurePolicy.FailParent), Ct)).Should().HaveCount(2);
    }
}
