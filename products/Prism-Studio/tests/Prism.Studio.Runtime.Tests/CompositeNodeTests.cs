using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents;
using Prism.Agents.PrismWorkflow;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Effects;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Executors;
using Prism.Workflows.Notifications;
using Prism.Workflows.Persistence;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>Flows of the composite nodes (T7.3), as published plans.</summary>
internal static class CompositeFlows
{
    public static FlowPlan Plan(string name, FlowPlanNode[] nodes, CanvasEdge[] edges, LimitSettings? limits = null) => new()
    {
        Name = name,
        Version = "1.0.0",
        DocumentHash = new string('b', 64),
        Limits = limits ?? new LimitSettings(),
        Graph = new FlowPlanGraph([new FlowPlanNode("begin", "begin", "1") { Config = JsonElement.Parse("""{"mode":"task"}""") }, .. nodes], edges),
    };

    public static FlowPlanNode Node(string id, string type, object config) => new(id, type, "1") { Config = JsonSerializer.SerializeToElement(config) };

    public static CanvasEdge Edge(string from, string to, string? port = null) => new(from, to) { Port = port };

    public static FlowPlan Waiting => Plan("support--wait", [Node("pause", "delay", new { duration = "00:00:02" }), Node("say", "message", new { text = "waited" })],
        [Edge("begin", "pause"), Edge("pause", "say")]);

    public static FlowPlan Child => Plan("support--child", [Node("hi", "message", new { text = "Hi {{sys.query}}" })], [Edge("begin", "hi")]);

    public static FlowPlan Broken => Plan("support--broken", [Node("bad", "delay", new { until = "soon" })], [Edge("begin", "bad")]);

    public static FlowPlan Parent(string child = "support--child", object? onError = null) => Plan("support--parent",
        [
            Node("sub", "subflow", onError is null ? new { flow = child, flowVersion = "1.0.0" } : new { flow = child, flowVersion = "1.0.0", onError }),
            Node("say", "message", new { text = "{{sub.text}}!" }),
            Node("sorry", "message", new { text = "sorry" }),
        ],
        [Edge("begin", "sub"), Edge("sub", "say"), Edge("sub", "sorry", "error")]);

    public static FlowPlan Recursive => Plan("support--recursive", [Node("again", "subflow", new { flow = "support--recursive", flowVersion = "1.0.0" })], [Edge("begin", "again")],
        new LimitSettings { MaxDepth = 1 });

    public static FlowPlan Events => Plan("support--events",
        [Node("wait", "wait-event", new { topic = "order.paid", correlationKey = "{{sys.query}}" }), Node("say", "message", new { text = "paid {{wait.event.amount}}" })],
        [Edge("begin", "wait"), Edge("wait", "say")]);

    public static FlowPlan Each => new()
    {
        Name = "support--each",
        Version = "1.0.0",
        DocumentHash = new string('c', 64),
        Graph = new FlowPlanGraph(
            [
                Node("begin", "begin", new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }),
                Node("each", "iteration", new { items = "{{begin.list}}", parallelism = 2, outputs = new[] { new { name = "said", value = "{{t.text}}" } } }) with
                {
                    Body = new FlowPlanGraph([Node("t", "text", new { operation = "merge", text = "<{{item}}>" })], []),
                },
                Node("say", "message", new { text = "{{each.said}}" }),
            ],
            [Edge("begin", "each"), Edge("each", "say")]),
    };

    /// <summary>An iteration over the input's <c>list</c> whose body is <paramref name="body"/>; the flow's text is <paramref name="say"/>.</summary>
    public static FlowPlan Items(object iteration, FlowPlanNode[] body, CanvasEdge[] bodyEdges, string say = "{{each.said}}") => new()
    {
        Name = "support--items",
        Version = "1.0.0",
        DocumentHash = new string('d', 64),
        Graph = new FlowPlanGraph(
            [
                Node("begin", "begin", new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }),
                Node("each", "iteration", iteration) with { Body = new FlowPlanGraph(body, bodyEdges) },
                Node("say", "message", new { text = say }),
            ],
            [Edge("begin", "each"), Edge("each", "say")]),
    };

    /// <summary>An iteration whose items each wait for their <c>wait</c> in a delay of the body, then say their <c>name</c>.</summary>
    public static FlowPlan Waits(int parallelism) => Items(
        new { items = "{{begin.list}}", parallelism, outputs = new[] { new { name = "said", value = "{{t.text}}" } } },
        [Node("w", "delay", new { duration = "{{item.wait}}" }), Node("t", "text", new { operation = "merge", text = "<{{item.name}}>" })],
        [Edge("w", "t")]);

    /// <summary>An iteration whose items are times a delay of the body waits until: one that is not a time fails its item.</summary>
    public static FlowPlan Untils(string onItemError, string say) => Items(
        new { items = "{{begin.list}}", parallelism = 1, onItemError, outputs = new[] { new { name = "said", value = "{{t.text}}" } } },
        [Node("w", "delay", new { until = "{{item}}" }), Node("t", "text", new { operation = "merge", text = "<{{item}}>" })],
        [Edge("w", "t")],
        say);

    public static FlowPlan Agentic(PublishedArtefact agent, string session = "own") => Plan("support--agentic",
        [
            Node("ask", "agent", new { agent = agent.Ref.Name, agentVersion = agent.Ref.Version, prompt = "Review {{sys.query}}", session }),
            Node("say", "message", new { text = "{{ask.text}} [{{ask.usage.run}}]" }),
        ],
        [Edge("begin", "ask"), Edge("ask", "say")]);
}

/// <summary>Processes of Prism AI Workflow on shared in-memory stores, with the runtime pack: a process stopped and another started is a restart.</summary>
internal sealed class FlowRig(PublishedArtefact[] artefacts, Action<IServiceCollection>? configure = null, Action<StudioRuntimeBuilder>? runtime = null) : IAsyncDisposable
{
    private readonly List<IHost> _hosts = [];

    public InMemoryInstanceStore Instances { get; } = new();

    public InMemoryExternalRequestStore Requests { get; } = new();

    public InMemoryEventStore Events { get; } = new();

    public InMemoryApprovalStore Approvals { get; } = new();

    public InMemoryBlobStore Blobs { get; } = new();

    public InMemoryRuntimeTimerStore Timers { get; } = new();

    private OverflowCheckpointStore? _checkpoints;

    public IServiceProvider Services => _hosts[^1].Services;

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<FlowRig> StartAsync(PublishedArtefact[] artefacts, Action<IServiceCollection>? configure = null, Action<StudioRuntimeBuilder>? runtime = null)
    {
        var rig = new FlowRig(artefacts, configure, runtime);
        await rig.StartProcessAsync("a");
        return rig;
    }

    public async Task StartProcessAsync(string name)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        var services = builder.Services;
        Shared(services);
        configure?.Invoke(services);
        if (!services.Any(d => d.ServiceType == typeof(IInstanceLauncher)))
        {
            services.AddWorkflowHost().AddBackgroundServices();
        }

        services.Configure<WorkflowHostOptions>(o =>
        {
            o.ReplicaId = name;
            o.Lease.DurationSeconds = 3;
            o.Lease.RenewalSeconds = 1;
            o.Retry.BackoffBaseSeconds = 0.05;
            o.Retry.BackoffCapSeconds = 0.2;
            o.Approvals.SweepIntervalSeconds = 1;
            o.Drain.GraceSeconds = 1;
        });
        services.AddSingleton<IRuntimeTimerStore>(Timers);
        services.AddPrismStudioRuntime(r =>
        {
            r.UseArtefacts(_ => new MemoryReader(artefacts));
            runtime?.Invoke(r);
        });
        services.Configure<FlowWaitOptions>(o =>
        {
            o.TimerInterval = TimeSpan.FromMilliseconds(100);
            o.SweepInterval = TimeSpan.FromMilliseconds(300);
        });
        var host = builder.Build();
        await host.StartAsync(Ct);
        _hosts.Add(host);
    }

    public async Task StopProcessAsync()
    {
        var host = _hosts[^1];
        await host.StopAsync(Ct);
    }

    public Task<string> StartAsync(string flow, string query, string key) => StartAsync(flow, new AgentRunInput { Query = query }, key);

    public async Task<string> StartAsync(string flow, AgentRunInput input, string key)
    {
        var started = await Services.GetRequiredService<IInstanceLauncher>().StartAsync(flow, "1.0.0",
            new StartInstanceRequest { Context = input.ToJson(), InitiatorId = "clerk" }, Plans.Acme.Value, key, Ct);
        started.Kind.Should().Be(StartResultKind.Accepted);
        return started.Instance!.InstanceId;
    }

    public async Task<WorkflowInstance> UntilAsync(string instance, Func<WorkflowInstance, bool> until)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            WorkflowInstance? found;
            using (TenantScope.Begin(Plans.Acme.Value))
            {
                found = await Instances.GetAsync(instance, Ct);
            }

            if (found is not null && until(found))
            {
                return found;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"The instance {instance} is {found?.Status}: {found?.TerminalReason}");
            }

            await Task.Delay(50, Ct);
        }
    }

    public Task<WorkflowInstance> EndedAsync(string instance) => UntilAsync(instance, i => i.Status.IsTerminal());

    public static JsonElement Result(WorkflowInstance instance) => JsonElement.Parse(instance.ResultJson ?? "null");

    public async ValueTask DisposeAsync()
    {
        foreach (var host in Enumerable.Reverse(_hosts))
        {
            try
            {
                await host.StopAsync(CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                // Stopped before.
            }

            host.Dispose();
        }
    }

    public void Shared(IServiceCollection services)
    {
        var checkpoints = _checkpoints ??= new OverflowCheckpointStore(Blobs);
        services.TryAddSingleton<IInstanceStore>(Instances);
        services.TryAddSingleton(Instances);
        services.TryAddSingleton<IEventStore>(Events);
        services.TryAddSingleton<IApprovalStore>(Approvals);
        services.TryAddSingleton<IExternalRequestStore>(Requests);
        services.TryAddSingleton<IBlobStore>(Blobs);
        services.TryAddSingleton(checkpoints);
        services.TryAddSingleton<ICheckpointStore<JsonElement>>(checkpoints);
        services.TryAddSingleton<ICheckpointMaintenance>(checkpoints);
    }
}

/// <summary>T7.3, runtime: a delay parks the instance without a process, fires once across a restart, and with a timer service of the host writes no
/// row of Studio's.</summary>
[Trait("Category", "Runtime")]
public sealed class DelayTests
{
    [Fact]
    public async Task A_delay_of_two_seconds_fires_once_across_a_restart()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Waiting)]);
        var instance = await rig.StartAsync("support--wait", "Dana", "run_delay_1");
        var parked = await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput);
        parked.LeaseOwner.Should().BeNull("a delay waits without a process");
        await rig.StopProcessAsync();

        await rig.StartProcessAsync("b");
        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("waited");
        (ended.CompletedAt - parked.CreatedAt).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2));
        rig.Timers.Timers.Should().ContainSingle().Which.Should().Match<RuntimeTimer>(t => t.Node == "pause" && t.Instance == instance && t.Workspace == Plans.Acme);
        (await rig.Timers.ClaimDueAsync(DateTimeOffset.UtcNow.AddHours(1), 10, FlowRig.Ct)).Should().BeEmpty("the timer fired, and fires no more");
    }

    [Fact]
    public async Task With_a_timer_service_of_the_host_registered_no_row_is_written()
    {
        var service = new HostTimers();
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Waiting)], s => s.AddSingleton<ITimerService>(service));
        var instance = await rig.StartAsync("support--wait", "Dana", "run_delay_2");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        service.Scheduled.Should().ContainSingle().Which.Should().Be(((string, string))(instance, NodeTimers.ExecutorKey("pause", 2)));
        rig.Timers.Timers.Should().BeEmpty();
    }

    private sealed class HostTimers : ITimerService
    {
        private readonly List<(string Instance, string Executor, DateTimeOffset WakeAt, bool Fired)> _timers = [];

        public IReadOnlyList<(string, string)> Scheduled
        {
            get
            {
                lock (_timers)
                {
                    return [.. _timers.Select(t => (t.Instance, t.Executor))];
                }
            }
        }

        public ValueTask ScheduleAsync(string instanceId, string executorId, DateTimeOffset wakeAt, CancellationToken cancellationToken)
        {
            lock (_timers)
            {
                _timers.Add((instanceId, executorId, wakeAt, false));
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<(string InstanceId, string ExecutorId)>> ClaimDueAsync(DateTimeOffset now, int max, CancellationToken cancellationToken)
        {
            lock (_timers)
            {
                var due = _timers.Select((t, i) => (t, i)).Where(x => !x.t.Fired && x.t.WakeAt <= now).Take(max).ToList();
                foreach (var (t, i) in due)
                {
                    _timers[i] = t with { Fired = true };
                }

                return ValueTask.FromResult<IReadOnlyList<(string, string)>>([.. due.Select(x => (x.t.Instance, x.t.Executor))]);
            }
        }
    }
}

/// <summary>T7.3, runtime: a subflow is a child instance, started once for its step; the parent resumes with its result; a failed child follows the
/// node's onError; a flow that calls itself stops at the depth limit.</summary>
[Trait("Category", "Runtime")]
public sealed class SubflowTests
{
    [Fact]
    public async Task The_parent_resumes_with_the_childs_result()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Parent()), Flows.Artefact(CompositeFlows.Child)]);
        var instance = await rig.StartAsync("support--parent", "Dana", "run_parent_1");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("Hi Dana!");
        IReadOnlyList<WorkflowInstance> children;
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            children = (await rig.Instances.QueryAsync(new InstanceQuery { WorkflowName = "support--child" }, FlowRig.Ct)).Items;
        }

        var child = children.Should().ContainSingle().Subject;
        child.IdempotencyKey.Should().Be("run_parent_1/sub/2", "the child's key is the parent's run, the node and its step");
        child.CorrelationId.Should().Be("run_parent_1");
        AgentRunInput.From(JsonElement.Parse(child.ContextJson!)).Should().Match<AgentRunInput>(i => i.Depth == 1 && i.Parent!.Instance == instance && i.Parent.Node == "sub");
    }

    [Fact]
    public async Task A_child_started_twice_by_a_replayed_superstep_is_one_instance()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Child)]);
        var launcher = rig.Services.GetRequiredService<ISubflowLauncher>();
        var parent = new RunActivationContext(new RunId("run_replayed"), Plans.Acme, EnvironmentVariables.Empty) { InstanceId = "parent-1" };
        var flow = new ArtefactRef(ArtefactKind.Workflow, "support--child", "1.0.0");
        var input = new AgentRunInput { Query = "Dana" }.ToJson();

        var first = await launcher.StartAsync(parent, flow, input, "run_replayed/sub/2", FlowRig.Ct);
        var again = await launcher.StartAsync(parent, flow, input, "run_replayed/sub/2", FlowRig.Ct);

        again.Should().Be(first);
        using var scope = TenantScope.Begin(Plans.Acme.Value);
        (await rig.Instances.QueryAsync(new InstanceQuery { WorkflowName = "support--child" }, FlowRig.Ct)).Items.Should().ContainSingle();
        await FluentActions.Awaiting(() => launcher.StartAsync(parent, flow with { Name = "support--unknown" }, input, "k2", FlowRig.Ct).AsTask())
            .Should().ThrowAsync<NodeFailedException>().Where(e => e.Code == SubflowLauncher.UnknownCode);
    }

    [Fact]
    public async Task A_failed_child_follows_the_nodes_on_error()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Parent("support--broken", new { action = "branch" })), Flows.Artefact(CompositeFlows.Broken)]);
        var instance = await rig.StartAsync("support--parent", "Dana", "run_parent_2");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("sorry", "the child failed, and the node took its error port");
    }

    [Fact]
    public async Task A_flow_that_calls_itself_stops_at_its_depth_limit()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Recursive)]);
        var instance = await rig.StartAsync("support--recursive", "Dana", "run_deep");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.DeadStopped, "the child failed, and so did the node, which handles no error");
        ended.TerminalReason.Should().Contain("deeper than the run's limit of 1");
        IReadOnlyList<WorkflowInstance> all;
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            all = (await rig.Instances.QueryAsync(new InstanceQuery { WorkflowName = "support--recursive" }, FlowRig.Ct)).Items;
        }

        all.Should().HaveCount(2, "the first run starts one child at depth 1, which may not start another");
        var deepest = all.Single(i => i.InstanceId != instance);
        deepest.Status.Should().Be(InstanceStatus.DeadStopped);
        deepest.TerminalReason.Should().Contain("deeper than the run's limit of 1", "the child at depth 1 may start no other");
    }
}

/// <summary>T7.3, runtime: an iteration's items run as child instances of its body, each once for its step and index, with the parent parked as a
/// subflow's is: no lease is held while they run, at most <c>parallelism</c> run at once, and a host stopped and started while they run resumes the
/// parent and starts no item twice.</summary>
[Trait("Category", "Runtime")]
public sealed class IterationChildTests
{
    private const string BodyVersion = "1.0.0:each";

    [Fact]
    public async Task An_iterations_items_run_as_child_instances_and_their_outputs_are_collected_in_order()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Each)]);
        var input = new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = new[] { "a", "b", "c" } }) };
        var instance = await rig.StartAsync("support--each", input, "run_each_1");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        JsonElement.Parse(FlowRig.Result(ended).GetProperty("text").GetString()!).EnumerateArray().Select(e => e.GetString()).Should().Equal("<a>", "<b>", "<c>");
        var items = await ChildrenAsync(rig, "support--each");
        items.Select(i => i.IdempotencyKey).Should().BeEquivalentTo(["run_each_1/each/2/0", "run_each_1/each/2/1", "run_each_1/each/2/2"]);
        items.Should().AllSatisfy(i => ItemBodyInput.From(JsonElement.Parse(i.ContextJson!)).Parent.Should().Be(new FlowParent("run_each_1", instance, "each")));
        InstanceChildRunCoordinator.Outputs(null).EnumerateArray().Should().ContainSingle();
        InstanceChildRunCoordinator.Outputs("[1,2]").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task The_items_run_with_the_parent_parked_at_most_parallelism_at_once_and_their_outputs_come_in_the_items_order()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Waits(parallelism: 2))]);
        var list = new[] { new { name = "a", wait = "00:00:01.500" }, new { name = "b", wait = "00:00:00.500" }, new { name = "c", wait = "00:00:01" }, new { name = "d", wait = "00:00:00" },
            new { name = "e", wait = "00:00:00.500" } };
        var instance = await rig.StartAsync("support--items", new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list }) }, "run_items_1");

        var (most, parked, ended) = await WatchAsync(rig, instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        JsonElement.Parse(FlowRig.Result(ended).GetProperty("text").GetString()!).EnumerateArray().Select(e => e.GetString()).Should().Equal("<a>", "<b>", "<c>", "<d>", "<e>");
        most.Should().Be(2, "two items run at once, and no more");
        parked.Should().BeTrue("while items run, the parent waits for input and holds no lease");
        var children = await ChildrenAsync(rig, "support--items");
        children.Should().HaveCount(5).And.OnlyContain(c => c.Status == InstanceStatus.Completed);
        children.Select(c => c.IdempotencyKey).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task A_failed_item_is_skipped_with_its_error_listed_or_fails_the_parent_and_no_further_item_starts()
    {
        var list = new[] { "2001-01-01T00:00:00Z", "soon", "2001-01-01T00:00:00Z" };
        await using (var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Untils("skip", "{{each.errors}}"))]))
        {
            var instance = await rig.StartAsync("support--items", new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list }) }, "run_skip");

            var ended = await rig.EndedAsync(instance);

            ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
            var error = JsonElement.Parse(FlowRig.Result(ended).GetProperty("text").GetString()!).EnumerateArray().Should().ContainSingle().Subject;
            (error.GetProperty("index").GetInt32(), error.GetProperty("status").GetString()).Should().Be((1, nameof(ChildRunStatus.Failed)));
            (await ChildrenAsync(rig, "support--items")).OrderBy(c => c.IdempotencyKey, StringComparer.Ordinal).Select(c => c.Status)
                .Should().Equal(InstanceStatus.Completed, InstanceStatus.DeadStopped, InstanceStatus.Completed);
        }

        await using (var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Untils("fail", "{{each.said}}"))]))
        {
            var instance = await rig.StartAsync("support--items", new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list }) }, "run_fail");

            var ended = await rig.EndedAsync(instance);

            ended.Status.Should().Be(InstanceStatus.DeadStopped, "the item failed, and so did the node, which handles no error");
            ended.TerminalReason.Should().Contain("The item 1 failed");
            (await ChildrenAsync(rig, "support--items")).Select(c => c.IdempotencyKey).Should().BeEquivalentTo(["run_fail/each/2/0", "run_fail/each/2/1"],
                "once an item failed the node, the next does not start");
        }
    }

    [Fact]
    public async Task A_host_stopped_and_started_while_items_run_resumes_the_parent_and_starts_no_item_twice()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Waits(parallelism: 2))]);
        var list = new[] { new { name = "a", wait = "00:00:02" }, new { name = "b", wait = "00:00:02" }, new { name = "c", wait = "00:00:01" }, new { name = "d", wait = "00:00:01" } };
        var instance = await rig.StartAsync("support--items", new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list }) }, "run_items_restart");
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput);
        (await ChildrenAsync(rig, "support--items")).Should().NotBeEmpty();
        await rig.StopProcessAsync();

        await rig.StartProcessAsync("b");
        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        JsonElement.Parse(FlowRig.Result(ended).GetProperty("text").GetString()!).EnumerateArray().Select(e => e.GetString()).Should().Equal("<a>", "<b>", "<c>", "<d>");
        var children = await ChildrenAsync(rig, "support--items");
        children.Select(c => c.IdempotencyKey).Should().BeEquivalentTo(
            ["run_items_restart/each/2/0", "run_items_restart/each/2/1", "run_items_restart/each/2/2", "run_items_restart/each/2/3"], "each item started once");
        children.Should().OnlyContain(c => c.Status == InstanceStatus.Completed);
    }

    private static async Task<IReadOnlyList<WorkflowInstance>> ChildrenAsync(FlowRig rig, string flow)
    {
        using var scope = TenantScope.Begin(Plans.Acme.Value);
        return (await rig.Instances.QueryAsync(new InstanceQuery { WorkflowName = flow, WorkflowVersion = BodyVersion }, FlowRig.Ct)).Items;
    }

    // Watches the parent and its items until the parent ends: the most items that ran at once, and whether the parent was seen parked without a lease
    // while items ran.
    private static async Task<(int Most, bool Parked, WorkflowInstance Ended)> WatchAsync(FlowRig rig, string parent)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        var (most, parked) = (0, false);
        while (true)
        {
            WorkflowInstance? found;
            using (TenantScope.Begin(Plans.Acme.Value))
            {
                found = await rig.Instances.GetAsync(parent, FlowRig.Ct);
            }

            var running = (await ChildrenAsync(rig, "support--items")).Count(c => !c.Status.IsTerminal());
            most = Math.Max(most, running);
            parked |= running > 0 && found is { Status: InstanceStatus.AwaitingInput, LeaseOwner: null };
            if (found is not null && found.Status.IsTerminal())
            {
                return (most, parked, found);
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"The instance {parent} is {found?.Status}.");
            }

            await Task.Delay(20, FlowRig.Ct);
        }
    }
}

/// <summary>T7.3, runtime: a wait for an event parks until the runtime delivers one of its topic and correlation key.</summary>
[Trait("Category", "Runtime")]
public sealed class WaitEventTests
{
    [Fact]
    public async Task An_event_of_the_topic_and_key_wakes_the_wait_and_another_does_not()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(CompositeFlows.Events)]);
        var instance = await rig.StartAsync("support--events", "order-7", "run_events_1");
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput);
        var events = rig.Services.GetRequiredService<IFlowEvents>();

        (await events.PublishAsync(Plans.Acme, "order.paid", "order-8", JsonSerializer.SerializeToElement(new { amount = 3 }), FlowRig.Ct)).Should().Be(0);
        (await events.PublishAsync(Plans.Acme, "order.shipped", "order-7", JsonSerializer.SerializeToElement(new { amount = 3 }), FlowRig.Ct)).Should().Be(0);
        (await events.PublishAsync(Plans.Acme, "order.paid", "order-7", JsonSerializer.SerializeToElement(new { amount = 12 }), FlowRig.Ct)).Should().Be(1);

        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("paid 12");
    }
}

/// <summary>T7.3, runtime: a flow's agent node is a run of Prism-Agents, a child of the flow's instance, under the version the plan pins; its answer and
/// usage reach the flow; the agent's approval parks the instance, and its decision resumes it.</summary>
[Trait("Category", "Runtime")]
public sealed class AgentNodeTests
{
    private static PublishedArtefact Agent(bool approval = false) => Plans.Artefact(Plans.Minimal(p =>
    {
        p["model"] = new JsonObject { ["target"] = "scripted/helper" };
        if (approval)
        {
            p["tools"] = new JsonArray(new JsonObject
            {
                ["ref"] = "files",
                ["hash"] = "h",
                ["source"] = new JsonObject { ["kind"] = "builtin", ["settings"] = new JsonObject { ["tool"] = "file_list" } },
                ["descriptor"] = new JsonObject
                {
                    ["name"] = "list_my_files",
                    ["description"] = "Lists the files of the run.",
                    ["risk"] = "ReadOnly",
                    ["parameterSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                },
                ["approval"] = "always",
            });
        }
    }));

    private static async Task<(FlowRig Rig, GatewayTestHost Models)> RigAsync(PublishedArtefact agent, FlowPlan flow, params ScriptedResponse[] script)
    {
        var models = await GatewayTestHost.Create().WithTenant(Plans.Acme.Value).StartingAt(DateTimeOffset.UtcNow).WithModel("helper", script).BuildAsync();
        FlowRig? rig = null;
        rig = await FlowRig.StartAsync([agent, Flows.Artefact(flow)], s =>
        {
            var agents = s.AddPrismAgents(o =>
            {
                o.Tenancy.SingleTenant(Plans.Acme.Value);
                o.Approvals.DefaultExpiry = TimeSpan.FromHours(1);
                o.Redaction.AllowLossyResume = true;
            });
            agents.UsePrismWorkflowHost(host => host.ConfigureWorkflow(w => w.Approvals.SweepIntervalSeconds = 1));
            s.AddSingleton(models.Gateway);
            s.AddSingleton(models.Catalogue);
            s.Replace(ServiceDescriptor.Singleton<Prism.Agents.Security.IPermissionAuthorizer>(new AllowAll()));
        });
        return (rig, models);
    }

    [Fact]
    public async Task A_flows_agent_node_is_a_child_run_of_its_instance_under_the_plans_version_and_its_usage_reaches_the_flow()
    {
        var agent = Agent();
        var (rig, models) = await RigAsync(agent, CompositeFlows.Agentic(agent), ScriptedResponse.WithText("The claim is valid."));
        await using var _ = models;
        await using var __ = rig;

        var instance = await rig.StartAsync("support--agentic", "claim 7", "run_agentic_1");
        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        var runs = (await rig.Services.GetRequiredService<Prism.Agents.Storage.IRunStore>().ListAsync(new Prism.Agents.Tenancy.TenantId(Plans.Acme.Value), new Prism.Agents.Storage.RunQuery(), FlowRig.Ct)).Items;
        var run = runs.Should().ContainSingle().Subject;
        (run.AgentName, run.AgentVersion).Should().Be((agent.Ref.Name, agent.Ref.Version), "the run is of the version the plan pins");
        run.IdempotencyKey.Should().Be($"workflow:{instance}/{AgentNodeCompiler.NameOf("ask")}/0", "the run records the flow's instance and the node as its parent");
        run.User.Should().Be(new Prism.Agents.UserId("clerk"), "the run acts for the instance's initiator");
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be($"The claim is valid. [{run.Id.Value}]");
    }

    [Fact]
    public async Task An_agents_tool_approval_parks_the_instance_and_its_decision_resumes_it()
    {
        var agent = Agent(approval: true);
        var (rig, models) = await RigAsync(agent, CompositeFlows.Agentic(agent),
            ScriptedResponse.WithToolCall("list_my_files", new Dictionary<string, object?>()), ScriptedResponse.WithText("You have no files."));
        await using var _ = models;
        await using var __ = rig;
        var instance = await rig.StartAsync("support--agentic", "my files", "run_agentic_2");

        var parked = await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput);
        parked.LeaseOwner.Should().BeNull();
        var tenant = new Prism.Agents.Tenancy.TenantId(Plans.Acme.Value);
        var host = rig.Services.GetRequiredService<Prism.Agents.Hosting.IRunHost>();
        var runId = (await rig.Services.GetRequiredService<Prism.Agents.Storage.IRunStore>().ListAsync(tenant, new Prism.Agents.Storage.RunQuery(), FlowRig.Ct)).Items.Single().Id;
        Prism.Agents.Hosting.RunHostState? state = null;
        for (var i = 0; i < 300 && state is not { Pending.Count: > 0 }; i++)
        {
            state = await host.GetStateAsync(tenant, runId, FlowRig.Ct);
            await Task.Delay(50, FlowRig.Ct);
        }

        state!.Pending.Should().NotBeEmpty("the run waits for the approval of its tool");
        var outcome = Prism.Agents.Hosting.ApprovalOutcome.Approve("lead");
        await host.AnswerAsync(tenant, runId, new Prism.Agents.Hosting.RequestAnswer(state.Pending[0].RequestId, outcome, null, outcome.DecidedBy, DateTimeOffset.UtcNow)
        {
            DeciderGroups = ["studio-deciders"],
        }, FlowRig.Ct);

        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().StartWith("You have no files.");
    }

    private sealed class AllowAll : Prism.Agents.Security.IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, Prism.Agents.Tenancy.TenantId tenant, string permission, Prism.Agents.Security.ResourceRef? resource,
            CancellationToken ct) => ValueTask.FromResult(true);
    }
}

/// <summary>T7.3: the agent node's message and session, and its reply's outputs and usage, on a bare workflow where a stand-in answers for
/// Prism-Agents' node.</summary>
[Trait("Category", "Unit")]
public sealed class AgentNodeUnitTests
{
    [Fact]
    public void A_shared_session_carries_the_conversation_before_the_message_and_an_own_one_does_not()
    {
        var history = JsonSerializer.SerializeToElement(new[] { new { role = "user", content = "Hello" }, new { role = "assistant", content = "Hi" } });

        AgentNodeExecutor.Message("Review it", history, shared: true).Should().Be("The conversation so far:\nuser: Hello\nassistant: Hi\n\nReview it");
        AgentNodeExecutor.Message("Review it", history, shared: false).Should().Be("Review it");
        AgentNodeExecutor.Message("Review it", JsonSerializer.SerializeToElement(Array.Empty<object>()), shared: true).Should().Be("Review it");
        AgentNodeExecutor.Shares(JsonSerializer.SerializeToElement(new { session = "own" })).Should().BeFalse();
        AgentNodeExecutor.Shares(JsonSerializer.SerializeToElement(new { session = "shared", history = false })).Should().BeTrue();
        AgentNodeExecutor.Shares(JsonSerializer.SerializeToElement(new { history = false })).Should().BeFalse();
        AgentNodeExecutor.Shares(JsonSerializer.SerializeToElement(new { })).Should().BeTrue();
    }

    [Fact]
    public async Task The_reply_becomes_the_nodes_outputs_and_its_usage_the_flows()
    {
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IWorkflowNodeFactory, AgentNodeFactory>();
        services.AddSingleton<IContainerNodeCompiler>(new StandIn());
        await using var provider = services.BuildServiceProvider();
        var plan = CompositeFlows.Plan("support--unit", [CompositeFlows.Node("ask", "agent", new { agent = "a", agentVersion = "v", session = "own" }),
            CompositeFlows.Node("say", "message", new { text = "{{ask.text}}" })], [CompositeFlows.Edge("begin", "ask"), CompositeFlows.Edge("ask", "say")]);
        var run = new RunActivationContext(new RunId("run_unit"), Plans.Acme, EnvironmentVariables.Empty);
        var workflow = provider.GetRequiredService<FlowWiring>().Wire(plan, "1.0.0", Plans.Acme, provider, run).Workflow;

        var events = new List<WorkflowEvent>();
        await using var running = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, new AgentRunInput { Query = "claim 7" }.ToJson(), cancellationToken: FlowRig.Ct);
        await foreach (var e in running.WatchStreamAsync(FlowRig.Ct))
        {
            events.Add(e);
        }

        var completed = events.OfType<NodeCompletedEvent>().Single(e => e.NodeId == "ask");
        completed.Usage.Should().Be(new NodeUsage(7, 3) { Cost = 0.02m });
        var outputs = JsonElement.Parse(completed.Outputs!);
        outputs.GetProperty("text").GetString().Should().Be("Echo: claim 7");
        outputs.GetProperty("usage").GetProperty("run").GetString().Should().Be("wf-1");
        outputs.GetProperty("structured").ValueKind.Should().Be(JsonValueKind.Null);
        events.OfType<NodeCompletedEvent>().Select(e => e.NodeId).Should().Equal("begin", "ask", "say");
    }

    [Fact]
    public void Without_prism_ai_workflows_build_context_an_agent_node_does_not_build()
    {
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IWorkflowNodeFactory, AgentNodeFactory>();
        services.AddSingleton<IContainerNodeCompiler, AgentNodeCompiler>();
        using var provider = services.BuildServiceProvider();
        var plan = CompositeFlows.Plan("support--unit", [CompositeFlows.Node("ask", "agent", new { agent = "a", agentVersion = "v" })], [CompositeFlows.Edge("begin", "ask")]);

        FluentActions.Invoking(() => provider.GetRequiredService<FlowWiring>().Wire(plan, "1.0.0", Plans.Acme, provider, null))
            .Should().Throw<InvalidOperationException>().WithMessage("*runs only in a host of Prism AI Workflow*");
    }

    // Stands in for Prism-Agents' node: answers the call with an echo and usage.
    private sealed class StandIn : IContainerNodeCompiler
    {
        public string TypeId => AgentNodeFactory.TypeIdValue;

        public ContainerBinding Compile(ContainerCompilation compilation)
        {
            var echo = new Echo(AgentNodeCompiler.NameOf(compilation.Node.Id));
            compilation.Builder.BindExecutor(echo);
            compilation.Builder.AddEdge<AgentNodeCall>(compilation.Executor, echo, call => call is not null);
            compilation.Builder.AddEdge<AgentNodeReply>(echo, compilation.Executor, reply => reply is not null);
            return new ContainerBinding(compilation.Executor, compilation.Executor);
        }
    }

    private sealed class Echo(string id) : Executor<AgentNodeCall>(id)
    {
        public override ValueTask HandleAsync(AgentNodeCall message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            context.SendMessageAsync(new AgentNodeReply { Run = "wf-1", Text = "Echo: " + message.Message.Replace("{{sys.query}}", string.Empty, StringComparison.Ordinal), InputTokens = 7, OutputTokens = 3, Cost = 0.02m },
                cancellationToken: cancellationToken);

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<AgentNodeReply>();
    }
}

/// <summary>T7.3: Studio's timers in memory claim each due timer once, in order of time.</summary>
[Trait("Category", "Unit")]
public sealed class RuntimeTimerStoreTests
{
    [Fact]
    public async Task A_due_timer_is_claimed_once_and_a_later_one_waits()
    {
        var store = new InMemoryRuntimeTimerStore();
        var now = DateTimeOffset.UtcNow;
        await store.ScheduleAsync(new RuntimeTimer(Plans.Acme, "i1", "pause", 2, now.AddSeconds(-1)), FlowRig.Ct);
        await store.ScheduleAsync(new RuntimeTimer(Plans.Acme, "i1", "pause", 2, now.AddSeconds(-5)), FlowRig.Ct);
        await store.ScheduleAsync(new RuntimeTimer(Plans.Acme, "i2", "pause", 2, now.AddMinutes(1)), FlowRig.Ct);

        (await store.ClaimDueAsync(now, 10, FlowRig.Ct)).Should().ContainSingle().Which.Instance.Should().Be("i1");
        (await store.ClaimDueAsync(now, 10, FlowRig.Ct)).Should().BeEmpty();
        (await store.ClaimDueAsync(now.AddMinutes(2), 10, FlowRig.Ct)).Should().ContainSingle().Which.Instance.Should().Be("i2");
        store.Timers.Should().HaveCount(2, "the step's second schedule changed nothing");
    }
}
