using System.Globalization;
using System.Text.Json;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scale;

/// <summary>
/// Sustained ingestion with autoscaled workers (WP-10.4; NFR-SCALE-002, design 07 §10.3): documents arrive at the profile's
/// rate, more than one worker ingests, for the profile's time; the ingestion queue's length and its oldest job's age are
/// read from the system status every two seconds. On a deployment the run starts itself, the run's autoscaler applies the
/// Scale profile's rule (<see cref="AutoscalePolicy"/>, as KEDA does) to the in-process workers; on a deployment of the
/// Scale profile (<c>PRISM_RAG_SCALE_AUTOSCALER=external</c>), KEDA scales and the run counts the workers the status lists.
/// The oldest job's age must stay within the profile's bound for the whole run, the workers must have scaled out, and every
/// document must be ingested by the end.
/// </summary>
[Trait("Category", "Scale")]
public sealed class ScaleIngestionScenario
{
    private const string Queue = "ingestion";

    [Fact]
    public async Task Sustained_ingestion_with_autoscaled_workers__keeps_the_queue_age_bounded()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = ScaleProfile.FromEnvironment();
        var rate = double.TryParse(Environment.GetEnvironmentVariable("PRISM_RAG_SCALE_INGESTION_RATE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var configured) ? configured : profile.IngestionRate;
        var external = Environment.GetEnvironmentVariable("PRISM_RAG_SCALE_AUTOSCALER") is "external";
        var report = profile.Report("scale-ingestion");
        await using var deployment = await LoadDeployments.StartAsync(LoadProfile.Smoke with { ModelEmbeddingLatency = profile.EmbeddingLatency }, cancellation);
        await using var session = await LoadSession.OpenAsync(deployment, cancellation);
        if (!external && !deployment.CanScale)
        {
            Assert.Skip("The deployment cannot be scaled by the run: set PRISM_RAG_SCALE_AUTOSCALER=external for one whose own autoscaler scales it.");
        }

        var workspace = await session.WorkspaceAsync("scale ingestion", cancellation);
        var dataset = await workspace.DatasetAsync(string.Create(CultureInfo.InvariantCulture, $"scale ingestion {TimeProvider.System.GetUtcNow():yyyyMMddHHmmss}"), cancellation);
        var policy = new AutoscalePolicy(profile.IngestionWorkers.Minimum, profile.IngestionWorkers.Maximum, profile.AutoscaleTarget, profile.AutoscaleCooldown);
        var autoscaler = new QueueAutoscaler(policy, TimeProvider.System);
        var workers = policy.Minimum;
        if (!external)
        {
            await deployment.ScaleAsync(ScaledRole.Worker, workers, cancellation);
        }

        var samples = new List<(TimeSpan At, long Jobs, double Age, int Workers)>();
        var started = TimeProvider.System.GetTimestamp();
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var lastScale = TimeSpan.Zero;
        var sampler = Task.Run(
            async () =>
            {
                try
                {
                    while (!sampling.IsCancellationRequested)
                    {
                        var (jobs, age, listed) = await ReadQueueAsync(session, sampling.Token);
                        var at = TimeProvider.System.GetElapsedTime(started);
                        if (external)
                        {
                            workers = listed;
                        }
                        else if (at - lastScale >= profile.AutoscaleInterval)
                        {
                            lastScale = at;
                            var next = autoscaler.Next(workers, jobs);
                            if (next != workers)
                            {
                                await deployment.ScaleAsync(ScaledRole.Worker, next, sampling.Token);
                                workers = next;
                            }
                        }

                        lock (samples)
                        {
                            samples.Add((at, jobs, age, workers));
                        }

                        await Task.Delay(TimeSpan.FromSeconds(2), TimeProvider.System, sampling.Token);
                    }
                }
                catch (OperationCanceledException) when (sampling.IsCancellationRequested)
                {
                    // The run is over.
                }
            },
            CancellationToken.None);

        var uploaded = 0L;
        var offered = await LoadDriver.RunOpenLoopAsync(
            rate,
            profile.IngestionFor,
            200,
            async (number, token) =>
            {
                var document = ReferenceCorpus.Markdown((int)number, sections: 8, seed: 41) with { FileName = string.Create(CultureInfo.InvariantCulture, $"scale-{number:D7}.md") };
                var outcome = await session.Recorder.MeasureAsync("ingestion.upload", next => workspace.UploadBatchAsync(dataset, [document], next), token);
                if (outcome?.Kind == OutcomeKind.Ok)
                {
                    Interlocked.Increment(ref uploaded);
                }
            },
            TimeProvider.System,
            cancellation);
        var loadEnded = TimeProvider.System.GetElapsedTime(started);

        // Every document ends ingested or failed, or the bound runs out three times over.
        IngestionState state;
        while (true)
        {
            state = await workspace.StateAsync(dataset, cancellation);
            if (state.Succeeded + state.Failed >= Interlocked.Read(ref uploaded) || TimeProvider.System.GetElapsedTime(started) - loadEnded > profile.QueueAgeBound * 3)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), TimeProvider.System, cancellation);
        }

        var drained = TimeProvider.System.GetElapsedTime(started) - loadEnded;
        await sampling.CancelAsync();
        await sampler;
        if (!external)
        {
            await deployment.ScaleAsync(ScaledRole.Worker, 1, CancellationToken.None);
        }

        List<(TimeSpan At, long Jobs, double Age, int Workers)> taken;
        lock (samples)
        {
            taken = [.. samples];
        }

        var during = taken.Where(sample => sample.At <= loadEnded).ToList();
        var secondHalf = during.Where(sample => sample.At >= loadEnded / 2).ToList();
        var ageGate = Gates.IngestionQueueAge with { Threshold = profile.QueueAgeBound.TotalSeconds };
        report.Gate(ageGate, taken.Count == 0 ? double.NaN : taken.Max(sample => sample.Age));
        report.Gate(Gates.IngestionScaledOut, taken.Count == 0 ? double.NaN : taken.Max(sample => sample.Workers));
        report.Gate(Gates.IngestionLost, Interlocked.Read(ref uploaded) - state.Succeeded);
        report.Note("rate.perSecond", rate);
        report.Note("embeddingLatencyMs", profile.EmbeddingLatency.TotalMilliseconds);
        report.Note("load.seconds", Math.Round(loadEnded.TotalSeconds, 1));
        report.Note("offered", offered.Offered);
        report.Note("shed", offered.Shed);
        report.Note("uploaded", Interlocked.Read(ref uploaded));
        report.Note("ingested", state.Succeeded);
        report.Note("failed", state.Failed);
        report.Note("chunks", state.Chunks);
        report.Note("drainedSecondsAfterLoad", Math.Round(drained.TotalSeconds, 1));
        report.Note("autoscaler", external ? "the deployment's (KEDA)" : string.Create(CultureInfo.InvariantCulture, $"in-process workers {policy.Minimum}–{policy.Maximum}, {policy.TargetPerWorker} jobs a worker, every {profile.AutoscaleInterval.TotalSeconds} s, down after {policy.Stabilisation.TotalSeconds} s"));
        report.Note("age.maxSeconds", taken.Count == 0 ? 0 : taken.Max(sample => sample.Age));
        report.Note("age.secondHalfMaxSeconds", secondHalf.Count == 0 ? 0 : secondHalf.Max(sample => sample.Age));
        report.Note("jobs.max", taken.Count == 0 ? 0 : taken.Max(sample => sample.Jobs));
        report.Note("jobs.secondHalfMean", secondHalf.Count == 0 ? 0 : Math.Round(secondHalf.Average(sample => sample.Jobs), 1));
        report.Note("workers.max", taken.Count == 0 ? 0 : taken.Max(sample => sample.Workers));
        report.Note("workers.secondHalfMean", secondHalf.Count == 0 ? 0 : Math.Round(secondHalf.Average(sample => sample.Workers), 2));
        report.Note("ingested.perMinute", Math.Round(state.Succeeded / (loadEnded + drained).TotalMinutes, 1));
        report.Note("upload", session.Recorder.Stats("ingestion.upload"));
        report.Note("samples", string.Join(" ", taken.Where((_, index) => index % 5 == 0).Select(sample => string.Create(CultureInfo.InvariantCulture, $"{sample.At.TotalSeconds:F0}s:{sample.Jobs}j/{sample.Age:F0}s/{sample.Workers}w"))));
        await ScaleReports.FinishAsync(report, cancellation);
    }

    // The ingestion queue's jobs (ready, leased and delayed: what KEDA's query counts), its oldest ready job's age, and the
    // running hosts that serve it.
    private static async Task<(long Jobs, double Age, int Workers)> ReadQueueAsync(LoadSession session, CancellationToken cancellationToken)
    {
        var status = await session.AdministerAsync(HttpMethod.Get, "api/v1/admin/status", null, null, cancellationToken);
        long jobs = 0;
        double age = 0;
        foreach (var queue in status.GetProperty("queues").EnumerateArray().Where(queue => queue.GetProperty("queue").GetString() == Queue))
        {
            jobs = queue.GetProperty("ready").GetInt64() + queue.GetProperty("leased").GetInt64() + queue.GetProperty("delayed").GetInt64();
            age = queue.TryGetProperty("oldestReadySeconds", out var oldest) && oldest.ValueKind == JsonValueKind.Number ? oldest.GetDouble() : 0;
        }

        var workers = status.GetProperty("hosts").EnumerateArray().Count(host =>
            host.GetProperty("state").GetString() == "running"
            && host.TryGetProperty("queues", out var queues) && queues.ValueKind == JsonValueKind.Object && queues.TryGetProperty(Queue, out _));
        return (jobs, age, workers);
    }
}
