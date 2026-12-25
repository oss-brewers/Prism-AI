using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T0.6: leases are exclusive, renewable by their holder, and taken over when they run out.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LeaseTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_lease_is_held_by_one_holder_until_it_runs_out_or_is_released()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
        var leases = new PostgreSqlLeaseStore(db.Source, time);
        var ct = TestContext.Current.CancellationToken;

        (await leases.TryAcquireAsync("schedule-dispatch", "a", TimeSpan.FromSeconds(45), ct)).Should().BeTrue();
        (await leases.TryAcquireAsync("schedule-dispatch", "b", TimeSpan.FromSeconds(45), ct)).Should().BeFalse();
        (await leases.TryAcquireAsync("schedule-dispatch", "a", TimeSpan.FromSeconds(45), ct)).Should().BeTrue("the holder renews");

        time.Advance(TimeSpan.FromSeconds(46));
        (await leases.TryAcquireAsync("schedule-dispatch", "b", TimeSpan.FromSeconds(45), ct)).Should().BeTrue("a lease that ran out is taken over");
        (await leases.TryAcquireAsync("schedule-dispatch", "a", TimeSpan.FromSeconds(45), ct)).Should().BeFalse();

        await leases.ReleaseAsync("schedule-dispatch", "a", ct);
        (await leases.TryAcquireAsync("schedule-dispatch", "a", TimeSpan.FromSeconds(45), ct)).Should().BeFalse("only its holder releases a lease");
        await leases.ReleaseAsync("schedule-dispatch", "b", ct);
        (await leases.TryAcquireAsync("schedule-dispatch", "a", TimeSpan.FromSeconds(45), ct)).Should().BeTrue();
    }
}

/// <summary>T0.6: the job queue's fencing, expiry, retries and fairness across workspaces.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class JobQueueTests(PostgreSqlFixture postgres)
{
    private static readonly JsonElement Payload = JsonElement.Parse("""{"n":1}""");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));

    private static async Task EnqueueAsync(IJobQueue queue, string workspace, int count, FakeTimeProvider time)
    {
        using var scope = WorkspaceScope.Begin(new WorkspaceId(workspace));
        for (var i = 0; i < count; i++)
        {
            await queue.EnqueueAsync(new JobRequest("mail", "invite", Payload), TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromMilliseconds(10));
        }
    }

    [Fact]
    public async Task A_job_is_leased_once_and_completed_only_by_its_worker()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var queue = new PostgreSqlJobQueue(db.Source, _time);
        var ct = TestContext.Current.CancellationToken;
        await EnqueueAsync(queue, "acme", 1, _time);

        var leased = await queue.LeaseAsync("mail", "w1", 10, TimeSpan.FromMinutes(1), ct);
        leased.Should().ContainSingle().Which.Workspace.Should().Be("acme");
        (await queue.LeaseAsync("mail", "w2", 10, TimeSpan.FromMinutes(1), ct)).Should().BeEmpty();
        (await queue.CompleteAsync(leased[0].Id, "w2", ct)).Should().BeFalse();
        (await queue.CompleteAsync(leased[0].Id, "w1", ct)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(5));
        (await queue.LeaseAsync("mail", "w2", 10, TimeSpan.FromMinutes(1), ct)).Should().BeEmpty("a completed job is never leased again");
    }

    [Fact]
    public async Task A_lease_that_runs_out_is_taken_over_and_the_first_worker_is_fenced_off()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var queue = new PostgreSqlJobQueue(db.Source, _time);
        var ct = TestContext.Current.CancellationToken;
        await EnqueueAsync(queue, "acme", 1, _time);

        var first = (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromSeconds(30), ct)).Single();
        _time.Advance(TimeSpan.FromSeconds(31));
        var second = (await queue.LeaseAsync("mail", "w2", 1, TimeSpan.FromSeconds(30), ct)).Single();
        second.Id.Should().Be(first.Id);
        second.Attempts.Should().Be(2);
        (await queue.RenewAsync(first.Id, "w1", TimeSpan.FromSeconds(30), ct)).Should().BeFalse();
        (await queue.CompleteAsync(first.Id, "w1", ct)).Should().BeFalse();
        (await queue.CompleteAsync(second.Id, "w2", ct)).Should().BeTrue();
    }

    [Fact]
    public async Task Leasing_takes_one_job_of_each_workspace_before_a_second_of_any()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var queue = new PostgreSqlJobQueue(db.Source, _time);
        await EnqueueAsync(queue, "acme", 5, _time);
        await EnqueueAsync(queue, "globex", 1, _time);
        await EnqueueAsync(queue, "initech", 1, _time);

        var leased = await queue.LeaseAsync("mail", "w1", 3, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        leased.Select(j => j.Workspace).Should().BeEquivalentTo(["acme", "globex", "initech"]);
    }

    [Fact]
    public async Task A_failed_job_is_retried_later_or_kept_as_dead()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var queue = new PostgreSqlJobQueue(db.Source, _time);
        var ct = TestContext.Current.CancellationToken;
        await EnqueueAsync(queue, "acme", 1, _time);

        var job = (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromMinutes(1), ct)).Single();
        (await queue.FailAsync(job.Id, "w1", _time.GetUtcNow().AddSeconds(30), ct)).Should().BeTrue();
        (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromMinutes(1), ct)).Should().BeEmpty("not before its retry time");
        _time.Advance(TimeSpan.FromSeconds(31));
        job = (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromMinutes(1), ct)).Single();
        (await queue.FailAsync(job.Id, "w1", retryAt: null, ct)).Should().BeTrue();
        _time.Advance(TimeSpan.FromHours(1));
        (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromMinutes(1), ct)).Should().BeEmpty("a dead job stays for an operator");
    }

    [Fact]
    public async Task A_workspace_does_not_see_another_workspaces_jobs()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var queue = new PostgreSqlJobQueue(db.Source, _time);
        await EnqueueAsync(queue, "acme", 2, _time);
        using var scope = WorkspaceScope.Begin(new WorkspaceId("globex"));
        await using var tx = await db.Source.BeginAsync(TestContext.Current.CancellationToken);
        await using var count = tx.Command("SELECT count(*) FROM prism_studio.jobs");
        ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be(0);
    }
}
