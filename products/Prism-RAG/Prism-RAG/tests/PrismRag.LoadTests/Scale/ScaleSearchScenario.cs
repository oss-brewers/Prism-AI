using System.Diagnostics;
using System.Globalization;
using PrismRag.Abstractions.Search;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// NFR-SCALE-003: hybrid retrieval over the profile's scale corpus on each specialised store, within twice the targets of
/// NFR-PERF-001 (p50 300 ms, p95 800 ms, p99 1,600 ms) at 100 million chunks. The corpus is written through the search
/// port, as the indexer writes it, then the profile's users search it at once with the request the recall step sends (both
/// legs, 1,024 candidates a leg, 64 returned), for questions drawn evenly from the chunks, so that the larger workspaces
/// are asked more. The figures are the store's: the platform's own time around it (query analysis, the embedding call,
/// filtering) is measured end to end by WP-9.9's retrieval scenarios. The report notes the load's rate, the store's size,
/// the latency in the largest workspace and in the smaller half, and how often the chunk a question was drawn from came
/// back among the 64. One store a test, one after the other, each in a container of its own removed at the end.
/// </summary>
[Trait("Category", "Scale")]
public sealed class ScaleSearchScenario
{
    /// <summary>Every store the scenario can drive; those the profile does not name are skipped.</summary>
    public static TheoryData<string> Stores => [.. ScaleProfile.KnownStores];

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Hybrid_retrieval_over_the_scale_corpus__stays_within_twice_the_reference_targets(string store)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = ScaleProfile.FromEnvironment();
        if (!profile.Stores.Contains(store))
        {
            Assert.Skip($"The {profile.Name} profile does not drive {store} (PRISM_RAG_SCALE_STORES).");
        }

        ScaleGuard.RequireDiskSpace();
        var report = profile.Report($"scale-search-{store}");
        var corpus = new ScaleCorpus(profile.Search);
        var collection = CollectionName.Chunks(corpus.Spec.Dimensions);
        await using var scaleStore = await ScaleStore.StartAsync(store, profile, cancellation);
        var progress = Path.Combine(LoadReport.Folder(report.Profile), "scale-progress.log");
        var load = await ScaleLoader.LoadAsync(scaleStore, corpus, profile, progress, cancellation);
        var settling = Stopwatch.StartNew();
        await scaleStore.SettleAsync(collection, cancellation);
        settling.Stop();

        var sizes = corpus.Population.ChunksPerWorkspace();
        var median = sizes.Order().ElementAt(sizes.Length / 2);
        var questions = corpus.Questions(5_000, seed: 1).ToList();
        var recorder = new LoadRecorder(TimeProvider.System);
        long found = 0, asked = 0;
        var index = scaleStore.Provider.GetIndex(collection);

        async Task AskAsync(string? warmUp, int user, long iteration, CancellationToken token)
        {
            var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)];
            var watch = Stopwatch.StartNew();
            SearchResponse response;
            try
            {
                response = await index.SearchAsync(ScaleSearch.Request(question), token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                recorder.Record(warmUp ?? "search", new Outcome(OutcomeKind.Exception), watch.Elapsed, exception.GetType().Name + ": " + exception.Message);
                return;
            }

            watch.Stop();
            if (warmUp is not null)
            {
                return;
            }

            recorder.Record("search", Outcome.Ok, watch.Elapsed);
            recorder.Record(question.Workspace == 0 ? "search.largest" : sizes[question.Workspace] <= median ? "search.smallerHalf" : "search.largerHalf", Outcome.Ok, watch.Elapsed);
            Interlocked.Increment(ref asked);
            if (response.Hits.Any(hit => hit.Record.Id == question.Chunk))
            {
                Interlocked.Increment(ref found);
            }

            if (response.Hits.Any(hit => hit.Record.Workspace != question.Scope.Workspace))
            {
                recorder.Record("search.otherWorkspace", Outcome.Ok, TimeSpan.Zero);
            }
        }

        await LoadDriver.RunClosedLoopAsync(profile.Users, LoadPhase.ForDuration(profile.WarmUp), (user, iteration, token) => AskAsync("warm-up", user, iteration, token), TimeProvider.System, cancellation);
        await LoadDriver.RunClosedLoopAsync(profile.Users, LoadPhase.ForDuration(profile.MeasureFor), (user, iteration, token) => AskAsync(null, user, iteration, token), TimeProvider.System, cancellation);

        var stats = recorder.Stats("search");
        report.Gate(Gates.ScaleRetrievalP50, stats.Latency.Percentile(50));
        report.Gate(Gates.ScaleRetrievalP95, stats.Latency.Percentile(95));
        report.Gate(Gates.ScaleRetrievalP99, stats.Latency.Percentile(99));
        report.Note("store", store);
        foreach (var (name, value) in scaleStore.Description)
        {
            report.Note("store." + name, value);
        }

        report.Note("corpus.chunks", corpus.Spec.Chunks);
        report.Note("corpus.workspaces", corpus.Spec.Workspaces);
        report.Note("corpus.dimensions", corpus.Spec.Dimensions);
        report.Note("corpus.largestWorkspaceChunks", sizes[0]);
        report.Note("corpus.medianWorkspaceChunks", median);
        report.Note("corpus.smallestWorkspaceChunks", sizes.Min());
        report.Note("load.written", load.Written);
        report.Note("load.seconds", Math.Round(load.Elapsed.TotalSeconds, 1));
        report.Note("load.perSecond", Math.Round(load.PerSecond, 1));
        report.Note("load.writers", profile.LoadWriters);
        report.Note("settle.seconds", Math.Round(settling.Elapsed.TotalSeconds, 1));
        report.Note("store.bytes", (await scaleStore.Provider.GetStatsAsync(collection, cancellation)).SizeInBytes ?? -1);
        report.Note("store.diskBytes", await scaleStore.DiskBytesAsync(cancellation) ?? -1);
        report.Note("users", profile.Users);
        report.Note("measuredSeconds", profile.MeasureFor.TotalSeconds);
        report.Note("search", stats);
        report.Note("search.perSecond", Math.Round(stats.Succeeded / profile.MeasureFor.TotalSeconds, 1));
        report.Note("search.largest", recorder.Stats("search.largest"));
        report.Note("search.largerHalf", recorder.Stats("search.largerHalf"));
        report.Note("search.smallerHalf", recorder.Stats("search.smallerHalf"));
        report.Note("knownItemFoundIn64", asked == 0 ? 0 : Math.Round((double)found / asked, 3));
        report.Note("hitsOfAnotherWorkspace", recorder.Stats("search.otherWorkspace").Attempts);
        report.Note("freeGiB", Math.Round(ScaleGuard.FreeBytes() / (1024.0 * 1024 * 1024), 1));
        await ScaleReports.FinishAsync(report, cancellation);
        recorder.Stats("search.otherWorkspace").Attempts.Should().Be(0, "a search never returns another workspace's record");
        (stats.Exceptions + recorder.Stats("warm-up").Exceptions).Should().Be(0, string.Join("; ", stats.Errors.Keys.Concat(recorder.Stats("warm-up").Errors.Keys)));
    }
}

/// <summary>Writes a scale scenario's report and fails it on an enforced gate, as the load scenarios do.</summary>
public static class ScaleReports
{
    /// <summary>Writes the report beside the load runs' and fails the test on any enforced gate that failed.</summary>
    public static async Task FinishAsync(LoadReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var path = await report.WriteAsync(LoadReport.Folder(report.Profile), cancellationToken);
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"Report: {path}");
        foreach (var result in report.Results)
        {
            output?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{result.Gate.Requirement} {result.Gate.Name}: {result.Measured:0.###} {result.Gate.Unit} (target {result.Gate.Target}) {(result.Passed ? "pass" : result.Enforced ? "FAIL" : "fail, reported")}"));
        }

        foreach (var (name, value) in report.Notes)
        {
            output?.WriteLine($"  {name} = {Convert.ToString(value, CultureInfo.InvariantCulture)}");
        }

        report.Failures.Should().BeEmpty("every enforced gate of the {0} profile holds", report.Profile.Name);
    }
}
