using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.AI.Runs;
using PrismRag.AI.Runs.InProcess;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;
using static PrismRag.AI.Tests.Runs.RunsTesting;
using RunStatus = PrismRag.AI.Runs.RunStatus;

namespace PrismRag.AI.Tests.Runs;

/// <summary>A replica whose workflows are the kit's, so that a run can wait for a request or for a release.</summary>
internal static class KitReplica
{
    public static async Task<(RunsReplica Replica, KitWorkflows Workflows, FakeTimeProvider Clock)> StartAsync(string? name = "kit", bool runsRole = true)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new KitWorkflows();
        var replica = await RunsReplica.StartAsync(database, clock, name, new ReplicaOptions { RunsRole = runsRole, Configure = services => services.AddSingleton<IWorkflowSource>(workflows) });
        return (replica, workflows, clock);
    }

    public static Task<object?> StatusAsync(RunsReplica replica, RunId run) =>
        RunsServer.ScalarAsync(replica.Database, "SELECT status FROM runs WHERE id = @run", ("run", run.Value));
}

[Trait("Category", "Component")]
public sealed class RunServiceResumeTests
{
    [Fact]
    public async Task A_suspended_run__is_resumed_by_a_reply__and_completes_with_its_outputs()
    {
        var (replica, _, _) = await KitReplica.StartAsync();
        await using var _ = replica;
        var workspace = WorkspaceId.New();
        var tag = "resume-" + RunId.New();
        var request = new RunRequest(workspace, KitWorkflows.Ref(KitWorkflows.Request), KitWorkflows.Input(tag));

        var first = await InAsync(workspace, () => AllAsync(replica.Runs.StartAsync(request, Cancellation)));
        var run = first[0].Run;
        await Eventually.BecomesTrueAsync(async () => (string?)await KitReplica.StatusAsync(replica, run) == "suspended", "the service records the suspension", cancellationToken: Cancellation);
        var asked = first.Single(runEvent => runEvent.Type == RunEventTypes.InputRequested);
        var second = await InAsync(workspace, () => AllAsync(replica.Runs.ResumeAsync(run, new ExternalReply(asked.Data.GetProperty("requestId").GetString()!, KitWorkflows.Answer(tag, "yes")), Cancellation)));
        await Eventually.BecomesTrueAsync(async () => (string?)await KitReplica.StatusAsync(replica, run) == "succeeded", "the service records the end", cancellationToken: Cancellation);
        var outputs = (string?)await RunsServer.ScalarAsync(replica.Database, "SELECT outputs::text FROM runs WHERE id = @run", ("run", run.Value));

        first[^1].Type.Should().Be(RunEventTypes.RunSuspended);
        second[0].Type.Should().Be(RunEventTypes.RunResumed);
        second[^1].Type.Should().Be(RunEventTypes.RunCompleted);
        second[^1].Data.GetProperty("outputs").EnumerateArray().Single().GetProperty("answer").GetString().Should().Be("yes");
        outputs.Should().Contain("\"answer\": \"yes\"");
    }

    [Fact]
    public async Task A_start_the_host_refuses__marks_the_run_failed__and_rests_that_are_not_ends_change_nothing()
    {
        var (replica, _, _) = await KitReplica.StartAsync();
        await using var _ = replica;
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var refused = new RunRequest(workspace, new WorkflowRef(" ", "hash", RunKind.Pipeline), KitWorkflows.Input("refused")) { Run = run };
        var observer = replica.Provider.GetRequiredService<IHostRunObserver>();

        var start = () => InAsync(workspace, () => replica.Runs.StartDetachedAsync(refused, Cancellation));
        await start.Should().ThrowAsync<ArgumentException>();
        await observer.OnRestingAsync(new HostRunState(run, workspace, HostRunStatus.Running, 0, []), Cancellation);
        await observer.OnRestingAsync(new HostRunState(RunId.New(), workspace, HostRunStatus.Completed, 0, []), Cancellation);
        var error = JsonDocument.Parse((string)(await RunsServer.ScalarAsync(replica.Database, "SELECT error::text FROM runs WHERE id = @run", ("run", run.Value)))!).RootElement;

        (await KitReplica.StatusAsync(replica, run)).Should().Be("failed");
        error.GetProperty("code").GetString().Should().Be("run.start_failed");
    }
}

[Trait("Category", "Component")]
public sealed class InProcessWorkflowHostEdgeTests
{
    [Fact]
    public async Task A_cancel_that_comes_after_the_claim__ends_the_run_before_it_executes()
    {
        var (waiting, workflows, clock) = await KitReplica.StartAsync("waiting", runsRole: false);
        await using var _ = waiting;
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "late-cancel-" + run;
        await waiting.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input(tag), HostStartMode.Detached), Cancellation);
        (await waiting.Host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Pending);
        await RunsServer.ScalarAsync(waiting.Database, "UPDATE runs SET cancel_requested = true WHERE id = @run", ("run", run.Value));

        // A replica with the runs role comes up only now, and takes the run on its first look.
        await using var taking = await RunsReplica.StartAsync(waiting.Database, clock, "taking", new ReplicaOptions { Configure = services => services.AddSingleton<IWorkflowSource>(workflows) });
        await taking.Host.SweepAsync(Cancellation);
        var events = await AllAsync(taking.Host.ObserveAsync(run, workspace, 0, Cancellation));

        events.Select(hostEvent => hostEvent.Kind).Should().Equal(HostEventKinds.RunCancelled);
        workflows.Invocations(tag, "start").Should().Be(0);
    }

    [Fact]
    public async Task A_replica_that_loses_its_lease__stops_and_stores_nothing_more()
    {
        var (replica, workflows, clock) = await KitReplica.StartAsync("losing", runsRole: false);
        await using var _ = replica;
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "lost-" + run;
        await replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Slow), KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.WaitUntilSlowStartedAsync(tag, Cancellation);
        (await replica.Host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Running);
        var stored = await RunsServer.CountAsync(replica.Database, "SELECT count(*) FROM run_events WHERE run_id = @run", ("run", run.Value));

        await RunsServer.ScalarAsync(replica.Database, "UPDATE runs SET lease_owner = 'another-replica' WHERE id = @run", ("run", run.Value));
        clock.Advance(replica.Host.LeaseDuration / 3);
        await replica.Host.IdleAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        workflows.Release(tag);

        (await RunsServer.CountAsync(replica.Database, "SELECT count(*) FROM run_events WHERE run_id = @run", ("run", run.Value))).Should().Be(stored);
        (await RunsServer.ScalarAsync(replica.Database, "SELECT lease_owner FROM runs WHERE id = @run", ("run", run.Value))).Should().Be("another-replica");
        workflows.Invocations(tag, "finish").Should().Be(0);
    }

    [Fact]
    public async Task Health__is_good_while_the_replica_runs__and_bad_once_it_is_stopped__and_a_replica_without_a_name_takes_its_machines()
    {
        var (replica, _, _) = await KitReplica.StartAsync(name: null);
        await using var _ = replica;
        var host = replica.Host;

        (await host.CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Healthy);
        host.Replica.Should().StartWith(Environment.MachineName.Length > 150 ? Environment.MachineName[..150] : Environment.MachineName);
        host.Descriptor.Id.Should().Be("workflowhost.inprocess");
        await host.DisposeAsync();

        (await host.CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Unhealthy);
        await FluentActions.Awaiting(() => host.GetStateAsync(RunId.New(), WorkspaceId.New(), Cancellation)).Should().ThrowAsync<ObjectDisposedException>();
        await host.SweepAsync(Cancellation);
    }

    [Fact]
    public async Task The_listener_and_the_recovery_service__do_nothing_when_the_built_in_host_is_not_selected()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var listener = new RunNotificationListener(services, TimeProvider.System, NullLogger<RunNotificationListener>.Instance);
        using var recovery = new RunRecoveryService(services, TimeProvider.System, NullLogger<RunRecoveryService>.Instance);

        await listener.StartAsync(Cancellation);
        await recovery.StartAsync(Cancellation);
        await listener.Listening.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);

        listener.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        await recovery.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
    }
}

[Trait("Category", "Component")]
public sealed class CheckpointMaintenanceTests
{
    [Fact]
    public async Task The_retention_job__prunes_at_its_interval_on_a_host_with_the_runs_role__and_not_elsewhere()
    {
        // Without the runs role the replica executes nothing, so only the test writes checkpoints.
        var (replica, _, clock) = await KitReplica.StartAsync(runsRole: false);
        await using var _ = replica;
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var store = replica.Provider.GetRequiredService<Microsoft.Agents.AI.Workflows.Checkpointing.ICheckpointStore<JsonElement>>();
        await InAsync(workspace, async () =>
        {
            await replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Request), KitWorkflows.Input("retained"), HostStartMode.Detached), Cancellation);
            return 0;
        });
        await RunsServer.ScalarAsync(replica.Database, "UPDATE runs SET status = 'cancelled', host_state = 'cancelled', lease_owner = NULL WHERE id = @run", ("run", run.Value));
        await InAsync(workspace, async () =>
        {
            await store.CreateCheckpointAsync(run.ToString(), JsonSerializer.SerializeToElement(new { a = 1 }));
            return await store.CreateCheckpointAsync(run.ToString(), JsonSerializer.SerializeToElement(new { a = 2 }));
        });
        var options = new CheckpointRetentionOptions { Interval = TimeSpan.FromMinutes(5) };
        var system = replica.Provider.GetRequiredService<SystemScope>();
        var scopes = replica.Provider.GetRequiredService<IServiceScopeFactory>();
        using var elsewhere = new CheckpointRetentionJob(scopes, system, options, clock, NullLogger<CheckpointRetentionJob>.Instance);
        using var here = new CheckpointRetentionJob(scopes, system, options, clock, NullLogger<CheckpointRetentionJob>.Instance, new RoleGate(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = "runs" }).Build(), HostKind.Worker)));

        await elsewhere.StartAsync(Cancellation);
        await elsewhere.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        await here.StartAsync(Cancellation);

        // The job waits on the clock from a thread of its own, so the clock moves on until a pass has run.
        await Eventually.BecomesTrueAsync(async () => { clock.Advance(options.Interval); return await RunsServer.CountAsync(replica.Database, "SELECT count(*) FROM workflow_checkpoints WHERE run_id = @run", ("run", run.Value)) == 1; }, "the pass deletes the older checkpoint", cancellationToken: Cancellation);
        await here.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_checkpoint_in_a_format_this_version_cannot_read__is_refused()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var session = RunId.New().ToString();
        var saved = await InAsync(workspace, async () => await harness.Store.CreateCheckpointAsync(session, JsonSerializer.SerializeToElement(new { a = 1 })));
        await RunsServer.ScalarAsync(harness.Database, "UPDATE workflow_checkpoints SET envelope = jsonb_set(envelope, '{format}', '\"protobuf\"')");

        var read = () => InAsync(workspace, async () => await harness.Store.RetrieveCheckpointAsync(session, saved));

        (await read.Should().ThrowAsync<CheckpointFormatException>().WithMessage("*protobuf*")).Which.Code.Should().Be(CheckpointFormatException.UnsupportedCode);
        new CheckpointTooLargeException().Message.Should().Contain("larger");
        new CheckpointTooLargeException("m", new InvalidOperationException()).InnerException.Should().BeOfType<InvalidOperationException>();
        RunStatus.Expired.Should().NotBe(RunStatus.Queued);
    }
}
