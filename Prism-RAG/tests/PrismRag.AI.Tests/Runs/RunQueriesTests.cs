using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using static PrismRag.AI.Tests.Runs.RunsTesting;
using Run = PrismRag.AI.Runs.Run;
using RunStatus = PrismRag.AI.Runs.RunStatus;

namespace PrismRag.AI.Tests.Runs;

/// <summary>
/// The queries over the runs table on PostgreSQL: the list of a definition's runs with its filters and its page, the
/// count of active runs a quota measures, and the purge of finished runs the retention jobs call (FR-AGT-050). The runs
/// are written straight to the table; no host executes them.
/// </summary>
[Trait("Category", "Component")]
public sealed class RunQueriesTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_list__holds_the_runs_of_one_definition__newest_first__and_one_more_than_the_page()
    {
        await using var replica = await StartAsync();
        var workspace = WorkspaceId.New();
        var runs = Enumerable.Range(0, 4).Select(minute => Make(workspace, _t0.AddMinutes(minute))).ToList();
        var otherDefinition = Make(workspace, _t0.AddMinutes(5), definition: "other");
        var otherKind = Make(workspace, _t0.AddMinutes(6), kind: RunKind.Pipeline);
        await SeedAsync(replica, workspace, [.. runs, otherDefinition, otherKind]);

        var all = await ListAsync(replica, workspace, new RunFilter(RunKind.Agent, "assistant"), offset: 0, limit: 10);
        var page = await ListAsync(replica, workspace, new RunFilter(RunKind.Agent, "assistant"), offset: 1, limit: 1);

        all.Select(run => run.Id).Should().Equal(runs.Select(run => run.Id).Reverse());
        page.Select(run => run.Id).Should().Equal(runs[2].Id, runs[1].Id);
    }

    [Fact]
    public async Task The_list__can_be_narrowed_to_a_status__a_session__several_sessions_and_a_period()
    {
        await using var replica = await StartAsync();
        var workspace = WorkspaceId.New();
        var (first, second) = (new Guid("00000000-0000-0000-0000-00000000000a"), new Guid("00000000-0000-0000-0000-00000000000b"));
        var early = Make(workspace, _t0, session: first);
        var failed = Make(workspace, _t0.AddMinutes(1), session: second, rest: RunStatus.Failed);
        var lone = Make(workspace, _t0.AddMinutes(2));
        var late = Make(workspace, _t0.AddMinutes(3), session: first);
        await SeedAsync(replica, workspace, [early, failed, lone, late]);
        var filter = new RunFilter(RunKind.Agent, "assistant");

        (await ListAsync(replica, workspace, filter with { Status = RunStatus.Failed })).Select(run => run.Id).Should().Equal(failed.Id);
        (await ListAsync(replica, workspace, filter with { Session = first })).Select(run => run.Id).Should().Equal(late.Id, early.Id);
        (await ListAsync(replica, workspace, filter with { Sessions = [second, first] })).Select(run => run.Id).Should().Equal(late.Id, failed.Id, early.Id);
        (await ListAsync(replica, workspace, filter with { From = _t0.AddMinutes(1), To = _t0.AddMinutes(3) })).Select(run => run.Id)
            .Should().Equal([lone.Id, failed.Id], "the period takes in its start and leaves out its end");
    }

    [Fact]
    public async Task The_active_runs__are_those_queued_or_running__without_their_children()
    {
        await using var replica = await StartAsync();
        var workspace = WorkspaceId.New();
        var running = Make(workspace, _t0);
        var queued = Make(workspace, _t0, interactive: false);
        var child = Make(workspace, _t0, parent: running.Id);
        var suspended = Make(workspace, _t0, rest: RunStatus.Suspended);
        var succeeded = Make(workspace, _t0, rest: RunStatus.Succeeded);
        var elsewhere = Make(WorkspaceId.New(), _t0);
        await SeedAsync(replica, workspace, [running, queued, child, suspended, succeeded]);
        await SeedAsync(replica, elsewhere.WorkspaceId, [elsewhere]);

        var count = await InAsync(workspace, async () =>
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IRunQueries>().CountActiveAsync(Cancellation);
        });

        count.Should().Be(2);
    }

    [Fact]
    public async Task A_purge_of_a_workspace__deletes_its_oldest_finished_runs_of_the_kind_before_the_cutoff__with_their_children_and_events()
    {
        await using var replica = await StartAsync();
        var workspace = WorkspaceId.New();
        var oldest = Make(workspace, _t0, rest: RunStatus.Succeeded, finished: _t0.AddMinutes(1));
        var child = Make(workspace, _t0, parent: oldest.Id, rest: RunStatus.Succeeded, finished: _t0.AddMinutes(1));
        var older = Make(workspace, _t0, rest: RunStatus.Failed, finished: _t0.AddMinutes(2));
        var old = Make(workspace, _t0, rest: RunStatus.Cancelled, finished: _t0.AddMinutes(3));
        var atCutoff = Make(workspace, _t0, rest: RunStatus.Expired, finished: _t0.AddMinutes(10));
        var running = Make(workspace, _t0);
        var pipeline = Make(workspace, _t0, kind: RunKind.Pipeline, rest: RunStatus.Succeeded, finished: _t0.AddMinutes(1));
        var elsewhere = Make(WorkspaceId.New(), _t0, rest: RunStatus.Succeeded, finished: _t0.AddMinutes(1));
        await SeedAsync(replica, workspace, [oldest, child, older, old, atCutoff, running, pipeline]);
        await SeedAsync(replica, elsewhere.WorkspaceId, [elsewhere]);
        await InAsync(workspace, async () =>
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            context.RunEvents.Add(new RunEventRow { WorkspaceId = workspace, RunId = child.Id, Seq = 1, Type = "custom", At = _t0 });
            return await context.SaveChangesAsync(Cancellation);
        });

        var first = await PurgeAsync(replica, workspace, _t0.AddMinutes(10), limit: 2);
        var second = await PurgeAsync(replica, workspace, _t0.AddMinutes(10), limit: 2);
        var third = await PurgeAsync(replica, workspace, _t0.AddMinutes(10), limit: 2);

        first.Should().Equal(oldest.Id, older.Id);
        second.Should().Equal(old.Id);
        third.Should().BeEmpty();
        (await RemainingAsync(replica)).Should().BeEquivalentTo([atCutoff.Id.Value, running.Id.Value, pipeline.Id.Value, elsewhere.Id.Value]);
        (await RunsServer.CountAsync(replica.Database, "SELECT count(*) FROM run_events WHERE run_id = @run", ("run", child.Id.Value))).Should().Be(0);
    }

    [Fact]
    public async Task A_purge_across_workspaces__deletes_the_finished_runs_of_every_workspace()
    {
        await using var replica = await StartAsync();
        var (one, two) = (WorkspaceId.New(), WorkspaceId.New());
        var first = Make(one, _t0, rest: RunStatus.Succeeded, finished: _t0.AddMinutes(1));
        var second = Make(two, _t0, rest: RunStatus.Failed, finished: _t0.AddMinutes(2));
        var kept = Make(two, _t0, rest: RunStatus.Failed, finished: _t0.AddMinutes(20));
        await SeedAsync(replica, one, [first]);
        await SeedAsync(replica, two, [second, kept]);

        IReadOnlyList<RunId> deleted;
        using (replica.Provider.GetRequiredService<SystemScope>().Begin("test: run retention across workspaces"))
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            deleted = await scope.ServiceProvider.GetRequiredService<IRunQueries>().DeleteFinishedAsync(RunKind.Agent, _t0.AddMinutes(10), 10, Cancellation);
        }

        deleted.Should().Equal(first.Id, second.Id);
        (await RemainingAsync(replica)).Should().BeEquivalentTo([kept.Id.Value]);
    }

    private static async Task<RunsReplica> StartAsync() =>
        await RunsReplica.StartAsync(await RunsServer.CreateDatabaseAsync(Cancellation), new FakeTimeProvider(_t0), "queries");

    private static Run Make(WorkspaceId workspace, DateTimeOffset created, RunKind kind = RunKind.Agent, string definition = "assistant", Guid? session = null, RunId? parent = null, bool interactive = true, RunStatus? rest = null, DateTimeOffset? finished = null)
    {
        var request = new RunRequest(workspace, new WorkflowRef(definition, "hash-1", kind), JsonSerializer.SerializeToElement(new { question = "q" })) { Session = session, ParentRun = parent };
        var run = Run.Create(RunId.New(), request, interactive, created);
        if (rest is { } status)
        {
            run.Rest(status, outputs: null, error: null, stepCount: 1, finished ?? created);
        }

        return run;
    }

    private static Task<int> SeedAsync(RunsReplica replica, WorkspaceId workspace, IReadOnlyList<Run> runs) =>
        InAsync(workspace, async () =>
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            context.Runs.AddRange(runs);
            return await context.SaveChangesAsync(Cancellation);
        });

    private static Task<IReadOnlyList<RunSummary>> ListAsync(RunsReplica replica, WorkspaceId workspace, RunFilter filter, int offset = 0, int limit = 50) =>
        InAsync(workspace, async () =>
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IRunQueries>().ListAsync(filter, offset, limit, Cancellation);
        });

    private static Task<IReadOnlyList<RunId>> PurgeAsync(RunsReplica replica, WorkspaceId workspace, DateTimeOffset before, int limit) =>
        InAsync(workspace, async () =>
        {
            await using var scope = replica.Provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IRunQueries>().DeleteFinishedOfWorkspaceAsync(RunKind.Agent, before, limit, Cancellation);
        });

    private static async Task<List<Guid>> RemainingAsync(RunsReplica replica)
    {
        var ids = (string?)await RunsServer.ScalarAsync(replica.Database, "SELECT string_agg(id::text, ',') FROM runs");
        return ids is null ? [] : [.. ids.Split(',').Select(Guid.Parse)];
    }
}
