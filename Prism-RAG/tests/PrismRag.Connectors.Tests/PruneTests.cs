using System.Globalization;
using System.Net;
using System.Text.Json;
using PrismRag.Connectors.Contracts;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The prune of a link (FR-CON-005) against a source that does not report deletions: an item gone removes its document,
/// a listing that fails removes nothing, a large removal waits for confirmation, and a narrowed scope prunes what fell out.
/// </summary>
[Trait("Category", "Component")]
public sealed class PruneJobHandlerTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    // A link of a source that lists everything on each sync and reports no deletion, loaded once.
    private async Task<(string Source, string Link, string Dataset, IReadOnlyList<string> Ids)> LoadedAsync(Client.PrismRagClient owner, int count, object? scope = null)
    {
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, count);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental = false });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset, scope);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        return (source, link, dataset, ids);
    }

    private static async Task<JsonElement> PruneAsync(Client.PrismRagClient owner, string source, string link, int finished, string action = "prune")
    {
        var (status, receipt) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:{action}");
        status.Should().Be(HttpStatusCode.Accepted, receipt.ToString());
        return (await ConnectorsApiHost.RunsAsync(owner, source, link, finished))[0];
    }

    [Fact]
    public async Task An_item_gone_from_the_source__has_its_document_removed_by_the_prune()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 4);
        host.Source.Delete(ids[0]);

        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        await ConnectorsApiHost.RunsAsync(owner, source, link, 2);
        var afterSync = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        var prune = await PruneAsync(owner, source, link, 3);
        var afterPrune = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        afterSync.Should().HaveCount(4, "a source that reports no deletion leaves the document to the prune");
        (prune.GetProperty("kind").GetString(), prune.GetProperty("status").GetString(), prune.GetProperty("counters").GetProperty("removed").GetInt32()).Should().Be(("prune", "succeeded", 1));
        afterPrune.Select(document => document.GetProperty("name").GetString()).Should().BeEquivalentTo(ids.Skip(1).Select(id => $"{id}.txt"));
        (await host.ScalarAsync($"SELECT count(*) FROM source_items WHERE link_id = '{link}'")).Should().Be(3L);
    }

    [Fact]
    public async Task A_listing_that_does_not_complete__removes_nothing__and_the_retry_removes_the_item_gone()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 4);
        host.Source.Delete(ids[0]);
        host.Source.FailEnumerationAfter = 1;

        await PruneAsync(owner, source, link, 3);
        var runs = await ConnectorsApiHost.RunsAsync(owner, source, link, 3);
        var documents = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        // The listing was cut off by a failure that may pass: that run removed nothing, and the job's retry did the prune.
        (runs[1].GetProperty("status").GetString(), runs[1].GetProperty("counters").GetProperty("removed").GetInt32()).Should().Be(("failed", 0));
        runs[1].GetProperty("error").GetString().Should().Contain("nothing was removed");
        (runs[0].GetProperty("kind").GetString(), runs[0].GetProperty("status").GetString(), runs[0].GetProperty("counters").GetProperty("removed").GetInt32()).Should().Be(("prune", "succeeded", 1));
        documents.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_prune_that_would_remove_more_than_30_percent__waits_for_confirmation__and_goes_on_when_confirmed()
    {
        using var owner = await host.OwnerAsync();
        var (source, link, dataset, ids) = await LoadedAsync(owner, 4);
        host.Source.Delete(ids[0]);
        host.Source.Delete(ids[1]);

        var waiting = await PruneAsync(owner, source, link, 2);
        var (_, links) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links");
        var kept = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        var confirmed = await PruneAsync(owner, source, link, 3, "confirm-prune");
        var (_, after) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links");
        var left = await ConnectorsApiHost.DocumentsAsync(owner, dataset);
        var (nothing, problem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:confirm-prune");

        (waiting.GetProperty("status").GetString(), waiting.GetProperty("error").GetString()).Should().Be(("awaiting_confirmation", waiting.GetProperty("error").GetString()));
        waiting.GetProperty("error").GetString().Should().Contain("2 of the link's 4 items");
        links[0].GetProperty("status").GetString().Should().Be("awaiting_confirmation");
        kept.Should().HaveCount(4);
        (confirmed.GetProperty("status").GetString(), confirmed.GetProperty("counters").GetProperty("removed").GetInt32()).Should().Be(("succeeded", 2));
        after[0].GetProperty("status").GetString().Should().Be("active");
        left.Should().HaveCount(2);
        (nothing, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.LinkInvalid));
    }

    [Fact]
    public async Task An_item_out_of_a_narrowed_scope__is_pruned()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 4);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { incremental = false });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset, new { prefix });
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);

        var (changed, body) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{source}/links/{link}", new { dataset, scope = new { prefix = ids[0] }, allowLargeDeletions = true, schedule = "1d", pruneSchedule = "30d", autoParse = false });
        var prune = await PruneAsync(owner, source, link, 2);
        var documents = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        changed.Should().Be(HttpStatusCode.OK, body.ToString());
        prune.GetProperty("counters").GetProperty("removed").GetInt32().Should().Be(3, "a link that allows large removals does not wait");
        documents.Select(document => document.GetProperty("name").GetString()).Should().Equal($"{ids[0]}.txt");
    }
}

/// <summary>A rebuild (FR-CON-006): the cursor reset, everything fetched again into the same documents.</summary>
[Trait("Category", "Component")]
public sealed class RebuildTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    [Fact]
    public async Task A_rebuild__resets_the_cursor__and_fetches_everything_again_without_a_duplicate()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 3);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var before = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var incremental = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
        var (requested, receipt) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:rebuild");
        var rebuilt = (await ConnectorsApiHost.RunsAsync(owner, source, link, 3))[0];
        var after = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        incremental.GetProperty("counters").GetProperty("updated").GetInt32().Should().Be(0, "with its cursor, the source gives nothing that did not change");
        (requested, receipt.GetProperty("kind").GetString()).Should().Be((HttpStatusCode.Accepted, "rebuild"));
        (rebuilt.GetProperty("kind").GetString(), rebuilt.GetProperty("counters").GetProperty("updated").GetInt32(), rebuilt.GetProperty("counters").GetProperty("added").GetInt32()).Should().Be(("rebuild", 3, 0), "the cursor was reset and every item fetched again");
        after.Select(document => document.GetProperty("id").GetString()).Should().BeEquivalentTo(before.Select(document => document.GetProperty("id").GetString()));
    }
}

/// <summary>The sync logs (FR-CON-007): runs per link and per data source, their counters matching what changed at the source.</summary>
[Trait("Category", "Component")]
public sealed class SyncLogTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    [Fact]
    public async Task The_counters__match_what_changed_at_the_source()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        var ids = host.Add(prefix, 4);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental = false });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var first = (await ConnectorsApiHost.RunsAsync(owner, source, link, 1))[0];

        host.Source.Change(ids[0], $"New content of {ids[0]}.");
        host.Source.Delete(ids[1]);
        host.Add(prefix + "new-", 1);
        host.Source.FailFetchOf.Add(ids[2]);
        host.Source.Change(ids[2], $"New content of {ids[2]}.");
        try
        {
            await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
            var second = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
            await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:prune");
            var prune = (await ConnectorsApiHost.RunsAsync(owner, source, link, 3))[0];
            var (status, log) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/runs");

            Counters(first).Should().Be((4, 0, 0, 0, 0));
            Counters(second).Should().Be((1, 1, 0, 1, 1), "one added, one changed, one unchanged, one that failed to fetch");
            Counters(prune).Should().Be((0, 0, 1, 0, 0));
            status.Should().Be(HttpStatusCode.OK);
            log.EnumerateArray().Select(run => run.GetProperty("kind").GetString()).Should().Equal("prune", "sync", "sync");
            log.EnumerateArray().Should().OnlyContain(run => run.GetProperty("link").GetString() == link);
        }
        finally
        {
            host.Source.FailFetchOf.Clear();
        }
    }

    [Fact]
    public async Task The_log_of_a_source__is_its_owners_and_admins_and_one_of_another_workspace_is_not_found()
    {
        using var owner = await host.OwnerAsync();
        using var editor = await host.MemberAsync("editor");
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() });

        var (forbidden, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Get, $"api/v1/data-sources/{source}/runs");
        var (missing, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{SharedKernel.Ids.IdFactory.System.NewGuid()}/runs");

        (forbidden, missing).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
    }

    private static (int Added, int Updated, int Removed, int Skipped, int Failed) Counters(JsonElement run)
    {
        var counters = run.GetProperty("counters");
        return (counters.GetProperty("added").GetInt32(), counters.GetProperty("updated").GetInt32(), counters.GetProperty("removed").GetInt32(), counters.GetProperty("skipped").GetInt32(), counters.GetProperty("failed").GetInt32());
    }
}

/// <summary>Exit criterion 4 of the phase: a second sync with no change at the source fetches nothing and ingests nothing.</summary>
[Trait("Category", "Integration")]
public sealed class SyncIntegrationTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    [Fact]
    public async Task A_second_sync_with_no_change__fetches_nothing_and_starts_no_ingestion()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 3);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental = false });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset, autoParse: true);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        await ConnectorsApiHost.WaitForAsync(owner, $"api/v1/datasets/{dataset}/documents",
            body => body.GetProperty("items").EnumerateArray().All(item => item.GetProperty("status").GetString() is "succeeded" or "failed"), "the ingestion");
        var datasetId = SharedKernel.Ids.DatasetId.Parse(dataset).Value;
        var ingestions = Convert.ToInt64(await host.ScalarAsync($"SELECT count(*) FROM ingestion_runs WHERE dataset_id = '{datasetId}'"), CultureInfo.InvariantCulture);
        var fetches = host.Source.Fetches;

        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var second = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];

        second.GetProperty("counters").GetProperty("skipped").GetInt32().Should().Be(3);
        host.Source.Fetches.Should().Be(fetches);
        Convert.ToInt64(await host.ScalarAsync($"SELECT count(*) FROM ingestion_runs WHERE dataset_id = '{datasetId}'"), CultureInfo.InvariantCulture).Should().Be(ingestions);
        ingestions.Should().BeGreaterThan(0);
    }
}
