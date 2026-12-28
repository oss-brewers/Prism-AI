using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Prism.Studio.Effects;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Executors;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.3: the linker answers a node's wait only when what it waits for has happened, once, and leaves alone what is not a wait of a flow.</summary>
[Trait("Category", "Unit")]
public sealed class FlowWaitLinkerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private readonly IInstanceStore _instances = Substitute.For<IInstanceStore>();
    private readonly IExternalRequestStore _requests = Substitute.For<IExternalRequestStore>();
    private readonly IInstanceControl _control = Substitute.For<IInstanceControl>();
    private readonly List<(string Instance, string Request, JsonElement Answer)> _answers = [];

    public FlowWaitLinkerTests()
    {
        _control.RespondAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement>(), Arg.Any<ClaimsPrincipal?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                _answers.Add((c.ArgAt<string>(0), c.ArgAt<string>(1), c.ArgAt<JsonElement>(2).Clone()));
                return Task.FromResult(ControlResult.Accepted(Instance("parent", InstanceStatus.AwaitingInput)));
            });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WorkflowInstance Instance(string id, InstanceStatus status, string? context = null, string? result = null, string? reason = null) => new()
    {
        InstanceId = id,
        TenantId = Plans.Acme.Value,
        WorkflowName = "support--flow",
        WorkflowVersion = "1.0.0",
        Status = status,
        ContextJson = context,
        ResultJson = result,
        TerminalReason = reason,
        CreatedAt = Now,
        UpdatedAt = Now,
    };

    private static ExternalRequestRecord Request(string id, string port, object? question, ExternalRequestState state = ExternalRequestState.Pending, string? raw = null) => new()
    {
        InstanceId = "parent",
        RequestId = id,
        TenantId = Plans.Acme.Value,
        PortId = port,
        RequestJson = raw ?? (question is null ? null : JsonSerializer.Serialize(question)),
        State = state,
        CreatedAt = Now,
    };

    private static object Wait(string node, object data) => new { kind = "wait", nodeId = node, data };

    private FlowWaitLinker Linker(bool withRequests = true, ITimerService? timers = null, IRuntimeTimerStore? store = null)
    {
        var services = new ServiceCollection().AddSingleton(_instances).AddSingleton(_control);
        if (withRequests)
        {
            services.AddSingleton(_requests);
        }

        if (timers is not null)
        {
            services.AddSingleton(timers);
        }

        if (store is not null)
        {
            services.AddSingleton(store);
        }

        return new FlowWaitLinker(services.BuildServiceProvider(), new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now));
    }

    private void Parent(params ExternalRequestRecord[] requests)
    {
        _instances.GetAsync("parent", Arg.Any<CancellationToken>()).Returns(Instance("parent", InstanceStatus.AwaitingInput));
        _requests.ListForInstanceAsync("parent", Arg.Any<CancellationToken>()).Returns(requests);
    }

    [Fact]
    public async Task A_timer_is_answered_when_it_is_due_or_fired_and_not_before()
    {
        Parent(Request("r1", "wait:early", Wait("early", new { wait = "timer", due = Now.AddMinutes(5).ToString("O") })),
            Request("r2", "wait:late", Wait("late", new { wait = "timer", due = Now.AddSeconds(-1).ToString("O") })),
            Request("r3", "wait:fired", Wait("fired", new { wait = "timer", due = Now.AddMinutes(5).ToString("O") })));

        var answered = await Linker().LinkAsync("parent", Plans.Acme.Value, Ct, fired: "fired");

        answered.Should().Be(2);
        _answers.Select(a => a.Request).Should().Equal("r2", "r3");
        _answers[0].Answer.GetProperty("firedAt").GetString().Should().Be(Now.ToString("O"));
    }

    [Fact]
    public async Task An_event_wait_times_out_when_its_time_has_passed_or_its_timer_fired_and_is_otherwise_left_for_its_event()
    {
        Parent(Request("r1", "wait:a", Wait("a", new { wait = "event", topic = "t", expires = Now.AddSeconds(-1).ToString("O") })),
            Request("r2", "wait:b", Wait("b", new { wait = "event", topic = "t", expires = Now.AddMinutes(1).ToString("O") })),
            Request("r3", "wait:c", Wait("c", new { wait = "event", topic = "t" })),
            Request("r4", "wait:d", Wait("d", new { wait = "event", topic = "t", expires = Now.AddMinutes(1).ToString("O") })));

        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct, fired: "d")).Should().Be(2);
        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct, fired: "c")).Should().Be(1, "a wait without a timeout has no timer to fire");

        _answers.Select(a => a.Request).Should().Equal("r1", "r4", "r1");
        _answers.Should().AllSatisfy(a => a.Answer.GetProperty("timeout").GetBoolean().Should().BeTrue());
    }

    [Fact]
    public async Task A_child_is_answered_with_its_end_and_a_child_that_is_gone_as_missing()
    {
        Parent(Request("r1", "wait:done", Wait("done", new { wait = "child", instance = "c1" })),
            Request("r2", "wait:running", Wait("running", new { wait = "child", instance = "c2" })),
            Request("r3", "wait:gone", Wait("gone", new { wait = "child", instance = "c3" })),
            Request("r4", "wait:nameless", Wait("nameless", new { wait = "child" })));
        _instances.GetAsync("c1", Arg.Any<CancellationToken>()).Returns(Instance("c1", InstanceStatus.DeadStopped, reason: "It broke."));
        _instances.GetAsync("c2", Arg.Any<CancellationToken>()).Returns(Instance("c2", InstanceStatus.Running));

        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(2);

        var (_, _, ended) = _answers.Single(a => a.Request == "r1");
        (ended.GetProperty("status").GetString(), ended.GetProperty("reason").GetString()).Should().Be(("DeadStopped", "It broke."));
        ended.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        _answers.Single(a => a.Request == "r3").Answer.GetProperty("status").GetString().Should().Be("Missing");
    }

    [Fact]
    public async Task An_iterations_children_are_answered_once_one_has_ended_with_every_one_that_has()
    {
        Parent(Request("r1", "wait:each", Wait("each", new { wait = "children", instances = new[] { "c1", "c2", "c3" } })),
            Request("r2", "wait:busy", Wait("busy", new { wait = "children", instances = new[] { "c2" } })),
            Request("r3", "wait:none", Wait("none", new { wait = "children" })));
        _instances.GetAsync("c1", Arg.Any<CancellationToken>()).Returns(Instance("c1", InstanceStatus.Completed, result: """[{"said":"a"}]"""));
        _instances.GetAsync("c2", Arg.Any<CancellationToken>()).Returns(Instance("c2", InstanceStatus.Running));

        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(1, "a wait whose children all run, or that names none, is left");

        var ended = _answers.Single().Answer.GetProperty("ended").EnumerateArray().ToList();
        ended.Select(e => (e.GetProperty("instance").GetString(), e.GetProperty("status").GetString())).Should().Equal(("c1", "Completed"), ("c3", "Missing"));
        ended[0].GetProperty("result")[0].GetProperty("said").GetString().Should().Be("a");
    }

    [Fact]
    public async Task The_parent_of_an_items_child_that_ended_is_looked_at()
    {
        var item = new ItemBodyInput(JsonSerializer.SerializeToElement("a"), 0) { Parent = new FlowParent("run_p", "parent", "each") }.ToJson().GetRawText();
        _instances.GetAsync("c1", Arg.Any<CancellationToken>()).Returns(Instance("c1", InstanceStatus.Completed, item, """[{"said":"a"}]"""));
        Parent(Request("r1", "wait:each", Wait("each", new { wait = "children", instances = new[] { "c1" } })));

        (await Linker().LinkParentAsync("c1", Plans.Acme.Value, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task What_is_not_a_pending_wait_of_a_flow_is_left_alone()
    {
        Parent(Request("r1", "approval:x", Wait("x", new { wait = "timer", due = Now.ToString("O") })),
            Request("r2", "wait:x", Wait("x", new { wait = "timer", due = Now.ToString("O") }), ExternalRequestState.Answered),
            Request("r3", "wait:x", question: null),
            Request("r4", "wait:x", question: null, raw: "{not json"),
            Request("r5", "wait:x", Wait("x", new { wait = "something" })));

        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(0);
        _answers.Should().BeEmpty();
    }

    [Fact]
    public async Task An_instance_that_is_gone_ended_or_without_a_request_store_has_nothing_to_answer()
    {
        _instances.GetAsync("ended", Arg.Any<CancellationToken>()).Returns(Instance("ended", InstanceStatus.Completed));
        Parent(Request("r1", "wait:x", Wait("x", new { wait = "timer", due = Now.ToString("O") })));

        (await Linker().LinkAsync("gone", Plans.Acme.Value, Ct)).Should().Be(0);
        (await Linker().LinkAsync("ended", Plans.Acme.Value, Ct)).Should().Be(0);
        (await Linker(withRequests: false).LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(0);
        (await Linker(withRequests: false).DeliverAsync(Plans.Acme, "t", null, default, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task An_answer_the_instance_refuses_is_not_counted()
    {
        Parent(Request("r1", "wait:x", Wait("x", new { wait = "timer", due = Now.ToString("O") })));
        _control.RespondAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement>(), Arg.Any<ClaimsPrincipal?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new ControlResult(ControlResultKind.AlreadyAnswered));

        (await Linker().LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task The_parent_of_an_instance_that_ended_is_looked_at_and_an_instance_without_one_is_not()
    {
        var child = new AgentRunInput { Parent = new FlowParent("run_p", "parent", "sub") }.ToJson().GetRawText();
        _instances.GetAsync("child", Arg.Any<CancellationToken>()).Returns(Instance("child", InstanceStatus.Completed, child, """{"text":"done"}"""));
        _instances.GetAsync("orphan", Arg.Any<CancellationToken>()).Returns(Instance("orphan", InstanceStatus.Completed, "{}"));
        Parent(Request("r1", "wait:sub", Wait("sub", new { wait = "child", instance = "child" })));

        (await Linker().LinkParentAsync("child", Plans.Acme.Value, Ct)).Should().Be(1);
        (await Linker().LinkParentAsync("orphan", Plans.Acme.Value, Ct)).Should().Be(0);
        (await Linker().LinkParentAsync("unknown", Plans.Acme.Value, Ct)).Should().Be(0);

        _answers.Single().Answer.GetProperty("result").GetProperty("text").GetString().Should().Be("done");
    }

    [Fact]
    public async Task An_instance_is_queued_once_until_it_is_taken_and_what_names_no_instance_or_tenant_is_not_queued()
    {
        var linker = Linker();

        linker.Request("i1", Plans.Acme.Value);
        linker.Request("i1", Plans.Acme.Value);
        linker.Request("i1", Plans.Acme.Value, ended: true);
        linker.Request(" ", Plans.Acme.Value);
        linker.Request("i2", null);
        linker.Request("i3", Tenancy.AllTenants);

        (await linker.TakeAsync(Ct)).Should().Be(("i1", Plans.Acme.Value, false));
        (await linker.TakeAsync(Ct)).Should().Be(("i1", Plans.Acme.Value, true));
        linker.Request("i1", Plans.Acme.Value);
        (await linker.TakeAsync(Ct)).Should().Be(("i1", Plans.Acme.Value, false), "taken, it may be asked for again");
    }

    [Fact]
    public async Task The_sweep_asks_for_every_instance_that_waits()
    {
        _instances.QueryAsync(Arg.Any<InstanceQuery>(), Arg.Any<CancellationToken>())
            .Returns(new Page<WorkflowInstance>([Instance("w1", InstanceStatus.AwaitingInput), Instance("w2", InstanceStatus.AwaitingInput)], 2));
        var linker = Linker();

        await linker.SweepOnceAsync(Ct);

        (await linker.TakeAsync(Ct)).Instance.Should().Be("w1");
        (await linker.TakeAsync(Ct)).Instance.Should().Be("w2");
    }

    [Fact]
    public async Task The_timers_due_come_from_the_hosts_timer_service_where_there_is_one_and_from_studios_store_otherwise()
    {
        var host = Substitute.For<ITimerService>();
        host.ClaimDueAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<(string, string)> { ("i1", "pause#2"), ("gone", "pause#3"), ("i1", "bare") });
        _instances.GetAsync("i1", Arg.Any<CancellationToken>()).Returns(Instance("i1", InstanceStatus.AwaitingInput));
        var store = new InMemoryRuntimeTimerStore();
        await store.ScheduleAsync(new RuntimeTimer(Plans.Acme, "i9", "wait", 4, Now.AddSeconds(-1)), Ct);
        var withHost = new ServiceCollection().AddSingleton(_instances).AddSingleton(host).AddSingleton<IRuntimeTimerStore>(store).BuildServiceProvider();
        var withStore = new ServiceCollection().AddSingleton<IRuntimeTimerStore>(store).BuildServiceProvider();
        var withNothing = new ServiceCollection().BuildServiceProvider();

        (await NodeTimers.ClaimDueAsync(withHost, Now, Ct)).Should().Equal(("i1", Plans.Acme.Value, "pause"), ("i1", Plans.Acme.Value, "bare"));
        (await NodeTimers.ClaimDueAsync(withStore, Now, Ct)).Should().Equal(("i9", Plans.Acme.Value, "wait"));
        (await NodeTimers.ClaimDueAsync(withNothing, Now, Ct)).Should().BeEmpty();
        await FluentActions.Awaiting(() => new NodeTimers(withStore).ScheduleAsync(new RunActivationContext(new RunId("r"), Plans.Acme, EnvironmentVariables.Empty), "n", 1, Now, Ct).AsTask())
            .Should().ThrowAsync<InvalidOperationException>("a timer belongs to an instance");
    }

    [Fact]
    public async Task The_job_claims_the_timers_under_its_lease_and_answers_their_waits()
    {
        var store = new InMemoryRuntimeTimerStore();
        await store.ScheduleAsync(new RuntimeTimer(Plans.Acme, "parent", "pause", 2, Now.AddMinutes(-1)), Ct);
        Parent(Request("r1", "wait:pause", Wait("pause", new { wait = "timer", due = Now.AddHours(1).ToString("O") })));
        var leases = Substitute.For<Infrastructure.Jobs.ILeaseStore>();
        leases.TryAcquireAsync(FlowWaitService.Lease, Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(false, true);
        var services = new ServiceCollection().AddSingleton(_instances).AddSingleton(_requests).AddSingleton(_control).AddSingleton<IRuntimeTimerStore>(store).AddSingleton(leases)
            .BuildServiceProvider();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var job = new FlowWaitService(new FlowWaitLinker(services, time), services, time, Options.Create(new FlowWaitOptions()));

        await job.FireTimersOnceAsync(Ct);
        _answers.Should().BeEmpty("another instance holds the lease");
        await job.FireTimersOnceAsync(Ct);

        _answers.Should().ContainSingle().Which.Request.Should().Be("r1");
    }

    [Fact]
    public async Task An_answer_wakes_the_instance_through_the_dispatcher_where_this_process_has_one()
    {
        Parent(Request("r1", "wait:x", Wait("x", new { wait = "timer", due = Now.ToString("O") })));
        var failing = Substitute.For<IInstanceControl>();
        failing.RespondAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement>(), Arg.Any<ClaimsPrincipal?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ControlResult.Accepted(Instance("parent", InstanceStatus.Dispatchable)));

        // Without a dispatcher, the answer stands and the instance waits for whichever process claims it.
        var linker = new FlowWaitLinker(new ServiceCollection().AddSingleton(_instances).AddSingleton(_requests).AddSingleton(failing).BuildServiceProvider(),
            new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now));

        (await linker.LinkAsync("parent", Plans.Acme.Value, Ct)).Should().Be(1);
    }
}
