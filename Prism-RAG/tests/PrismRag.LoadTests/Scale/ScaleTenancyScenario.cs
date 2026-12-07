using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;
using PrismRag.LoadTests.Harness;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// NFR-SCALE-005: 10,000 workspaces in one deployment without infrastructure objects of their own. Two tests. On each
/// search store, the tenancy corpus's workspaces write to the one shared collection; the store's objects (tables,
/// indexes, policies, roles; collections and shards; indexes and shards) are counted after the first workspace wrote and
/// after all, and must be the same; then the isolation sample searches, reads and scans in pairs of workspaces with each
/// other's questions, ids and datasets, and must never see the other's records. On the platform, the API makes the
/// profile's workspaces (10,000) with a dataset each; the database's objects must not grow with them; a sample of pairs
/// tries each other's datasets with their own API keys and must be refused; and every workspace queues jobs on one queue,
/// the first ten times as many before the others, which the profile's workers take: when the first workspace has worked
/// off its share, each must have had at least 1/(2N) of the work (NFR-SCALE-008 at full tenancy).
/// </summary>
[Trait("Category", "Scale")]
public sealed class ScaleTenancyScenario
{
    private const string FairnessQueue = "scale-fairness";

    /// <summary>Every store the scenario can drive; those the profile does not name are skipped.</summary>
    public static TheoryData<string> Stores => [.. ScaleProfile.KnownStores];

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Ten_thousand_workspaces_share_a_store__without_objects_of_their_own__and_never_see_each_other(string store)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = ScaleProfile.FromEnvironment();
        if (!profile.Stores.Contains(store))
        {
            Assert.Skip($"The {profile.Name} profile does not drive {store} (PRISMRAG_SCALE_STORES).");
        }

        ScaleGuard.RequireDiskSpace();
        var report = profile.Report($"scale-tenancy-{store}");
        var corpus = new ScaleCorpus(profile.Tenancy);
        var collection = CollectionName.Chunks(corpus.Spec.Dimensions);
        await using var scaleStore = await ScaleStore.StartAsync(store, profile, cancellation);
        var progress = Path.Combine(LoadReport.Folder(report.Profile), "scale-progress.log");

        // The first workspace's first document, then the whole corpus over the same collection.
        await scaleStore.Provider.DropCollectionAsync(collection, cancellation);
        await scaleStore.Provider.EnsureCollectionAsync(ChunkCollection.Spec(corpus.Spec.Dimensions), cancellation);
        var empty = await scaleStore.CountObjectsAsync(cancellation);
        await scaleStore.Provider.GetIndex(collection).UpsertAsync([.. corpus.Records(0, corpus.Spec.ChunksPerDocument)], cancellation);
        await scaleStore.SettleAsync(collection, cancellation);
        var one = await scaleStore.CountObjectsAsync(cancellation);
        var load = await ScaleLoader.LoadAsync(scaleStore, corpus, profile with { Reuse = false }, progress, cancellation, keepCollection: true);
        await scaleStore.SettleAsync(collection, cancellation);
        var all = await scaleStore.CountObjectsAsync(cancellation);

        var isolation = await IsolationSampleAsync(scaleStore, corpus, collection, profile.IsolationPairs, cancellation);
        var unscoped = await scaleStore.UnscopedReadAsync(collection, cancellation);

        report.Gate(Gates.TenancyObjectGrowth, Growth(one, all));
        report.Gate(Gates.TenancyIsolationLeaks, isolation.Leaks + (unscoped ?? 0));
        report.Note("store", store);
        foreach (var (name, value) in scaleStore.Description)
        {
            report.Note("store." + name, value);
        }

        report.Note("corpus.chunks", corpus.Spec.Chunks);
        report.Note("corpus.workspaces", corpus.Spec.Workspaces);
        report.Note("corpus.datasets", Enumerable.Range(0, corpus.Population.Count).Sum(index => corpus.Population.Datasets(index).Count));
        report.Note("load.seconds", Math.Round(load.Elapsed.TotalSeconds, 1));
        report.Note("load.perSecond", Math.Round(load.PerSecond, 1));
        report.Note("objects.emptyCollection", Describe(empty));
        report.Note("objects.oneWorkspace", Describe(one));
        report.Note("objects.allWorkspaces", Describe(all));
        report.Note("isolation.pairs", isolation.Pairs);
        report.Note("isolation.searches", isolation.Searches);
        report.Note("isolation.reads", isolation.Reads);
        report.Note("isolation.scannedRecords", isolation.Scanned);
        report.Note("isolation.controlsFound", isolation.ControlsFound);
        report.Note("isolation.leaks", isolation.Leaks);
        report.Note("isolation.unscopedRead", unscoped?.ToString(CultureInfo.InvariantCulture) ?? "not expressible through the port");
        report.Note("store.diskBytes", await scaleStore.DiskBytesAsync(cancellation) ?? -1);
        await ScaleReports.FinishAsync(report, cancellation);
        isolation.ControlsFound.Should().Be(isolation.Pairs, "each pair's record is found in its own workspace, so its absence from the other's means isolation, not a missing record");
    }

    [Fact]
    public async Task Ten_thousand_workspaces_in_one_deployment__add_no_relational_objects__are_served_fairly__and_are_refused_each_others_data()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = ScaleProfile.FromEnvironment();
        ScaleGuard.RequireDiskSpace();
        var report = profile.Report("scale-tenancy-platform");
        await using var deployment = await LoadDeployments.StartAsync(LoadProfile.Smoke, cancellation);
        await using var session = await LoadSession.OpenAsync(deployment, cancellation);
        var database = deployment is InProcessDeployment local ? local.Database : Environment.GetEnvironmentVariable("PRISMRAG_SCALE_DATABASE");
        if (database is null)
        {
            Assert.Skip("A run against a deployment needs PRISMRAG_SCALE_DATABASE, a connection string that may read its catalogue and its queue's tables.");
        }

        // Workspaces through the API, as their owners make them.
        var stamp = TimeProvider.System.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        // A request that fails with a server error is made again, at most twice, and counted: concurrent requests on one
        // session can meet the session's sliding renewal (WP-10.4's record, Open).
        var made = new ConcurrentDictionary<int, string>();
        var retried = 0;
        async Task MakeAsync(int index, CancellationToken token)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    made[index] = (await session.AdministerAsync(HttpMethod.Post, "api/v1/workspaces", null, new { name = string.Create(CultureInfo.InvariantCulture, $"scale {stamp} {index:D5}") }, token)).GetProperty("id").GetString()!;
                    return;
                }
                catch (HttpRequestException failure) when (failure.StatusCode == HttpStatusCode.InternalServerError && attempt < 3)
                {
                    Interlocked.Increment(ref retried);
                }
            }
        }

        var before = await PostgresObjects.CountAsync(database, cancellation);
        await MakeAsync(0, cancellation);
        var one = await PostgresObjects.CountAsync(database, cancellation);
        var making = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(1, profile.RelationalWorkspaces - 1), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellation }, async (index, token) => await MakeAsync(index, token));
        making.Stop();
        // The isolation sample: the workspaces of a pair get a model and a dataset each; each asks for the other's dataset
        // with its own key, and lists its own datasets. Then the objects are counted again, with those rows added too.
        var ordered = made.OrderBy(item => item.Key).Select(item => item.Value).ToList();
        var sample = await ApiIsolationSampleAsync(session, ordered, Math.Min(profile.IsolationPairs, 100), cancellation);
        var all = await PostgresObjects.CountAsync(database, cancellation);
        report.Gate(Gates.TenancyObjectGrowth, Growth(one, all));
        report.Gate(Gates.TenancyIsolationLeaks, sample.Leaks);

        // Fair scheduling with every workspace active.
        var fairness = await FairnessAsync(database, ordered, profile, cancellation);
        report.Gate(Gates.TenancyFairShare, Measures.FairShare(fairness.Done));

        report.Note("workspaces", made.Count);
        report.Note("workspaces.madeSeconds", Math.Round(making.Elapsed.TotalSeconds, 1));
        report.Note("workspaces.madePerSecond", Math.Round((made.Count - 1) / making.Elapsed.TotalSeconds, 1));
        report.Note("workspaces.retriedAfterServerError", retried);
        report.Note("objects.before", Describe(before));
        report.Note("objects.oneWorkspace", Describe(one));
        report.Note("objects.allWorkspaces", Describe(all));
        report.Note("isolation.pairs", sample.Pairs);
        report.Note("isolation.requests", sample.Requests);
        report.Note("isolation.refusals", sample.Refusals);
        report.Note("isolation.leaks", sample.Leaks);
        report.Note("fairness.workspaces", fairness.Done.Count);
        report.Note("fairness.jobsPerWorkspace", profile.FairnessJobsPerWorkspace);
        report.Note("fairness.firstWorkspaceJobs", profile.FairnessJobsPerWorkspace * 10);
        report.Note("fairness.workers", profile.FairnessWorkers);
        report.Note("fairness.doneWhenTheFirstFinished", fairness.Done.Sum());
        report.Note("fairness.smallestDone", fairness.Done.Min());
        report.Note("fairness.firstWorkspaceDone", fairness.Done[0]);
        report.Note("fairness.enqueueSeconds", Math.Round(fairness.Enqueue.TotalSeconds, 1));
        report.Note("fairness.lease", fairness.Leases);
        await ScaleReports.FinishAsync(report, cancellation);
    }

    /// <summary>What the objects grew by from one count to the other, over every kind.</summary>
    public static double Growth(IReadOnlyDictionary<string, long> first, IReadOnlyDictionary<string, long> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return second.Sum(item => Math.Max(0, item.Value - first.GetValueOrDefault(item.Key)));
    }

    private static string Describe(IReadOnlyDictionary<string, long> objects) =>
        string.Join(", ", objects.Select(item => string.Create(CultureInfo.InvariantCulture, $"{item.Key} {item.Value}")));

    private sealed record StoreIsolation(int Pairs, int Searches, int Reads, long Scanned, int ControlsFound, long Leaks);

    // Pairs of workspaces: a searches with b's question (its own scope, then with b's datasets named), reads b's record by
    // id, and scans its own scope; b reads its own record, the control.
    private static async Task<StoreIsolation> IsolationSampleAsync(ScaleStore store, ScaleCorpus corpus, CollectionName collection, int pairs, CancellationToken cancellationToken)
    {
        var index = store.Provider.GetIndex(collection);
        var random = new Random(corpus.Spec.Seed ^ 0x150);
        int searches = 0, reads = 0, controls = 0;
        long leaks = 0, scanned = 0;
        for (var pair = 0; pair < pairs; pair++)
        {
            var a = random.Next(corpus.Population.Count);
            var b = (a + 1 + random.Next(corpus.Population.Count - 1)) % corpus.Population.Count;

            // Document b belongs to workspace b (each workspace's first document), so its first chunk is b's.
            var chunk = (long)b * corpus.Spec.ChunksPerDocument;
            var question = corpus.Question(chunk, pair);
            var own = corpus.Population.Scope(a);
            var request = ScaleSearch.Request(question with { Scope = own });
            var found = await index.SearchAsync(request, cancellationToken);
            leaks += found.Hits.Count(hit => hit.Record.Workspace != own.Workspace);
            var named = await index.SearchAsync(request with { Scope = new IndexScope(own.Workspace, corpus.Population.Datasets(b)) }, cancellationToken);
            leaks += named.Hits.Count;
            searches += 2;

            var id = ScaleCorpus.RecordId(chunk);
            if (await index.GetAsync(own, id, FieldSelection.Default, cancellationToken) is not null)
            {
                leaks++;
            }

            if (await index.GetAsync(corpus.Population.Scope(b), id, FieldSelection.Default, cancellationToken) is not null)
            {
                controls++;
            }

            reads += 2;
            await foreach (var record in index.ScanAsync(new ScanRequest(own) { Limit = 200 }, cancellationToken))
            {
                scanned++;
                if (record.Workspace != own.Workspace)
                {
                    leaks++;
                }
            }
        }

        return new StoreIsolation(pairs, searches, reads, scanned, controls, leaks);
    }

    private sealed record ApiIsolation(int Pairs, int Requests, int Refusals, int Leaks);

    // Each workspace of a pair gets the simulated model, a dataset and a key of its own; with the key, the other's dataset
    // is asked for by id, with and without the other's workspace named, and the key's own list of datasets must not hold
    // the other's.
    private static async Task<ApiIsolation> ApiIsolationSampleAsync(LoadSession session, IReadOnlyList<string> workspaces, int pairs, CancellationToken cancellationToken)
    {
        var random = new Random(0x150);
        int requests = 0, refusals = 0, leaks = 0;
        var datasets = new Dictionary<string, string>(StringComparer.Ordinal);
        async Task<(string Workspace, string Dataset)> PreparedAsync(string workspace)
        {
            if (!datasets.TryGetValue(workspace, out var dataset))
            {
                var instance = await session.AdministerAsync(HttpMethod.Post, "api/v1/provider-instances", workspace, new { providerId = "openai-compatible", name = "scale", baseUrl = session.Deployment.ModelAddressForDeployment.ToString().TrimEnd('/'), apiKey = "not-needed" }, cancellationToken);
                var instanceId = instance.GetProperty("id").GetString();
                await session.AdministerAsync(HttpMethod.Post, $"api/v1/provider-instances/{instanceId}/models", workspace, new { name = SimulatedModelEndpoint.EmbeddingModel, capabilities = new[] { "embedding" }, contextWindow = 8_192, embeddingDimensions = session.Deployment.Model.Dimensions }, cancellationToken);
                await session.AdministerAsync(HttpMethod.Put, "api/v1/default-models/embedding", workspace, new { model = $"{SimulatedModelEndpoint.EmbeddingModel}@scale@openai-compatible" }, cancellationToken);
                dataset = (await session.AdministerAsync(HttpMethod.Post, "api/v1/datasets", workspace, new { name = "scale" }, cancellationToken)).GetProperty("id").GetString()!;
                datasets[workspace] = dataset;
            }

            return (workspace, dataset);
        }

        for (var pair = 0; pair < pairs; pair++)
        {
            var first = random.Next(workspaces.Count);
            var a = await PreparedAsync(workspaces[first]);
            var b = await PreparedAsync(workspaces[(first + 1 + random.Next(workspaces.Count - 1)) % workspaces.Count]);
            var key = await session.AdministerAsync(HttpMethod.Post, "api/v1/api-keys", a.Workspace, new { name = "scale isolation", scopes = new[] { "datasets:read" } }, cancellationToken);
            var secret = key.GetProperty("secret").GetString()!;
            try
            {
                foreach (var (path, workspace) in new[] { ($"api/v1/datasets/{b.Dataset}", (string?)null), ($"api/v1/datasets/{b.Dataset}", b.Workspace), ($"api/v1/datasets/{b.Dataset}/documents", null) })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                    if (workspace is not null)
                    {
                        request.Headers.Add("X-Workspace-Id", workspace);
                    }

                    using var client = session.Client();
                    using var response = await client.SendAsync(request, cancellationToken);
                    requests++;
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                    {
                        refusals++;
                    }
                    else
                    {
                        leaks++;
                    }
                }

                using var list = new HttpRequestMessage(HttpMethod.Get, new Uri("api/v1/datasets?limit=200", UriKind.Relative));
                list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                using var listClient = session.Client();
                using var listed = await listClient.SendAsync(list, cancellationToken);
                requests++;
                var body = await listed.Content.ReadAsStringAsync(cancellationToken);
                if (!listed.IsSuccessStatusCode || body.Contains(b.Dataset, StringComparison.Ordinal) || !body.Contains(a.Dataset, StringComparison.Ordinal))
                {
                    leaks += body.Contains(b.Dataset, StringComparison.Ordinal) ? 1 : 0;
                    listed.IsSuccessStatusCode.Should().BeTrue("a key lists its own workspace's datasets");
                    body.Should().Contain(a.Dataset, "a key lists its own workspace's datasets");
                }
            }
            finally
            {
                await session.AdministerAsync(HttpMethod.Delete, $"api/v1/api-keys/{key.GetProperty("key").GetProperty("id").GetString()}", a.Workspace, null, CancellationToken.None);
            }
        }

        return new ApiIsolation(pairs, requests, refusals, leaks);
    }

    private sealed record Fairness(IReadOnlyList<int> Done, TimeSpan Enqueue, string Leases);

    // Every workspace queues its jobs on one queue, the first ten times as many and before the others; the workers lease
    // in batches of four and finish each at once, until the first workspace to work off its jobs has.
    private static async Task<Fairness> FairnessAsync(string database, IReadOnlyList<string> workspaces, ScaleProfile profile, CancellationToken cancellationToken)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PrismRag:Plugins:Load:Enabled:0"] = QueuePostgresPlugin.PluginId,
            ["PrismRag:Plugins:JobQueue:Provider"] = QueuePostgresPlugin.ProviderKey,
            ["PrismRag:Plugins:Catalogue:queue.postgres:ConnectionString"] = database,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPrismRagPlugins(configuration, new HostEnvironment(), PluginCatalog.FromAssemblies(typeof(QueuePostgresPlugin).Assembly));
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<PortResolver<IJobQueue>>().Resolve();
        await ClearAsync(database, cancellationToken);
        var index = workspaces.Select((workspace, position) => (workspace, position)).ToDictionary(item => item.workspace, item => item.position, StringComparer.Ordinal);

        var enqueueing = Stopwatch.StartNew();
        async Task EnqueueAsync(string workspace, int jobs, CancellationToken token)
        {
            for (var job = 0; job < jobs; job++)
            {
                await queue.EnqueueAsync(
                    new JobEnvelope { JobId = $"{workspace}-{job}", Queue = FairnessQueue, JobType = "scale.fairness", Workspace = WorkspaceId.Parse(workspace), FairShareKey = workspace },
                    null,
                    token);
            }
        }

        await EnqueueAsync(workspaces[0], profile.FairnessJobsPerWorkspace * 10, cancellationToken);
        await Parallel.ForEachAsync(workspaces.Skip(1), new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken }, async (workspace, token) => await EnqueueAsync(workspace, profile.FairnessJobsPerWorkspace, token));
        enqueueing.Stop();

        var done = new int[workspaces.Count];
        var leases = new LatencyHistogram();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int[]? snapshot = null;
        var workers = Enumerable.Range(0, profile.FairnessWorkers).Select(worker => Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var watch = Stopwatch.StartNew();
                    IReadOnlyList<LeasedJob> leased;
                    try
                    {
                        leased = await queue.LeaseAsync(new LeaseRequest(FairnessQueue, 4, TimeSpan.FromMinutes(10)) { WorkerId = $"scale-{worker}" }, stop.Token);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (NpgsqlException) when (stop.IsCancellationRequested)
                    {
                        // The first workspace finished while this worker waited for its lease.
                        return;
                    }

                    leases.Record(watch.Elapsed);
                    if (leased.Count == 0)
                    {
                        return;
                    }

                    foreach (var job in leased)
                    {
                        await queue.CompleteAsync(job.Token, CancellationToken.None);
                        var finished = Interlocked.Increment(ref done[index[job.Job.FairShareKey!]]);
                        var target = index[job.Job.FairShareKey!] == 0 ? profile.FairnessJobsPerWorkspace * 10 : profile.FairnessJobsPerWorkspace;
                        if (finished >= target && snapshot is null)
                        {
                            Interlocked.CompareExchange(ref snapshot, [.. done], null);
                            await stop.CancelAsync();
                        }
                    }
                }
            },
            CancellationToken.None)).ToList();
        await Task.WhenAll(workers);

        await ClearAsync(database, CancellationToken.None);
        var leaseFigures = string.Create(CultureInfo.InvariantCulture, $"{leases.Count} leases, p50 {leases.Percentile(50):F1} ms, p95 {leases.Percentile(95):F1} ms, max {leases.Maximum:F1} ms");
        return new Fairness(snapshot ?? done, enqueueing.Elapsed, leaseFigures);
    }

    private static async Task ClearAsync(string database, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"DELETE FROM jobs WHERE queue = '{FairnessQueue}'; DELETE FROM job_fair_keys WHERE queue = '{FairnessQueue}'", connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed class HostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Scale";

        public string ApplicationName { get; set; } = "PrismRag.LoadTests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
