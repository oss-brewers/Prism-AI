using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The sync part of the R4 load scenario (WP-8.11): a source of 100,000 items is loaded into a dataset by one sync within
/// its budget, and a second sync of the same items fetches none of them, the fingerprints saying they are unchanged. The
/// source gives its items in pages of 500, as the platforms' listing APIs do; the host's other tests use pages of two to
/// reach the batch boundaries.
/// </summary>
[Trait("Category", "Perf")]
public sealed class R4LoadScenario(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    /// <summary>The items of the source.</summary>
    public const int Items = 100_000;

    /// <summary>The items of a page of the source.</summary>
    public const int PageSize = 500;

    private static readonly TimeSpan _initialBudget = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan _unchangedBudget = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task A_sync_of_100000_items__loads_within_its_budget__and_an_unchanged_sync_fetches_none()
    {
        using var owner = await host.OwnerAsync();
        var prefix = ConnectorsApiHost.Prefix();
        host.Source.BatchSize = PageSize;
        host.Add(prefix, Items);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix, incremental = false });

        var started = Stopwatch.StartNew();
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset);
        var initial = await FinishedAsync(owner, source, link, 1, _initialBudget);
        var loaded = started.Elapsed;
        var fetches = host.Source.Fetches;

        started.Restart();
        var (requested, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var unchanged = await FinishedAsync(owner, source, link, 2, _unchangedBudget);
        var resynced = started.Elapsed;

        TestContext.Current.SendDiagnosticMessage($"R4 sync: {Items} items loaded in {loaded.TotalSeconds:0} s, synced again unchanged in {resynced.TotalSeconds:0} s.");
        (initial.GetProperty("status").GetString(), initial.GetProperty("counters").GetProperty("added").GetInt32()).Should().Be(("succeeded", Items));
        requested.Should().Be(HttpStatusCode.Accepted);
        (unchanged.GetProperty("status").GetString(), unchanged.GetProperty("counters").GetProperty("skipped").GetInt32()).Should().Be(("succeeded", Items));
        host.Source.Fetches.Should().Be(fetches, "no unchanged item is fetched again");
        loaded.Should().BeLessThan(_initialBudget);
        resynced.Should().BeLessThan(_unchangedBudget);
    }

    // The newest run, once the link has as many finished runs as given and none running; within the budget.
    private static async Task<JsonElement> FinishedAsync(PrismRag.Client.PrismRagClient owner, string source, string link, int finished, TimeSpan budget)
    {
        var until = TimeProvider.System.GetUtcNow() + budget;
        var started = Stopwatch.StartNew();
        var progress = new List<string>();
        while (true)
        {
            var (_, runs) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links/{link}/runs");
            var all = runs.EnumerateArray().ToList();
            if (all.Count(run => run.GetProperty("status").GetString() != "running") >= finished && all.All(run => run.GetProperty("status").GetString() != "running"))
            {
                return all[0];
            }

            if (started.Elapsed.TotalSeconds >= progress.Count * 60 && all.Count > 0 && all[0].TryGetProperty("counters", out var counters))
            {
                progress.Add($"{started.Elapsed.TotalSeconds:0} s: {counters}");
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"the sync finishes within {budget.TotalMinutes} minutes ({string.Join("; ", progress)})");
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }
    }
}
