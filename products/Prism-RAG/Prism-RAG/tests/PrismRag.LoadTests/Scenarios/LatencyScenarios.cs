using System.Globalization;
using System.Text.Json;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>
/// NFR-PERF-001 under load: the profile's users ask hybrid retrievals of the reference corpus (64 candidates, no
/// reranker) one after the other for the profile's time; the 50th, 95th and 99th percentiles are gated.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class RetrievalLoadScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Hybrid_retrieval_under_load__meets_the_latency_targets()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 1_000).ToList();
        var recorder = environment.Session.Recorder;

        var measured = await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)];
                await recorder.MeasureAsync(operation ?? "retrieval", next => reference.Workspace.RetrieveAsync(reference.Dataset, question.Text, next), token);
            },
            cancellation);

        var stats = recorder.Stats("retrieval");
        var report = new LoadReport("retrieval", environment.Profile);
        report.Gate(Gates.RetrievalP50, stats.Latency.Percentile(50));
        report.Gate(Gates.RetrievalP95, stats.Latency.Percentile(95));
        report.Gate(Gates.RetrievalP99, stats.Latency.Percentile(99));
        report.Note("retrieval", stats);
        report.Note("users", environment.Profile.Users);
        report.Note("perSecond", Math.Round(stats.Succeeded / measured.TotalSeconds, 1));
        report.Note("corpus.documents", reference.State.Succeeded);
        report.Note("corpus.chunks", reference.State.Chunks);
        report.Note("emptyRetrievals", reference.Workspace.EmptyRetrievals);
        await environment.FinishAsync(report, cancellation);
        stats.ErrorRate.Should().Be(0, "every retrieval answers: {0}", string.Join("; ", stats.Errors.Keys));
    }
}

/// <summary>
/// An answer's first token under load (RAG-PERF-6; NFR-PERF-002, 003 and 004 as the platform measured them): the
/// profile's users ask <c>POST /rag/v1/answers</c> of the reference corpus, streamed, with a simulated model behind Prism
/// Gateway whose first token takes 800 ms. The time before the model is the simulated model's receipt of the request less
/// its sending; the time to the first token is the client's; the relay's delay is each token's read less its write, the
/// first token's being RAG-PERF-6's, all on the same clock. The class keeps its name, which the reports and the
/// documentation use; its report is still <c>chat</c>.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ChatLoadScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Streamed_answers_under_load__keep_their_first_token_overhead_and_relay_within_the_targets()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 1_000).ToList();
        var recorder = environment.Session.Recorder;
        var firstToken = new LatencyHistogram();
        var overhead = new LatencyHistogram();
        var relay = new LatencyHistogram();
        var afterModel = new LatencyHistogram();

        await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)];
                var result = await recorder.MeasureAsync(operation ?? "answer", next => reference.Workspace.AnswerAsync(reference.Dataset, question.Text, next), token);
                if (operation is null && result is { Completed: true })
                {
                    Record(firstToken, result.TimeToFirstToken);
                    Record(overhead, result.OverheadBeforeModel);
                    Record(afterModel, result.FirstTokenAfterModel);
                    foreach (var delay in result.RelayDelays)
                    {
                        relay.Record(delay);
                    }
                }
            },
            cancellation);

        var stats = recorder.Stats("answer");
        var report = new LoadReport("chat", environment.Profile);
        report.Gate(Gates.AnswerFirstTokenP95, Percentile(afterModel, 95));
        report.Gate(Gates.ChatOverheadP95, Percentile(overhead, 95));
        report.Gate(Gates.TimeToFirstTokenP95, Percentile(firstToken, 95));
        report.Gate(Gates.RelayOverheadP95, Percentile(relay, 95));
        report.Note("answer", stats);
        report.Note("afterModel.p50Ms", Math.Round(Percentile(afterModel, 50), 1));
        report.Note("overhead.p50Ms", Math.Round(Percentile(overhead, 50), 1));
        report.Note("firstToken.p50Ms", Math.Round(Percentile(firstToken, 50), 1));
        report.Note("relay.p50Ms", Math.Round(Percentile(relay, 50), 2));
        report.Note("relay.tokens", relay.Count);
        report.Note("model.firstTokenMs", environment.Profile.ModelFirstToken.TotalMilliseconds);
        report.Note("users", environment.Profile.Users);
        await environment.FinishAsync(report, cancellation);
        stats.ErrorRate.Should().Be(0, "every answer streams to its end: {0}", string.Join("; ", stats.Errors.Keys));
    }

    internal static void Record(LatencyHistogram histogram, TimeSpan? value)
    {
        if (value is { } measured)
        {
            histogram.Record(measured);
        }
    }

    internal static double Percentile(LatencyHistogram histogram, double percent) => histogram.Count == 0 ? double.NaN : histogram.Percentile(percent);
}

/// <summary>
/// NFR-PERF-005 (RAG-PERF-2) under load: the profile's users work the management API as an administrator in a client
/// would: list and read datasets, documents, templates and API keys; create a dataset that pins the corpus's template,
/// read it, change its description with the version it was read at, and delete it. The 95th percentile of all of them is gated.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ManagementApiLoadScenario(LoadEnvironment environment)
{
    private static readonly string[] _operations =
    [
        "management.datasets.list", "management.dataset.get", "management.documents.list", "management.templates.list",
        "management.template.get", "management.apikeys.list", "management.dataset.create", "management.dataset.read",
        "management.dataset.update", "management.dataset.delete",
    ];

    [Fact]
    public async Task Management_requests_under_load__answer_within_200_ms_at_the_95th_percentile()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var workspace = reference.Workspace;
        var recorder = environment.Session.Recorder;

        await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                string Name(string name) => operation ?? name;
                await workspace.MeasureAsync(Name("management.datasets.list"), HttpMethod.Get, "rag/v1/datasets?limit=50", null, token);
                await workspace.MeasureAsync(Name("management.dataset.get"), HttpMethod.Get, $"rag/v1/datasets/{reference.Dataset}", null, token);
                await workspace.MeasureAsync(Name("management.documents.list"), HttpMethod.Get, $"rag/v1/datasets/{reference.Dataset}/documents?limit=50", null, token);
                await workspace.MeasureAsync(Name("management.templates.list"), HttpMethod.Get, "rag/v1/templates?kind=ingestion", null, token);
                await workspace.MeasureAsync(Name("management.template.get"), HttpMethod.Get, $"rag/v1/templates/ingestion/{reference.Template}", null, token);
                await workspace.MeasureAsync(Name("management.apikeys.list"), HttpMethod.Get, "rag/v1/api-keys", null, token);
                var created = await recorder.MeasureAsync(
                    Name("management.dataset.create"),
                    async next =>
                    {
                        using var request = workspace.Request(HttpMethod.Post, "rag/v1/datasets");
                        request.Content = JsonContent.Create(new { name = string.Create(CultureInfo.InvariantCulture, $"load management {user}-{iteration}-{Guid.CreateVersion7():N}"), templates = new[] { reference.Template } });
                        using var client = environment.Session.Client();
                        using var response = await client.SendAsync(request, next);
                        var outcome = Outcome.FromResponse(response);
                        return new Created(outcome, outcome.Kind == OutcomeKind.Ok ? (await response.Content.ReadFromJsonAsync<JsonElement>(next)).GetProperty("id").GetString() : null);
                    },
                    token);
                if (created?.Id is { } id)
                {
                    // A change names the version it was read at (If-Match), as a client sends it.
                    var read = await recorder.MeasureAsync(
                        Name("management.dataset.read"),
                        async next =>
                        {
                            using var request = workspace.Request(HttpMethod.Get, $"rag/v1/datasets/{id}");
                            using var client = environment.Session.Client();
                            using var response = await client.SendAsync(request, next);
                            return new Read(Outcome.FromResponse(response), response.Headers.ETag?.ToString());
                        },
                        token);
                    await recorder.MeasureAsync(
                        Name("management.dataset.update"),
                        async next =>
                        {
                            using var request = workspace.Request(HttpMethod.Patch, $"rag/v1/datasets/{id}");
                            request.Content = JsonContent.Create(new { description = string.Create(CultureInfo.InvariantCulture, $"renamed by load user {user}, iteration {iteration}") });
                            request.Headers.TryAddWithoutValidation("If-Match", read?.ETag);
                            using var client = environment.Session.Client();
                            using var response = await client.SendAsync(request, next);
                            return Outcome.FromResponse(response);
                        },
                        token);
                    await workspace.MeasureAsync(Name("management.dataset.delete"), HttpMethod.Delete, $"rag/v1/datasets/{id}", null, token);
                }
            },
            cancellation);

        var all = new LatencyHistogram();
        var report = new LoadReport("management", environment.Profile);
        foreach (var name in _operations)
        {
            var stats = recorder.Stats(name);
            all.Add(stats.Latency);
            report.Note(name, stats);
        }

        report.Gate(Gates.ManagementP95, ChatLoadScenario.Percentile(all, 95));
        report.Note("users", environment.Profile.Users);
        await environment.FinishAsync(report, cancellation);
        _operations.Select(name => recorder.Stats(name)).Should().AllSatisfy(stats => stats.ErrorRate.Should().Be(0, string.Join("; ", stats.Errors.Keys)));
    }

    private sealed record Created(Outcome Outcome, string? Id) : IMeasured;

    private sealed record Read(Outcome Outcome, string? ETag) : IMeasured;
}
