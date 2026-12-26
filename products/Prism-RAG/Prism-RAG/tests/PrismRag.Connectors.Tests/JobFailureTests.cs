using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Infrastructure.Jobs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// How a sync or a prune ends when something is wrong (FR-CON-005, 006, 009): a connector no longer enabled fails the
/// job; a fault the run did not expect ends the run as failed and is thrown for the job to retry; a source that asks to
/// wait, or refuses the credential, or cuts the listing off, ends the run with that, and the prune removes nothing, and is
/// retried when the failure may pass; a document the dataset cannot take is counted as failed.
/// </summary>
[Trait("Category", "Component")]
public sealed class ConnectorJobFailureTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    private async Task<(string Source, string Link, string Dataset, IReadOnlyList<string> Ids)> LoadedAsync(Client.PrismRagClient owner, int count, bool incremental = false)
    {
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, count);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        return (source, link, dataset, ids);
    }

    [Fact]
    public async Task A_connector_no_longer_enabled__fails_the_sync_and_the_prune()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, _, _) = await LoadedAsync(owner, 1);
        await host.ScalarAsync($"UPDATE data_sources SET connector_id = 'connector.gone' WHERE id = '{source}'");

        var sync = await SyncAsync(link);
        var prune = await PruneAsync(link);

        sync.Should().Be(JobOutcome.Fail("The connector connector.gone is not enabled."));
        prune.Should().Be(JobOutcome.Fail("The connector connector.gone is not enabled."));
    }

    [Fact]
    public async Task A_fault_the_run_did_not_expect__ends_the_run_as_failed__and_is_thrown_for_the_job_to_retry()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, _, _) = await LoadedAsync(owner, 1);
        await host.ScalarAsync($"UPDATE data_sources SET settings = '{{\"prefix\": 5}}' WHERE id = '{source}'");

        var syncing = () => SyncAsync(link);
        var pruning = () => PruneAsync(link);

        await syncing.Should().ThrowAsync<InvalidOperationException>();
        await pruning.Should().ThrowAsync<InvalidOperationException>();
        var (_, runs) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links/{link}/runs");
        runs.EnumerateArray().Take(2).Select(run => (run.GetProperty("kind").GetString(), run.GetProperty("status").GetString()))
            .Should().BeEquivalentTo([("sync", "failed"), ("prune", "failed")]);
    }

    [Fact]
    public async Task A_run_of_the_link_going_on__makes_a_prune_wait_for_it()
    {
        using var owner = await host.OwnerAsync();
        var (_, link, _, _) = await LoadedAsync(owner, 1);
        var running = IdFactory.System.NewGuid();
        await host.InTeamAsync(async services =>
        {
            var context = services.GetRequiredService<Infrastructure.ConnectorsDbContext>();
            context.SyncRuns.Add(new SyncRun { Id = running, WorkspaceId = WorkspaceId.Parse(host.Team), LinkId = Guid.Parse(link), StartedAt = TimeProvider.System.GetUtcNow() });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var outcome = await PruneAsync(link);

        outcome.Should().BeOfType<RetryJobOutcome>().Which.Delay.Should().Be(TimeSpan.FromMinutes(1));
        (await host.ScalarAsync($"SELECT count(*) FROM sync_runs WHERE link_id = '{link}' AND kind = 'prune'")).Should().Be(0L);
        await host.ScalarAsync($"DELETE FROM sync_runs WHERE id = '{running}'");
    }

    [Fact]
    public async Task A_source_that_asks_to_wait__ends_the_prune_as_throttled__and_removes_nothing()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 3);
        host.Source.Delete(ids[0]);
        host.Source.ThrottleNext = TimeSpan.FromMinutes(5);

        await PruneAsync(link);
        var run = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];

        (run.GetProperty("kind").GetString(), run.GetProperty("status").GetString()).Should().Be(("prune", "throttled"));
        run.GetProperty("error").GetString().Should().Contain("nothing was removed");
        (await ConnectorsApiHost.DocumentsAsync(owner, dataset)).Should().HaveCount(3);
    }

    /// <summary>
    /// D-R1-55: a listing cut off by a failure that may pass (a connection that drops, a time-out) ended the prune as failed
    /// and the job as done, so a prune asked for under load removed nothing and was never tried again; a sync is retried.
    /// </summary>
    [Fact]
    public async Task A_listing_cut_off_by_a_failure_that_may_pass__ends_the_prune_as_failed__and_is_retried()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 3);
        host.Source.Delete(ids[0]);
        host.Source.FailEnumerationAfter = 1;

        var outcome = await PruneAsync(link);
        var (_, runs) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links/{link}/runs");

        outcome.Should().BeOfType<RetryJobOutcome>().Which.Reason.Should().Contain("cut off");
        (runs[0].GetProperty("kind").GetString(), runs[0].GetProperty("status").GetString()).Should().Be(("prune", "failed"));
        runs[0].GetProperty("error").GetString().Should().Contain("nothing was removed");
        (await ConnectorsApiHost.DocumentsAsync(owner, dataset)).Should().HaveCount(3);
    }

    [Fact]
    public async Task A_source_that_refuses_the_credential__fails_the_prune__and_its_data_source_needs_signing_in_again()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, _, _) = await LoadedAsync(owner, 2);
        host.Source.AcceptedToken = "another-token";
        try
        {
            await PruneAsync(link);
        }
        finally
        {
            host.Source.AcceptedToken = null;
        }

        var run = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
        var (_, dataSource) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}");

        (run.GetProperty("kind").GetString(), run.GetProperty("status").GetString()).Should().Be(("prune", "failed"));
        dataSource.GetProperty("status").GetString().Should().Be(DataSourceStatuses.NeedsAuthorization);
    }

    [Fact]
    public async Task A_document_the_dataset_cannot_take__is_counted_as_failed()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 1);
        var (deleted, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}");
        host.Source.Change(ids[0], "changed content");

        await SyncAsync(link);
        var (_, runs) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links/{link}/runs");

        deleted.Should().Be(HttpStatusCode.NoContent);
        runs[0].GetProperty("counters").GetProperty("failed").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Outside_a_workspace__a_data_source_is_neither_made_nor_tested__and_a_job_without_a_kind_is_a_sync()
    {
        await using var scope = host.Host.App.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<DataSources>();
        var request = new DataSourceRequest("Docs", FakeConnector.Id);

        var created = await service.CreateAsync(request, TestContext.Current.CancellationToken);
        var tested = await service.TestAsync(request, TestContext.Current.CancellationToken);
        var job = SyncJob.FromEnvelope(Envelope(SyncJob.JobType, new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = IdFactory.System.NewGuid().ToString() }));

        (created.IsFailure, tested.IsFailure).Should().Be((true, true));
        created.Error.Code.Should().Be(PrismRag.Abstractions.Access.PermissionErrorCodes.Forbidden);
        job.Kind.Should().Be(SyncRunKinds.Sync);
    }

    // Runs a job of a link, as a worker of the connectors queue would.
    private async Task<JobOutcome> SyncAsync(string link)
    {
        var envelope = Envelope(SyncJob.JobType, new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = link, ["kind"] = SyncRunKinds.Sync });
        JobOutcome outcome = JobOutcome.Completed;
        await host.InTeamAsync(async services =>
            outcome = await ActivatorUtilities.CreateInstance<SyncJobHandler>(services).HandleAsync(SyncJob.FromEnvelope(envelope), new JobContext(envelope, 1, 3), TestContext.Current.CancellationToken));
        return outcome;
    }

    private async Task<JobOutcome> PruneAsync(string link)
    {
        var envelope = Envelope(PruneJob.JobType, new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = link, ["confirmed"] = "true" });
        JobOutcome outcome = JobOutcome.Completed;
        await host.InTeamAsync(async services =>
            outcome = await ActivatorUtilities.CreateInstance<PruneJobHandler>(services).HandleAsync(PruneJob.FromEnvelope(envelope), new JobContext(envelope, 1, 3), TestContext.Current.CancellationToken));
        return outcome;
    }

    private JobEnvelope Envelope(string type, Dictionary<string, string> routing) => new()
    {
        JobId = IdFactory.System.NewGuid().ToString("N"),
        Queue = SyncJob.Queue,
        JobType = type,
        Workspace = WorkspaceId.Parse(host.Team),
        Routing = routing,
    };
}
