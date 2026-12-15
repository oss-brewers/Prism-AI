using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Testing.Tests;

[Trait("Category", "Unit")]
public sealed class KitWorkflowsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string> Workflows => [KitWorkflows.Linear, KitWorkflows.Branch, KitWorkflows.FanOut, KitWorkflows.Request, KitWorkflows.Failing, KitWorkflows.Slow];

    [Theory]
    [MemberData(nameof(Workflows))]
    public async Task Each_kit_workflow__builds_twice_to_the_same_graph(string workflow)
    {
        var source = new KitWorkflows();

        var first = await source.BuildAsync(KitWorkflows.Ref(workflow), RunId.New(), WorkspaceId.New(), Cancellation);
        var second = await new KitWorkflows().BuildAsync(KitWorkflows.Ref(workflow), RunId.New(), WorkspaceId.New(), Cancellation);

        second.ToMermaidString().Should().Be(first.ToMermaidString()).And.NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_build_in_a_second_source__resumes_a_checkpoint_of_the_first()
    {
        var store = new InMemoryCheckpointStore();
        var tag = "resume-" + RunId.New();
        CheckpointInfo? checkpoint = null;
        var first = new KitWorkflows();
        await using (var run = await InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store))
                         .RunStreamingAsync(await first.BuildAsync(KitWorkflows.Ref(KitWorkflows.Request), RunId.New(), WorkspaceId.New(), Cancellation), KitWorkflows.Input(tag), "session", Cancellation))
        {
            await foreach (var workflowEvent in run.WatchStreamAsync(blockOnPendingRequest: false, Cancellation))
            {
                checkpoint = workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved } ? saved : checkpoint;
            }
        }

        var second = new KitWorkflows();
        var outputs = new List<JsonElement>();
        await using (var resumed = await InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store))
                         .ResumeStreamingAsync(await second.BuildAsync(KitWorkflows.Ref(KitWorkflows.Request), RunId.New(), WorkspaceId.New(), Cancellation), checkpoint!, Cancellation))
        {
            await foreach (var workflowEvent in resumed.WatchStreamAsync(Cancellation))
            {
                if (workflowEvent is RequestInfoEvent request)
                {
                    await resumed.SendResponseAsync(request.Request.CreateResponse(KitWorkflows.Answer(tag, "yes")));
                }
                else if (workflowEvent is WorkflowOutputEvent output)
                {
                    outputs.Add(output.As<JsonElement>());
                }
            }
        }

        outputs.Should().ContainSingle().Which.GetProperty("answer").GetString().Should().Be("yes");
        first.Invocations(tag, "start").Should().Be(1);
        second.Invocations(tag, "start").Should().Be(0, "the resumed run does not repeat the superstep before the checkpoint");
        second.Invocations(tag, "finish").Should().Be(1);
        store.Count.Should().BePositive();
    }

    [Fact]
    public async Task An_unknown_definition__is_refused()
    {
        var act = async () => await new KitWorkflows().BuildAsync(KitWorkflows.Ref("kit.none"), RunId.New(), WorkspaceId.New(), Cancellation);

        await act.Should().ThrowAsync<KeyNotFoundException>().WithMessage("*kit.none*");
    }
}

[Trait("Category", "Unit")]
public sealed class InMemoryWorkflowHostTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plugin__registers_the_host__which_fails_a_run_when_no_workflow_source_is_registered()
    {
        await using var host = new InMemoryWorkflowHost(new InMemoryWorkflowHostState(), new EmptyServices(), new FakeTimeProvider());
        var run = RunId.New();
        var workspace = WorkspaceId.New();

        await host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("x"), HostStartMode.Interactive), Cancellation);
        var events = new List<HostEvent>();
        await foreach (var hostEvent in host.ObserveAsync(run, workspace, 0, Cancellation))
        {
            events.Add(hostEvent);
        }

        (await host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Failed);
        events.Should().ContainSingle().Which.Should().Match<HostEvent>(e => e.Kind == HostEventKinds.RunFailed && e.Payload.GetProperty("message").GetString()!.Contains("IWorkflowSource", StringComparison.Ordinal));
        host.Descriptor.Should().Be(new WorkflowHostDescriptor("workflowhost.memory"));
    }

    [Fact]
    public async Task A_killed_replica__reports_unhealthy_and_answers_no_more_calls()
    {
        var host = InMemoryWorkflowHost.Create(new InMemoryWorkflowHostState(), new KitWorkflows(), null, new FakeTimeProvider(), new InMemoryWorkflowHostOptions { Replica = "solo", RunsRole = false });

        (await host.CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Healthy);
        host.Replica.Should().Be("solo");
        host.Kill();

        (await host.CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Unhealthy);
        await FluentActions.Awaiting(() => host.GetStateAsync(RunId.New(), WorkspaceId.New(), Cancellation)).Should().ThrowAsync<ObjectDisposedException>();
        await host.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task A_host_disposed_of_with_its_container__ends_quietly__when_a_run_comes_to_rest_at_that_moment()
    {
        // The container is closed before the services in it are disposed of, so the run no longer finds its observer (D-R1-84).
        var observer = new ClosedContainerObserver();
        var host = InMemoryWorkflowHost.Create(new InMemoryWorkflowHostState(), new KitWorkflows(), observer, new FakeTimeProvider());
        await host.StartAsync(new HostStartRequest(RunId.New(), WorkspaceId.New(), KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("closing"), HostStartMode.Interactive), Cancellation);
        await observer.Called.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

        var disposal = host.DisposeAsync().AsTask();
        observer.Close.SetResult();

        await FluentActions.Awaiting(() => disposal).Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_run_without_an_observer__completes__and_its_holder_is_released()
    {
        var state = new InMemoryWorkflowHostState();
        await using var host = InMemoryWorkflowHost.Create(state, new KitWorkflows(), null, new FakeTimeProvider());
        var run = RunId.New();
        var workspace = WorkspaceId.New();

        await host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("solo"), HostStartMode.Interactive), Cancellation);
        await foreach (var hostEvent in host.ObserveAsync(run, workspace, 0, Cancellation))
        {
            hostEvent.Run.Should().Be(run);
        }

        await host.IdleAsync();
        state.HolderOf(run).Should().BeNull();
        state.HolderOf(RunId.New()).Should().BeNull();
        (await host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
    }

    [Fact]
    public async Task The_checkpoint_store__finds_its_checkpoints_by_session_and_parent()
    {
        var store = new InMemoryCheckpointStore();
        var value = JsonSerializer.SerializeToElement(new { step = 1 });

        var first = await store.CreateCheckpointAsync("session", value);
        var second = await store.CreateCheckpointAsync("session", value, first);
        await store.CreateCheckpointAsync("other", value);

        (await store.RetrieveIndexAsync("session")).Select(info => info.CheckpointId).Should().Equal(first.CheckpointId, second.CheckpointId);
        (await store.RetrieveIndexAsync("session", first)).Should().ContainSingle().Which.CheckpointId.Should().Be(second.CheckpointId);
        (await store.RetrieveCheckpointAsync("session", second)).GetProperty("step").GetInt32().Should().Be(1);
        await FluentActions.Awaiting(async () => await store.RetrieveCheckpointAsync("other", second)).Should().ThrowAsync<KeyNotFoundException>();
    }
}

file sealed class ClosedContainerObserver : IHostRunObserver
{
    public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Close { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask OnRestingAsync(HostRunState state, CancellationToken cancellationToken)
    {
        Called.SetResult();
        await Close.Task.WaitAsync(cancellationToken);
        throw new ObjectDisposedException(nameof(IServiceProvider));
    }
}

file sealed class EmptyServices : IServiceProvider
{
    public object? GetService(Type serviceType) => null;
}
