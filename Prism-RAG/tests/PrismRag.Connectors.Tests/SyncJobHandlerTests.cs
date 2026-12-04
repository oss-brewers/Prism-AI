using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Domain;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Jobs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The sync of a link against the fake source (design document 05, section 14.1; FR-CON-005, 006, 009): the initial load,
/// unchanged items skipped without fetching, a changed item updating its document, a deletion removing it, a run that
/// stops between batches resumed without duplicates, a source that asks to wait, auto-parse, and one run at a time.
/// </summary>
[Trait("Category", "Component")]
public sealed class SyncJobHandlerTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    private static Func<JsonElement, int> Counter(string name) => run => run.GetProperty("counters").GetProperty(name).GetInt32();

    [Fact]
    public async Task An_initial_load__creates_a_document_per_item__with_its_source_address_and_metadata()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 3);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });

        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var runs = await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var documents = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        var (_, links) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links");

        var run = runs.EnumerateArray().Should().ContainSingle().Subject;
        (run.GetProperty("status").GetString(), run.GetProperty("kind").GetString(), Counter("added")(run)).Should().Be(("succeeded", "sync", 3));
        documents.Select(document => document.GetProperty("name").GetString()).Should().BeEquivalentTo(ids.Select(id => $"{id}.txt"));
        documents.Should().OnlyContain(document => document.GetProperty("metadata").GetProperty("author").GetString() == "fake");
        documents.Should().OnlyContain(document => document.GetProperty("metadata").GetProperty("source_path").GetString() == "/items");
        var first = documents.First(document => document.GetProperty("name").GetString() == $"{ids[0]}.txt").GetProperty("id").GetString()!;
        (await host.ScalarAsync($"SELECT source_url FROM documents WHERE name = '{ids[0]}.txt'")).Should().Be($"https://fake.example/items/{Uri.EscapeDataString(ids[0])}");
        first.Should().NotBeNullOrEmpty();
        var linked = links.EnumerateArray().Should().ContainSingle().Subject;
        (linked.GetProperty("items").GetInt32(), linked.TryGetProperty("lastSyncAt", out var last) && last.ValueKind == JsonValueKind.String).Should().Be((3, true));
    }

    [Fact]
    public async Task Unchanged_items__are_skipped_without_fetching__a_changed_one_updates_its_document__and_a_deleted_one_removes_it()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 3);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);

        // A source without a cursor lists everything on each sync: the fingerprints tell what changed.
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental = false });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var before = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        var fetches = host.Source.Fetches;

        var (requested, receipt) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var unchanged = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];

        requested.Should().Be(HttpStatusCode.Accepted, receipt.ToString());
        (receipt.GetProperty("kind").GetString(), receipt.GetProperty("queued").GetBoolean()).Should().Be(("sync", true));
        (Counter("skipped")(unchanged), Counter("added")(unchanged), Counter("updated")(unchanged)).Should().Be((3, 0, 0));
        host.Source.Fetches.Should().Be(fetches, "an item whose fingerprint is the one kept is not fetched");

        host.Source.Change(ids[0], $"The content of {ids[0]}, changed at the source to be a good deal longer than it was.");
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var changed = (await ConnectorsApiHost.RunsAsync(owner, source, link, 3))[0];
        var after = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        (Counter("updated")(changed), Counter("skipped")(changed)).Should().Be((1, 2));
        after.Select(document => document.GetProperty("id").GetString()).Should().BeEquivalentTo(before.Select(document => document.GetProperty("id").GetString()), "a changed item updates the same document");
        Size(after, ids[0]).Should().BeGreaterThan(Size(before, ids[0]));

        // A source with a cursor reports deletions: the document goes with the item.
        var cursor = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var deletions = await ConnectorsApiHost.DatasetAsync(owner);
        var tracked = await ConnectorsApiHost.LinkAsync(owner, cursor, deletions);
        await ConnectorsApiHost.RunsAsync(owner, cursor, tracked, 1);
        host.Source.Delete(ids[1]);
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{cursor}/links/{tracked}:sync");
        var removed = (await ConnectorsApiHost.RunsAsync(owner, cursor, tracked, 2))[0];
        var left = await ConnectorsApiHost.DocumentsAsync(owner, deletions);

        Counter("removed")(removed).Should().Be(1);
        left.Select(document => document.GetProperty("name").GetString()).Should().BeEquivalentTo([$"{ids[0]}.txt", $"{ids[2]}.txt"]);
    }

    [Fact]
    public async Task A_run_that_stops_between_batches__resumes_from_its_checkpoint_without_making_a_document_twice()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 5);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        host.Source.FailBeforeBatch = 2;

        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var stopped = (await ConnectorsApiHost.RunsAsync(owner, source, link, 1))[0];
        var partial = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:resume");
        var resumed = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
        var documents = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        (stopped.GetProperty("status").GetString(), Counter("added")(stopped)).Should().Be(("failed", 2));
        stopped.GetProperty("error").GetString().Should().Contain("batch 2");
        partial.Should().HaveCount(2, "the first batch was committed with its checkpoint");
        (resumed.GetProperty("status").GetString(), Counter("added")(resumed)).Should().Be(("succeeded", 3));
        documents.Select(document => document.GetProperty("name").GetString()).Should().BeEquivalentTo(ids.Select(id => $"{id}.txt"));
    }

    [Fact]
    public async Task An_item_kept_before_its_document_was_made__is_made_into_that_document_by_the_next_run()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 2);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        host.Source.FailBeforeBatch = 1;
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);

        // A worker stopped after keeping the first item and before its document was saved.
        var document = DocumentId.New(IdFactory.System);
        await host.InTeamAsync(async services =>
        {
            var context = services.GetRequiredService<ConnectorsDbContext>();
            context.SourceItems.Add(new SourceItemRecord { Id = IdFactory.System.NewGuid(), WorkspaceId = WorkspaceId.Parse(host.Team), LinkId = Guid.Parse(link), ExternalId = ids[0], DocumentId = document, UpdatedAt = TimeProvider.System.GetUtcNow() });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:resume");
        var resumed = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
        var documents = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        (resumed.GetProperty("status").GetString(), Counter("updated")(resumed), Counter("added")(resumed)).Should().Be(("succeeded", 1, 1));
        documents.Should().HaveCount(2);
        documents.Should().ContainSingle(candidate => candidate.GetProperty("name").GetString() == $"{ids[0]}.txt").Which.GetProperty("id").GetString().Should().Be(document.ToString());
    }

    [Fact]
    public async Task A_source_that_asks_to_wait__pauses_the_run__which_goes_on_after_the_wait()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 2);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        host.Source.ThrottleNext = TimeSpan.FromSeconds(1);

        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var runs = await ConnectorsApiHost.RunsAsync(owner, source, link, 2);

        runs[1].GetProperty("status").GetString().Should().Be("throttled");
        runs[1].GetProperty("error").GetString().Should().Contain("wait");
        (runs[0].GetProperty("status").GetString(), Counter("added")(runs[0])).Should().Be(("succeeded", 2));
    }

    [Fact]
    public async Task With_auto_parse__the_documents_are_ingested()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 2);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });

        await ConnectorsApiHost.LinkAsync(owner, source, dataset, autoParse: true);
        var documents = await ConnectorsApiHost.WaitForAsync(owner, $"api/v1/datasets/{dataset}/documents",
            body => body.GetProperty("items").GetArrayLength() == 2 && body.GetProperty("items").EnumerateArray().All(item => item.GetProperty("status").GetString() is "succeeded" or "failed"),
            "the ingestion");

        documents.GetProperty("items").EnumerateArray().Should().OnlyContain(item => item.GetProperty("status").GetString() == "succeeded");
    }

    [Fact]
    public async Task A_link__runs_one_sync_at_a_time__and_a_paused_source_does_not_sync()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var sql = $"SELECT count(*) FROM sync_runs WHERE link_id = '{link}'";

        // A run that is still running keeps another from starting.
        var running = IdFactory.System.NewGuid();
        await host.InTeamAsync(async services =>
        {
            var context = services.GetRequiredService<ConnectorsDbContext>();
            context.SyncRuns.Add(new SyncRun { Id = running, WorkspaceId = WorkspaceId.Parse(host.Team), LinkId = Guid.Parse(link), StartedAt = TimeProvider.System.GetUtcNow() });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var whileRunning = await HandleAsync(link);
        var runsWhileRunning = await host.ScalarAsync(sql);

        // Paused, the source's sync does nothing.
        await host.ScalarAsync($"DELETE FROM sync_runs WHERE id = '{running}'");
        var (paused, pausedSource) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}:pause");
        var whilePaused = await HandleAsync(link);
        var runsWhilePaused = await host.ScalarAsync(sql);
        var (resumed, resumedSource) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}:resume");
        var unknown = await HandleAsync(IdFactory.System.NewGuid().ToString());

        whileRunning.Should().Be(JobOutcome.Completed);
        runsWhileRunning.Should().Be(2L, "the job found a run running and started none");
        (paused, pausedSource.GetProperty("status").GetString()).Should().Be((HttpStatusCode.OK, "paused"));
        (whilePaused, runsWhilePaused).Should().Be((JobOutcome.Completed, 1L));
        (resumed, resumedSource.GetProperty("status").GetString()).Should().Be((HttpStatusCode.OK, "active"));
        unknown.Should().Be(JobOutcome.Completed, "a link deleted since is not synced");
    }

    [Fact]
    public async Task A_job_delivered_again_after_its_worker_stopped__ends_the_run_it_left_and_goes_on_from_the_checkpoint()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        host.Add(prefix + "more-", 1);
        var left = IdFactory.System.NewGuid();
        await host.InTeamAsync(async services =>
        {
            var context = services.GetRequiredService<ConnectorsDbContext>();
            context.SyncRuns.Add(new SyncRun { Id = left, WorkspaceId = WorkspaceId.Parse(host.Team), LinkId = Guid.Parse(link), JobId = "job-delivered-twice", StartedAt = TimeProvider.System.GetUtcNow() });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var outcome = await HandleAsync(link, "job-delivered-twice");
        var (_, runs) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links/{link}/runs");

        outcome.Should().Be(JobOutcome.Completed);
        var abandoned = runs.EnumerateArray().Single(run => run.GetProperty("id").GetString() == left.ToString());
        (abandoned.GetProperty("status").GetString(), abandoned.GetProperty("error").GetString()).Should().Be(("failed", "The worker that ran it stopped; the next attempt went on from its checkpoint."));
        (runs[0].GetProperty("status").GetString(), Counter("added")(runs[0])).Should().Be(("succeeded", 1));
    }

    [Fact]
    public async Task A_link_changed_by_its_owner_and_its_job_at_once__keeps_both_changes__unless_conflicts_are_detected()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = Guid.Parse(await ConnectorsApiHost.LinkAsync(owner, source, dataset));
        await ConnectorsApiHost.RunsAsync(owner, source, link.ToString(), 1);
        var conflicted = false;

        await host.InTeamAsync(async first =>
        {
            await using var second = host.Host.App.Services.CreateAsyncScope();
            var job = first.GetRequiredService<ConnectorsDbContext>();
            var user = second.ServiceProvider.GetRequiredService<ConnectorsDbContext>();
            var ofJob = await job.Links.SingleAsync(candidate => candidate.Id == link, TestContext.Current.CancellationToken);
            var ofUser = await user.Links.SingleAsync(candidate => candidate.Id == link, TestContext.Current.CancellationToken);
            ofJob.Cursor = "cursor-of-the-job";
            ofUser.Schedule = "2h";
            await user.SaveChangesAsync(TestContext.Current.CancellationToken);
            await job.SaveChangesAsync(TestContext.Current.CancellationToken);

            await using var third = host.Host.App.Services.CreateAsyncScope();
            var scheduler = third.ServiceProvider.GetRequiredService<ConnectorsDbContext>();
            scheduler.DetectConflicts = true;
            var stale = await scheduler.Links.SingleAsync(candidate => candidate.Id == link, TestContext.Current.CancellationToken);
            ofUser.Schedule = "3h";
            await user.SaveChangesAsync(TestContext.Current.CancellationToken);
            stale.NextSyncAt = TimeProvider.System.GetUtcNow();
            try
            {
                await scheduler.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                conflicted = true;
            }
        });

        var (cursor, schedule) = ((string?)await host.ScalarAsync($"SELECT cursor FROM data_source_links WHERE id = '{link}'"), (string?)await host.ScalarAsync($"SELECT schedule FROM data_source_links WHERE id = '{link}'"));
        (cursor, schedule).Should().Be(("cursor-of-the-job", "3h"));
        conflicted.Should().BeTrue("the scheduler leaves a link changed since it looked to whoever came first");
    }

    // Runs the sync job of a link, as a worker of the connectors queue would.
    private async Task<JobOutcome> HandleAsync(string link, string? jobId = null)
    {
        JobOutcome outcome = JobOutcome.Completed;
        var workspace = WorkspaceId.Parse(host.Team);
        var envelope = new JobEnvelope
        {
            JobId = jobId ?? IdFactory.System.NewGuid().ToString("N"),
            Queue = SyncJob.Queue,
            JobType = SyncJob.JobType,
            Workspace = workspace,
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = link, ["kind"] = SyncRunKinds.Sync },
        };
        await host.InTeamAsync(async services =>
        {
            var handler = ActivatorUtilities.CreateInstance<SyncJobHandler>(services);
            outcome = await handler.HandleAsync(SyncJob.FromEnvelope(envelope), new JobContext(envelope, 1, 3), TestContext.Current.CancellationToken);
        });
        return outcome;
    }

    private static long Size(List<JsonElement> documents, string id) =>
        documents.Single(document => document.GetProperty("name").GetString() == $"{id}.txt").GetProperty("sizeBytes").GetInt64();
}
