using System.Globalization;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>
/// The soak (WP-9.9; design 10 §9): a mixed workload for the profile's soak time, an hour weekly and 72 hours before a
/// release on the scale profile. The hosts' memory and handles are sampled throughout; after the warm-up neither may
/// rise by more than a tenth of its median over the run, and failed requests stay within the error budget.
/// </summary>
[Trait("Category", "Soak")]
[Collection(LoadCollection.Name)]
public sealed class SoakScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task A_mixed_workload_for_the_soak_time__shows_no_upward_memory_or_handle_trend_and_stays_within_the_error_budget()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = environment.Profile;
        var reference = await environment.ReferenceAsync(cancellation);
        // A set of questions the run goes through many times, so that the caches keyed by question are full by the end of
        // the warm-up; a rise after it is then not a cache filling.
        var questions = ReferenceCorpus.Questions(profile.Corpus, 200).ToList();
        var workspace = await environment.Session.WorkspaceAsync("load soak", cancellation);
        var dataset = await workspace.DatasetAsync(string.Create(CultureInfo.InvariantCulture, $"load soak {LoadEnvironment.Time.GetUtcNow():yyyyMMddHHmmss}"), cancellation);
        var recorder = environment.Session.Recorder;
        var samples = new List<ResourceSample>();
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var sampler = SampleAsync(environment.Deployment.Probes, profile.SoakSample, samples, sampling.Token);
        long uploads = 0;

        // Of twenty steps: ten retrievals, four answers, five management reads and one upload of a small document, which
        // the soak's own dataset keeps; it is deleted at the end.
        await LoadDriver.RunClosedLoopAsync(
            profile.Users,
            LoadPhase.ForDuration(profile.SoakDuration),
            async (user, iteration, token) =>
            {
                var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)].Text;
                switch (((user * 3) + iteration) % 20)
                {
                    case < 10:
                        await recorder.MeasureAsync("soak.retrieval", next => reference.Workspace.RetrieveAsync(reference.Dataset, question, next), token);
                        break;
                    case < 14:
                        await recorder.MeasureAsync("soak.chat", next => reference.Workspace.AnswerAsync(reference.Dataset, question, next), token);
                        break;
                    case < 19:
                        await reference.Workspace.MeasureAsync("soak.management", HttpMethod.Get, $"rag/v1/datasets/{reference.Dataset}/documents?limit=20", null, token);
                        break;
                    default:
                        var number = (int)Interlocked.Increment(ref uploads);
                        var document = ReferenceCorpus.Markdown(number, sections: 2, seed: 72) with { FileName = string.Create(CultureInfo.InvariantCulture, $"soak-{number:D7}.md") };
                        await recorder.MeasureAsync("soak.upload", next => workspace.UploadBatchAsync(dataset, [document], next), token);
                        break;
                }
            },
            LoadEnvironment.Time,
            cancellation);

        await sampling.CancelAsync();
        await sampler;
        var operations = new[] { "soak.retrieval", "soak.chat", "soak.management", "soak.upload" }.Select(recorder.Stats).ToList();
        var attempts = operations.Sum(stats => stats.Attempts);
        var errors = operations.Sum(stats => stats.ClientErrors + stats.ServerErrors + stats.Exceptions);
        var report = new LoadReport("soak", profile);
        foreach (var host in samples.GroupBy(sample => sample.Host))
        {
            var series = host.OrderBy(sample => sample.At).ToList();
            var memory = Trend.Evaluate([.. series.Select(sample => (sample.At, sample.Retained))]);
            report.Gate(Gates.SoakMemoryGrowth, memory.RelativeGrowth);
            report.Note($"{host.Key}.memory.medianMiB", Math.Round(memory.Median / (1024 * 1024), 1));
            report.Note($"{host.Key}.memory.slopeMiBPerHour", Math.Round(memory.SlopePerHour / (1024 * 1024), 2));
            if (series.All(sample => sample.Handles is not null))
            {
                var handles = Trend.Evaluate([.. series.Select(sample => (sample.At, sample.Handles!.Value))]);
                report.Gate(Gates.SoakHandleGrowth, handles.RelativeGrowth);
                report.Note($"{host.Key}.handles.median", handles.Median);
            }
        }

        report.Gate(Gates.SoakErrorRate, attempts == 0 ? double.NaN : (double)errors / attempts);
        report.Note("duration", profile.SoakDuration.ToString("c", CultureInfo.InvariantCulture));
        report.Note("samples", samples.Count);
        foreach (var (name, stats) in new[] { "retrieval", "chat", "management", "upload" }.Zip(operations))
        {
            report.Note($"soak.{name}", stats);
        }

        await workspace.SendAsync(HttpMethod.Delete, $"rag/v1/datasets/{dataset}", null, cancellation);
        await environment.FinishAsync(report, cancellation);
    }

    private static async Task SampleAsync(IReadOnlyList<IResourceProbe> probes, TimeSpan every, List<ResourceSample> samples, CancellationToken cancellationToken)
    {
        var started = LoadEnvironment.Time.GetTimestamp();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                foreach (var probe in probes)
                {
                    samples.Add(await probe.SampleAsync(LoadEnvironment.Time.GetElapsedTime(started), settle: true, cancellationToken));
                }

                await Task.Delay(every, LoadEnvironment.Time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The soak is over.
        }
    }
}
