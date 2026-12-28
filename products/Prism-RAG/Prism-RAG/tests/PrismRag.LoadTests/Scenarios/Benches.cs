using System.Globalization;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>
/// NFR-PERF-001 without contention (WP-4.3's <c>RetrievalLatencyBench</c>): one user asks the reference corpus's
/// questions one after the other. The <c>bench</c> target runs it and compares it with the stored baseline.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class RetrievalLatencyBench(LoadEnvironment environment)
{
    [Fact]
    public async Task One_user__retrieves_within_the_latency_targets()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 220).ToList();
        var recorder = environment.Session.Recorder;

        for (var index = 0; index < questions.Count; index++)
        {
            // The first twenty warm the caches and the connection pool.
            await recorder.MeasureAsync(index < 20 ? "bench.warm-up" : "bench.retrieval", next => reference.Workspace.RetrieveAsync(reference.Dataset, questions[index].Text, next), cancellation);
        }

        var stats = recorder.Stats("bench.retrieval");
        var report = new LoadReport("bench-retrieval-latency", environment.Profile);
        report.Gate(Gates.RetrievalP50, stats.Latency.Percentile(50));
        report.Gate(Gates.RetrievalP95, stats.Latency.Percentile(95));
        report.Gate(Gates.RetrievalP99, stats.Latency.Percentile(99));
        report.Note("retrieval", stats);
        report.Note("corpus.chunks", reference.State.Chunks);
        report.Note("trace", await reference.Workspace.TraceAsync(reference.Dataset, questions[0].Text, cancellation));
        await environment.FinishAsync(report, cancellation);
    }
}

/// <summary>
/// RAG-PERF-6, with NFR-PERF-002 and 004, without contention (WP-4.8's <c>ChatOverheadBench</c>, its name kept): one user's
/// streamed answers from <c>POST /rag/v1/answers</c>, the first token's delay after the model's, the platform's time before
/// the model and the relay's delay on each token.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ChatOverheadBench(LoadEnvironment environment)
{
    [Fact]
    public async Task One_user__waits_on_the_platform_within_the_overhead_and_relay_targets()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 33).ToList();
        var overhead = new LatencyHistogram();
        var relay = new LatencyHistogram();
        var firstToken = new LatencyHistogram();
        var afterModel = new LatencyHistogram();

        for (var index = 0; index < questions.Count; index++)
        {
            var result = await reference.Workspace.AnswerAsync(reference.Dataset, questions[index].Text, cancellation);
            result.Completed.Should().BeTrue("the answer streams to its end ({0})", result.Outcome);
            if (index >= 3)
            {
                ChatLoadScenario.Record(overhead, result.OverheadBeforeModel);
                ChatLoadScenario.Record(firstToken, result.TimeToFirstToken);
                ChatLoadScenario.Record(afterModel, result.FirstTokenAfterModel);
                foreach (var delay in result.RelayDelays)
                {
                    relay.Record(delay);
                }
            }
        }

        var report = new LoadReport("bench-chat-overhead", environment.Profile);
        report.Gate(Gates.AnswerFirstTokenP95, ChatLoadScenario.Percentile(afterModel, 95));
        report.Gate(Gates.ChatOverheadP95, ChatLoadScenario.Percentile(overhead, 95));
        report.Gate(Gates.TimeToFirstTokenP95, ChatLoadScenario.Percentile(firstToken, 95));
        report.Gate(Gates.RelayOverheadP95, ChatLoadScenario.Percentile(relay, 95));
        report.Note("afterModel.p50Ms", Math.Round(ChatLoadScenario.Percentile(afterModel, 50), 1));
        report.Note("overhead.p50Ms", Math.Round(ChatLoadScenario.Percentile(overhead, 50), 1));
        report.Note("relay.p50Ms", Math.Round(ChatLoadScenario.Percentile(relay, 50), 2));
        report.Note("relay.tokens", relay.Count);
        await environment.FinishAsync(report, cancellation);
    }
}

/// <summary>
/// NFR-PERF-010 (WP-3.12's <c>IngestionThroughputBench</c>): text PDFs, General template, one worker, the simulated
/// embedding model answering at once (the target excludes embedding latency). Pages a minute from the first upload to
/// the last document ingested. The layout-aware half (NFR-PERF-011) is <c>PdfLayoutThroughputBench</c> of WP-5.3, which the
/// <c>bench</c> target runs with the layout assets.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class IngestionThroughputBench(LoadEnvironment environment)
{
    [Fact]
    public async Task One_worker__ingests_text_pdfs_at_60_pages_a_minute_or_more()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var profile = environment.Profile;
        if (environment.Deployment.CanScale)
        {
            await environment.Deployment.ScaleAsync(ScaledRole.Worker, 1, cancellation);
        }

        var workspace = await environment.Session.WorkspaceAsync("load throughput", cancellation);
        var dataset = await workspace.DatasetAsync(string.Create(CultureInfo.InvariantCulture, $"load throughput {LoadEnvironment.Time.GetUtcNow():yyyyMMddHHmmss}"), cancellation);
        var pdfs = ReferenceCorpus.TextPdfs(profile.ThroughputPdfs, profile.ThroughputPages, seed: 60).ToList();
        var started = LoadEnvironment.Time.GetTimestamp();

        await workspace.UploadAsync(dataset, pdfs, cancellation, batch: 10, operation: "bench.throughput.upload");
        var state = await workspace.IngestedAsync(dataset, pdfs.Count, TimeSpan.FromMinutes(30), cancellation);

        var elapsed = LoadEnvironment.Time.GetElapsedTime(started);
        var pages = pdfs.Sum(pdf => pdf.Pages);
        var report = new LoadReport("bench-ingestion-throughput", profile);
        report.Gate(Gates.IngestionTextPagesPerMinute, pages / elapsed.TotalMinutes);
        report.Note("pages", pages);
        report.Note("documents", pdfs.Count);
        report.Note("chunks", state.Chunks);
        report.Note("seconds", Math.Round(elapsed.TotalSeconds, 1));
        await workspace.SendAsync(HttpMethod.Delete, $"rag/v1/datasets/{dataset}", null, cancellation);
        await environment.FinishAsync(report, cancellation);
    }
}
