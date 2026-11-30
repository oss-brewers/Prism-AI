using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;
using static PrismRag.AI.Tests.Runs.RunsTesting;

namespace PrismRag.AI.Tests.Runs;

/// <summary>The checkpoint store on a database of its own, with the run services registered as a host has them.</summary>
internal sealed class CheckpointHarness : IAsyncDisposable
{
    private CheckpointHarness(RunsReplica replica, FakeTimeProvider clock)
    {
        Replica = replica;
        Clock = clock;
    }

    public RunsReplica Replica { get; }

    public FakeTimeProvider Clock { get; }

    public string Database => Replica.Database;

    public ICheckpointStore<JsonElement> Store => Replica.Provider.GetRequiredService<ICheckpointStore<JsonElement>>();

    public static async Task<CheckpointHarness> CreateAsync(CheckpointStoreOptions? options = null)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        // Without the runs role, a detached start only writes the run row; nothing executes it.
        var replica = await RunsReplica.StartAsync(database, clock, "checkpoints", new ReplicaOptions
        {
            RunsRole = false,
            Configure = services =>
            {
                services.AddSingleton<IWorkflowSource>(new KitWorkflows());
                if (options is not null)
                {
                    services.AddSingleton(options);
                }
            },
        });
        return new CheckpointHarness(replica, clock);
    }

    public ValueTask DisposeAsync() => Replica.DisposeAsync();
}

[Trait("Category", "Integration")]
public sealed class PostgresCheckpointStoreTests
{
    private static readonly JsonElement _value = JsonSerializer.SerializeToElement(new { step = 3, handle = "blob://stage/parsed.json.zst", text = "é" });

    [Fact]
    public async Task A_checkpoint__round_trips()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var session = RunId.New().ToString();

        var read = await InAsync(workspace, async () =>
        {
            var saved = await harness.Store.CreateCheckpointAsync(session, _value);
            saved.SessionId.Should().Be(session);
            return await harness.Store.RetrieveCheckpointAsync(session, saved);
        });

        read.GetRawText().Should().Be(_value.GetRawText());
    }

    [Fact]
    public async Task The_index__lists_a_runs_checkpoints_in_order__and_those_of_a_parent()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var session = RunId.New().ToString();
        var other = RunId.New().ToString();

        var (first, second, all, children, none) = await InAsync(workspace, async () =>
        {
            var first = await harness.Store.CreateCheckpointAsync(session, _value);
            harness.Clock.Advance(TimeSpan.FromSeconds(1));
            var second = await harness.Store.CreateCheckpointAsync(session, _value, first);
            await harness.Store.CreateCheckpointAsync(other, _value);
            return (first, second,
                (await harness.Store.RetrieveIndexAsync(session)).ToList(),
                (await harness.Store.RetrieveIndexAsync(session, first)).ToList(),
                (await harness.Store.RetrieveIndexAsync(session, new CheckpointInfo(session, "not-an-id"))).ToList());
        });

        all.Select(info => info.CheckpointId).Should().Equal(first.CheckpointId, second.CheckpointId);
        children.Should().ContainSingle().Which.CheckpointId.Should().Be(second.CheckpointId);
        none.Should().BeEmpty();
        (await InAsync(workspace, async () => await PostgresCheckpointStore.LatestAsync(harness.Store, RunId.Parse(session), Cancellation)))!.CheckpointId.Should().Be(second.CheckpointId);
    }

    [Fact]
    public async Task The_envelope__says_the_format_the_framework_version_the_definition_hash_and_the_compression()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        await InAsync(workspace, async () =>
        {
            await harness.Replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("envelope"), HostStartMode.Detached), Cancellation);
            return await harness.Store.CreateCheckpointAsync(run.ToString(), _value);
        });

        var envelope = JsonDocument.Parse((string)(await RunsServer.ScalarAsync(harness.Database, "SELECT envelope::text FROM workflow_checkpoints WHERE run_id = @run ORDER BY created_at DESC LIMIT 1", ("run", run.Value)))!).RootElement;

        envelope.GetProperty("format").GetString().Should().Be("json");
        envelope.GetProperty("frameworkVersion").GetString().Should().Be(PostgresCheckpointStore.FrameworkVersion).And.NotBe("unknown");
        envelope.GetProperty("definitionHash").GetString().Should().Be(KitWorkflows.Ref(KitWorkflows.Linear).VersionHash);
        envelope.GetProperty("compressed").GetBoolean().Should().BeTrue();
        (await RunsServer.CountAsync(harness.Database, "SELECT length(payload) FROM workflow_checkpoints WHERE run_id = @run LIMIT 1", ("run", run.Value))).Should().BeLessThan(_value.GetRawText().Length * 2);
    }

    [Fact]
    public async Task A_payload_above_the_cap__is_refused_with_guidance__and_an_uncompressed_one_is_read_back()
    {
        await using var harness = await CheckpointHarness.CreateAsync(new CheckpointStoreOptions { MaximumPayloadBytes = 64, Compress = false });
        var workspace = WorkspaceId.New();
        var session = RunId.New().ToString();
        var large = JsonSerializer.SerializeToElement(new { text = new string('x', 500) });
        var small = JsonSerializer.SerializeToElement(new { n = 1 });

        var act = () => InAsync(workspace, async () => await harness.Store.CreateCheckpointAsync(session, large));
        var read = await InAsync(workspace, async () => await harness.Store.RetrieveCheckpointAsync(session, await harness.Store.CreateCheckpointAsync(session, small)));

        (await act.Should().ThrowAsync<CheckpointTooLargeException>()).WithMessage("*more than the 64 bytes*handle*");
        read.GetProperty("n").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_checkpoint__is_its_workspaces_only()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var mine = WorkspaceId.New();
        var session = RunId.New().ToString();
        var saved = await InAsync(mine, async () => await harness.Store.CreateCheckpointAsync(session, _value));

        var elsewhere = () => InAsync(WorkspaceId.New(), async () => await harness.Store.RetrieveCheckpointAsync(session, saved));
        var index = await InAsync(WorkspaceId.New(), async () => (await harness.Store.RetrieveIndexAsync(session)).ToList());
        var outside = async () => await harness.Store.CreateCheckpointAsync(session, _value);

        await elsewhere.Should().ThrowAsync<KeyNotFoundException>();
        index.Should().BeEmpty();
        await outside.Should().ThrowAsync<InvalidOperationException>().WithMessage("*workspace scope*");
    }

    [Fact]
    public async Task A_session_that_is_not_a_run__and_a_key_that_is_not_a_checkpoint__are_refused()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();

        var notRun = () => InAsync(workspace, async () => await harness.Store.CreateCheckpointAsync("session", _value));
        var notKey = () => InAsync(workspace, async () => await harness.Store.RetrieveCheckpointAsync(RunId.New().ToString(), new CheckpointInfo("x", "not-a-guid")));

        await notRun.Should().ThrowAsync<ArgumentException>().WithMessage("*run id*");
        await notKey.Should().ThrowAsync<KeyNotFoundException>();
    }
}

[Trait("Category", "Integration")]
public sealed class PostgresCheckpointStoreFrameworkTests
{
    [Fact]
    public async Task A_real_workflow__checkpoints_each_superstep_and_resumes_from_the_stored_checkpoint()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "framework-" + run;
        var first = new KitWorkflows();

        var (checkpoint, count) = await InAsync(workspace, async () =>
        {
            CheckpointInfo? last = null;
            var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(harness.Store));
            await using (var streaming = await environment.RunStreamingAsync(await first.BuildAsync(KitWorkflows.Ref(KitWorkflows.Request), run, workspace, Cancellation), KitWorkflows.Input(tag), run.ToString(), Cancellation))
            {
                await foreach (var workflowEvent in streaming.WatchStreamAsync(blockOnPendingRequest: false, Cancellation))
                {
                    last = workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved } ? saved : last;
                }
            }

            return (last!, (await harness.Store.RetrieveIndexAsync(run.ToString())).Count());
        });

        var second = new KitWorkflows();
        var outputs = await InAsync(workspace, async () =>
        {
            var found = new List<JsonElement>();
            var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(harness.Store));
            await using var resumed = await environment.ResumeStreamingAsync(await second.BuildAsync(KitWorkflows.Ref(KitWorkflows.Request), run, workspace, Cancellation), checkpoint, Cancellation);
            await foreach (var workflowEvent in resumed.WatchStreamAsync(Cancellation))
            {
                if (workflowEvent is RequestInfoEvent request)
                {
                    await resumed.SendResponseAsync(request.Request.CreateResponse(KitWorkflows.Answer(tag, "yes")));
                }
                else if (workflowEvent is WorkflowOutputEvent output)
                {
                    found.Add(output.As<JsonElement>());
                }
            }

            return found;
        });

        count.Should().BePositive();
        outputs.Should().ContainSingle().Which.GetProperty("answer").GetString().Should().Be("yes");
        second.Invocations(tag, "start").Should().Be(0, "the resumed run does not repeat the superstep before the checkpoint");
        second.Invocations(tag, "finish").Should().Be(1);
    }
}

[Trait("Category", "Component")]
public sealed class CheckpointRetentionTests
{
    [Fact]
    public async Task A_finished_run__keeps_only_its_latest_checkpoint__and_an_active_one_keeps_them_all()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var finished = RunId.New();
        var active = RunId.New();
        var kept = await InAsync(workspace, async () =>
        {
            foreach (var run in new[] { finished, active })
            {
                await harness.Replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("retention"), HostStartMode.Detached), Cancellation);
            }

            CheckpointInfo? last = null;
            for (var index = 0; index < 3; index++)
            {
                harness.Clock.Advance(TimeSpan.FromSeconds(1));
                last = await harness.Store.CreateCheckpointAsync(finished.ToString(), JsonSerializer.SerializeToElement(new { index }), last);
                await harness.Store.CreateCheckpointAsync(active.ToString(), JsonSerializer.SerializeToElement(new { index }));
            }

            return last!;
        });
        await RunsServer.ScalarAsync(harness.Database, "UPDATE runs SET status = 'succeeded' WHERE id = @run", ("run", finished.Value));

        var deleted = await harness.Replica.Provider.GetRequiredService<CheckpointRetentionJob>().PruneAsync(Cancellation);
        var again = await harness.Replica.Provider.GetRequiredService<CheckpointRetentionJob>().PruneAsync(Cancellation);

        deleted.Should().Be(2);
        again.Should().Be(0);
        (await RunsServer.ScalarAsync(harness.Database, "SELECT checkpoint_id::text FROM workflow_checkpoints WHERE run_id = @run", ("run", finished.Value))).Should().Be(kept.CheckpointId);
        (await RunsServer.CountAsync(harness.Database, "SELECT count(*) FROM workflow_checkpoints WHERE run_id = @run", ("run", active.Value))).Should().Be(3);
    }
}
