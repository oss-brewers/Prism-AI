using System.Globalization;
using System.Net;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>
/// NFR-SCALE-001 and 002: the API's retrieval throughput at each API replica count of the profile, with users enough to
/// keep every replica busy, against that of one; and the drain rate of an ingestion backlog at each worker count, against
/// that of one. On one machine (the smoke profile) the replicas share its processors, so the figures are reported, not
/// enforced.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class HorizontalScaleScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Throughput__grows_with_the_api_hosts_and_the_drain_rate_with_the_workers()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = environment.Profile;
        var deployment = environment.Deployment;
        deployment.CanScale.Should().BeTrue("the scenario sets the replicas (PRISM_RAG_LOAD_SCALE_COMMAND for a deployment)");
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(profile.Corpus, 1_000).ToList();
        var recorder = environment.Session.Recorder;
        var report = new LoadReport("horizontal-scale", profile);

        var api = new List<(int Replicas, double Throughput)>();
        foreach (var replicas in profile.ApiReplicas)
        {
            await deployment.ScaleAsync(ScaledRole.Api, replicas, cancellation);
            var operation = string.Create(CultureInfo.InvariantCulture, $"scale.api.{replicas}");
            var measured = await environment.RunAsync(
                profile.Users * replicas,
                async (warmUp, user, iteration, token) =>
                {
                    var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)];
                    await recorder.MeasureAsync(warmUp ?? operation, next => reference.Workspace.RetrieveAsync(reference.Dataset, question.Text, next), token);
                },
                cancellation);
            var throughput = recorder.Stats(operation).Succeeded / measured.TotalSeconds;
            api.Add((replicas, throughput));
            report.Note(operation + ".perSecond", Math.Round(throughput, 1));
            report.Note(operation + ".p95Ms", Math.Round(recorder.Stats(operation).Latency.Percentile(95), 1));
        }

        await deployment.ScaleAsync(ScaledRole.Api, 1, cancellation);

        var workers = new List<(int Replicas, double Throughput)>();
        var workspace = await environment.Session.WorkspaceAsync("load scale", cancellation);
        var backlog = ReferenceCorpusSpec.Reference.Scaled(documents: profile.ScaleDocuments, chunksPerDocument: 8);
        foreach (var replicas in profile.WorkerReplicas)
        {
            await deployment.ScaleAsync(ScaledRole.Worker, replicas, cancellation);
            var dataset = await workspace.DatasetAsync(string.Create(CultureInfo.InvariantCulture, $"load scale {replicas} {LoadEnvironment.Time.GetUtcNow():yyyyMMddHHmmss}"), cancellation);
            var started = LoadEnvironment.Time.GetTimestamp();
            await workspace.UploadAsync(dataset, ReferenceCorpus.Generate(backlog with { Seed = backlog.Seed + replicas }), cancellation, operation: "scale.upload");
            await workspace.IngestedAsync(dataset, backlog.Documents, TimeSpan.FromMinutes(60), cancellation);
            var perMinute = backlog.Documents / LoadEnvironment.Time.GetElapsedTime(started).TotalMinutes;
            workers.Add((replicas, perMinute));
            report.Note(string.Create(CultureInfo.InvariantCulture, $"scale.workers.{replicas}.documentsPerMinute"), Math.Round(perMinute, 1));
            await workspace.SendAsync(HttpMethod.Delete, $"api/v1/datasets/{dataset}", null, cancellation);
        }

        await deployment.ScaleAsync(ScaledRole.Worker, 1, cancellation);
        report.Gate(Gates.ApiScaleEfficiency, Measures.ScaleEfficiency(api));
        report.Gate(Gates.WorkerScaleEfficiency, Measures.ScaleEfficiency(workers));
        await environment.FinishAsync(report, cancellation);
    }
}

/// <summary>
/// NFR-SCALE-008: the tenants of the multi-tenant corpus submit their backlogs to one saturated worker, the first all of
/// its backlog before the others start. Until the first backlog is worked off, each workspace must have had at least
/// 1/(2N) of the documents ingested; a queue that served in order of arrival would give the others nothing.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class FairnessScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Under_saturation__every_active_workspace_gets_its_share_of_the_workers()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var tenants = environment.Profile.Tenants;
        if (environment.Deployment.CanScale)
        {
            await environment.Deployment.ScaleAsync(ScaledRole.Worker, 1, cancellation);
        }

        var stamp = LoadEnvironment.Time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var workspaces = new List<(LoadWorkspace Workspace, string Dataset)>();
        for (var index = 0; index < tenants.Workspaces; index++)
        {
            var workspace = await environment.Session.WorkspaceAsync(string.Create(CultureInfo.InvariantCulture, $"load tenant {index:D2}"), cancellation);
            workspaces.Add((workspace, await workspace.DatasetAsync($"load fairness {stamp}", cancellation)));
        }

        var documents = ReferenceCorpus.Generate(tenants with { Seed = tenants.Seed + 8 }).GroupBy(document => document.Workspace).ToList();
        await workspaces[0].Workspace.UploadAsync(workspaces[0].Dataset, documents[0], cancellation, operation: "fairness.upload");
        await Task.WhenAll(workspaces.Skip(1).Select((tenant, index) => tenant.Workspace.UploadAsync(tenant.Dataset, documents[index + 1], cancellation, operation: "fairness.upload")));

        IReadOnlyList<long> done;
        var clock = LoadEnvironment.Time;
        var started = clock.GetTimestamp();
        while (true)
        {
            done = await Task.WhenAll(workspaces.Select(async tenant => (await tenant.Workspace.StateAsync(tenant.Dataset, cancellation)).Succeeded));
            if (done.Any(count => count >= tenants.DocumentsPerWorkspace))
            {
                break;
            }

            clock.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromMinutes(60), "the backlogs drain");
            await Task.Delay(TimeSpan.FromMilliseconds(500), clock, cancellation);
        }

        var report = new LoadReport("fairness", environment.Profile);
        report.Gate(Gates.FairShare, Measures.FairShare([.. done.Select(count => (int)count)]));
        report.Note("workspaces", tenants.Workspaces);
        report.Note("documentsPerWorkspace", tenants.DocumentsPerWorkspace);
        report.Note("doneWhenTheFirstFinished", string.Join(", ", done));
        foreach (var tenant in workspaces)
        {
            await tenant.Workspace.SendAsync(HttpMethod.Delete, $"api/v1/datasets/{tenant.Dataset}", null, cancellation);
        }

        await environment.FinishAsync(report, cancellation);
    }
}

/// <summary>
/// NFR-SCALE-009: with the management rate limit at the profile's steady rate, a steady load of retrievals, reads and
/// uploads, then ten times as much for a while. No request may fail with a server error; what the platform does not take
/// is refused with 429 and <c>Retry-After</c>, or queued (the uploads); the hosts' memory stays within its limit.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class BurstScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task A_ten_times_burst__is_queued_or_refused_with_retry_after__within_the_memory_limit()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = environment.Profile;
        var session = environment.Session;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(profile.Corpus, 1_000).ToList();
        var workspace = await session.WorkspaceAsync("load burst", cancellation);
        var dataset = await workspace.DatasetAsync(string.Create(CultureInfo.InvariantCulture, $"load burst {LoadEnvironment.Time.GetUtcNow():yyyyMMddHHmmss}"), cancellation);
        var recorder = session.Recorder;

        // A request of the mix: four retrievals and four reads to each upload of one small document.
        async Task StepAsync(string phase, long number, CancellationToken token)
        {
            switch (number % 9)
            {
                case 0:
                    var document = ReferenceCorpus.Markdown((int)number, sections: 2, seed: 9) with { FileName = string.Create(CultureInfo.InvariantCulture, $"burst-{phase}-{number:D6}.md") };
                    await recorder.MeasureAsync($"burst.{phase}", next => workspace.UploadBatchAsync(dataset, [document], next), token);
                    break;
                case < 5:
                    await recorder.MeasureAsync($"burst.{phase}", next => reference.Workspace.RetrieveAsync(reference.Dataset, questions[(int)(number % questions.Count)].Text, next), token);
                    break;
                default:
                    await reference.Workspace.MeasureAsync($"burst.{phase}", HttpMethod.Get, $"api/v1/datasets/{reference.Dataset}/documents?limit=20", null, token);
                    break;
            }
        }

        await session.SetRateLimitAsync(profile.BurstBase * 60, cancellation);
        var peak = new List<ResourceSample>();
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var sampler = SampleAsync(environment.Deployment.Probes, peak, sampling.Token);
        try
        {
            // The two keys of the mix share the limit's rate, a minute each; the steady load is within it.
            await LoadDriver.RunOpenLoopAsync(profile.BurstBase, profile.MeasureFor, 1_000, (number, token) => StepAsync("steady", number, token), LoadEnvironment.Time, cancellation);
            var burst = await LoadDriver.RunOpenLoopAsync(profile.BurstBase * profile.BurstFactor, profile.MeasureFor / 2, 5_000, (number, token) => StepAsync("burst", number, token), LoadEnvironment.Time, cancellation);
            burst.Shed.Should().Be(0, "the driver offers the whole burst");
        }
        finally
        {
            await sampling.CancelAsync();
            await sampler;
            await session.SetRateLimitAsync(LoadSession.RunRateLimit, CancellationToken.None);
        }

        var steady = recorder.Stats("burst.steady");
        var excess = recorder.Stats("burst.burst");
        var state = await workspace.StateAsync(dataset, cancellation);
        var report = new LoadReport("burst", profile);
        report.Gate(Gates.BurstServerErrors, steady.ServerErrors + excess.ServerErrors);
        report.Gate(Gates.BurstRetryAfter, excess.Throttled == 0 ? 1 : (double)excess.ThrottledWithRetryAfter / excess.Throttled);
        report.Gate(Gates.BurstMemory, peak.Where(sample => sample.LimitBytes is > 0).Select(sample => sample.MemoryBytes / sample.LimitBytes!.Value).DefaultIfEmpty(double.NaN).Max());
        report.Note("steady", steady);
        report.Note("burst", excess);
        report.Note("burst.perSecond", profile.BurstBase * profile.BurstFactor);
        report.Note("uploads.accepted", state.Succeeded);
        report.Note("peak.memoryMiB", Math.Round(peak.Select(sample => sample.MemoryBytes).DefaultIfEmpty(0).Max() / (1024 * 1024), 1));
        await environment.FinishAsync(report, cancellation);
        excess.Throttled.Should().BeGreaterThan(0, "a burst of ten times the limit is refused in part");
        (steady.ClientErrors + steady.Exceptions + excess.ClientErrors + excess.Exceptions).Should().Be(0, string.Join("; ", steady.Errors.Keys.Concat(excess.Errors.Keys)));
    }

    private static async Task SampleAsync(IReadOnlyList<IResourceProbe> probes, List<ResourceSample> samples, CancellationToken cancellationToken)
    {
        var started = LoadEnvironment.Time.GetTimestamp();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                foreach (var probe in probes)
                {
                    samples.Add(await probe.SampleAsync(LoadEnvironment.Time.GetElapsedTime(started), settle: false, cancellationToken));
                }

                await Task.Delay(TimeSpan.FromSeconds(1), LoadEnvironment.Time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The burst is over.
        }
    }
}

/// <summary>
/// NFR-SCALE-006: the profile's streams opened on the API over the first half of the hold, each held open by the
/// simulated model for the profile's time; every one must stay open to its end, and the run counts the most open at once
/// per API host.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ConcurrentStreamsScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Many_streams_at_once__all_stay_open_to_their_end()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = environment.Profile;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(profile.Corpus, profile.Streams).ToList();
        var recorder = environment.Session.Recorder;
        var hold = string.Create(CultureInfo.InvariantCulture, $"[hold:{(int)profile.StreamHold.TotalMilliseconds}]");
        var clock = LoadEnvironment.Time;
        var open = new System.Collections.Concurrent.ConcurrentBag<(long From, long To)>();

        // The streams open over the first half of the hold, as people arrive, and so are all open in its second half; a
        // thousand questions in the same millisecond would measure a thousand retrievals at once, not open streams.
        var ramp = profile.StreamHold / 2 / profile.Streams;
        var results = await Task.WhenAll(questions.Select((question, index) => Task.Run(
            async () => await recorder.MeasureAsync(
                "streams",
                async token =>
                {
                    await Task.Delay(ramp * index, clock, token);
                    var sent = clock.GetTimestamp();
                    var result = await reference.Workspace.ChatAsync(reference.Assistant, $"{question.Text} {hold}", token);
                    if (result.TimeToFirstToken is { } first)
                    {
                        // Open from its first token to its end.
                        open.Add((sent + (long)(first.TotalSeconds * clock.TimestampFrequency), clock.GetTimestamp()));
                    }

                    return result;
                },
                cancellation),
            cancellation)));

        var completed = results.Count(result => result is { Completed: true });
        var peak = Overlap(open);
        var report = new LoadReport("streams", profile);
        report.Gate(Gates.StreamsHeld, (double)completed / profile.Streams);
        report.Gate(Gates.StreamsPerHost, (double)peak / environment.Deployment.ApiAddresses.Count);
        report.Note("streams", recorder.Stats("streams"));
        report.Note("heldSeconds", profile.StreamHold.TotalSeconds);
        report.Note("peakOpen", peak);
        report.Note("failures", string.Join("; ", results.Where(result => result is not { Completed: true }).Select(result => result?.Error ?? result?.Outcome.Status?.ToString() ?? "no response").Distinct().Take(5)));
        await environment.FinishAsync(report, cancellation);
        results.Where(result => result?.Outcome.Status == HttpStatusCode.TooManyRequests).Should().BeEmpty("streams are not rate limited at this count");
    }

    // The most intervals open at one moment.
    private static int Overlap(IEnumerable<(long From, long To)> intervals)
    {
        var edges = intervals.SelectMany(interval => new[] { (At: interval.From, Change: 1), (At: interval.To, Change: -1) }).OrderBy(edge => edge.At).ThenBy(edge => edge.Change);
        int open = 0, peak = 0;
        foreach (var edge in edges)
        {
            open += edge.Change;
            peak = Math.Max(peak, open);
        }

        return peak;
    }
}
