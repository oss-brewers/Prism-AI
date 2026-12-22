using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

/// <summary>
/// The dead letters of the PostgreSQL queue for the administration console (WP-9.2, NFR-AVAIL-009): the list shows each
/// job set aside with its error and what it was about, a re-drive puts it back once, a discard removes it.
/// </summary>
[Trait("Category", "Component")]
public sealed class DeadLetterTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase _database = null!;
    private PostgresJobQueue _queue = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(Cancellation);
        _queue = new PostgresJobQueue(_database, _time);
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task List__shows_each_dead_letter_newest_first_with_its_error_job_and_attempts__by_queue_and_page()
    {
        var workspace = WorkspaceId.New();
        await DeadAsync(Job("ingestion", "first", workspace), "Gave up after 3 attempt(s): the parser crashed");
        _time.Advance(TimeSpan.FromMinutes(1));
        await DeadAsync(Job("ingestion", "second", workspace), "No handler is registered for the job type 'tests.unknown'.");
        await DeadAsync(Job("memory", "third", null), "The model was not found.");

        var all = await _queue.ListDeadLettersAsync(null, null, 10, Cancellation);
        var ingestion = await _queue.ListDeadLettersAsync("ingestion", null, 1, Cancellation);
        var next = await _queue.ListDeadLettersAsync("ingestion", ingestion[^1].Id, 1, Cancellation);

        all.Select(letter => letter.Job.JobId).Should().Equal("third", "second", "first");
        all[2].Should().BeEquivalentTo(new
        {
            Attempts = 1,
            Reason = "Gave up after 3 attempt(s): the parser crashed",
            EnqueuedAt = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero),
            DeadAt = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero),
        });
        all[2].Job.Should().BeEquivalentTo(Job("ingestion", "first", workspace));
        ingestion.Select(letter => letter.Job.JobId).Should().Equal("second");
        next.Select(letter => letter.Job.JobId).Should().Equal("first");
        (await _queue.ListDeadLettersAsync(null, "not-a-number", 10, Cancellation)).Should().HaveCount(3, "a cursor that is not one of the queue's starts at the newest");
    }

    [Fact]
    public async Task Redrive__puts_the_job_back_once_with_its_attempts_reset__and_a_second_redrive_finds_nothing()
    {
        var id = await DeadAsync(Job("ingestion", "again", null), "Gave up");

        var first = await _queue.RedriveAsync(id, Cancellation);
        var second = await _queue.RedriveAsync(id, Cancellation);

        first.Should().BeEquivalentTo(Job("ingestion", "again", null));
        second.Should().BeNull();
        (await _queue.ListDeadLettersAsync(null, null, 10, Cancellation)).Should().BeEmpty();
        (await _queue.GetStatsAsync("ingestion", Cancellation)).Should().BeEquivalentTo(new { Ready = 1, Leased = 0, DeadLettered = 0 });
        var leased = await _queue.LeaseAsync(new LeaseRequest("ingestion", 5, TimeSpan.FromMinutes(1)), Cancellation);
        leased.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Attempt = 1 }, "a re-driven job has its attempts again");
        leased[0].Job.JobId.Should().Be("again");
        (await _queue.RedriveAsync("12345", Cancellation)).Should().BeNull();
        (await _queue.RedriveAsync("x", Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task Discard__removes_the_dead_letter_for_good()
    {
        var id = await DeadAsync(Job("ingestion", "gone", null), "Gave up");
        var kept = await DeadAsync(Job("ingestion", "kept", null), "Gave up");

        (await _queue.DiscardAsync(id, Cancellation)).Should().BeTrue();
        (await _queue.DiscardAsync(id, Cancellation)).Should().BeFalse();
        (await _queue.DiscardAsync("x", Cancellation)).Should().BeFalse();

        (await _queue.ListDeadLettersAsync(null, null, 10, Cancellation)).Select(letter => letter.Id).Should().Equal(kept);
        (await _queue.GetStatsAsync("ingestion", Cancellation)).Should().BeEquivalentTo(new { Ready = 0, DeadLettered = 1 });
    }

    [Fact]
    public async Task List__a_letter_whose_payload_is_not_a_job_envelope__is_listed_as_unreadable__and_the_others_as_before()
    {
        // Found by the chaos suite of WP-9.9: one such letter made the administration list answer 500.
        var workspace = WorkspaceId.New();
        await DeadAsync(Job("ingestion", "readable", workspace), "Gave up");
        await _database.ExecuteAsync(
            """
            INSERT INTO job_dead_letters (id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, reason, enqueued_at, dead_at)
            VALUES (1000000, 'ingestion', 'odd', 'ingestion.run', '{"run": "not-a-run"}'::jsonb, @workspace, NULL, 0, 2, 'Gave up', @now, @now),
                   (1000001, 'ingestion', 'odder', 'ingestion.run', '"just text"'::jsonb, NULL, NULL, 0, 1, 'Gave up', @now, @now)
            """,
            Cancellation,
            ("workspace", workspace.Value),
            ("now", _time.GetUtcNow()));

        var letters = await _queue.ListDeadLettersAsync("ingestion", null, 10, Cancellation);
        var redriven = await _queue.RedriveAsync("1000001", Cancellation);

        letters.Select(letter => (letter.Job.JobId, letter.PayloadUnreadable)).Should().Equal(("odder", true), ("odd", true), ("readable", false));
        letters[1].Job.Should().BeEquivalentTo(new { Queue = "ingestion", JobType = "ingestion.run", Workspace = (WorkspaceId?)workspace });
        letters[1].Attempts.Should().Be(2);
        redriven.Should().BeEquivalentTo(new { JobId = "odder", Queue = "ingestion", JobType = "ingestion.run" }, "a re-drive does not fail on the payload either");
    }

    [Fact]
    public async Task Lease__a_job_whose_payload_is_not_a_job_envelope__is_set_aside_at_once__and_the_others_are_leased()
    {
        await _queue.EnqueueAsync(Job("ingestion", "good", null), null, Cancellation);
        await _database.ExecuteAsync(
            """
            INSERT INTO jobs (queue, job_id, job_type, payload, status, available_at, max_attempts, enqueued_at)
            VALUES ('ingestion', 'bad', 'ingestion.run', '{"run": "not-a-run"}'::jsonb, 'ready', @now, 5, @now)
            """,
            Cancellation,
            ("now", _time.GetUtcNow()));

        var leased = await _queue.LeaseAsync(new LeaseRequest("ingestion", 5, TimeSpan.FromMinutes(1)), Cancellation);
        var letters = await _queue.ListDeadLettersAsync("ingestion", null, 10, Cancellation);

        leased.Should().ContainSingle().Which.Job.JobId.Should().Be("good");
        letters.Should().ContainSingle().Which.Should().BeEquivalentTo(new { PayloadUnreadable = true, Attempts = 1 });
        letters[0].Reason.Should().StartWith(PostgresJobQueue.UnreadableReason);
        letters[0].Job.JobId.Should().Be("bad");
        (await _queue.GetStatsAsync("ingestion", Cancellation)).Should().BeEquivalentTo(new { Ready = 0, Leased = 1, DeadLettered = 1 });
    }

    private static JobEnvelope Job(string queue, string id, WorkspaceId? workspace) => new()
    {
        JobId = id,
        Queue = queue,
        JobType = "tests.job",
        Workspace = workspace,
        FairShareKey = workspace?.ToString(),
        Routing = new Dictionary<string, string> { ["document"] = $"doc-{id}" },
    };

    // Enqueues the job, leases it and sets it aside; the id of its dead letter.
    private async Task<string> DeadAsync(JobEnvelope job, string reason)
    {
        await _queue.EnqueueAsync(job, null, Cancellation);
        var leased = await _queue.LeaseAsync(new LeaseRequest(job.Queue, 1, TimeSpan.FromMinutes(1)) { FairShareKey = job.FairShareKey }, Cancellation);
        await _queue.DeadLetterAsync(leased.Single().Token, reason, Cancellation);
        return (await _queue.ListDeadLettersAsync(job.Queue, null, 1, Cancellation)).Single().Id;
    }
}
