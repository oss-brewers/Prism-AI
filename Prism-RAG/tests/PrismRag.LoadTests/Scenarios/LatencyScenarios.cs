using System.Net.Http.Json;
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
/// NFR-PERF-002, 003 and 004 under load: the profile's users chat with an assistant on the reference corpus in Naive mode,
/// streamed, with a simulated model whose first token takes 800 ms. The platform's time before the model is the
/// simulated model's receipt of the request less its sending; the time to the first token is the client's; the relay's
/// delay is each token's read less its write, all on the same clock.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ChatLoadScenario(LoadEnvironment environment)
{
    [Fact]
    public async Task Naive_chat_under_load__keeps_its_overhead_time_to_first_token_and_relay_within_the_targets()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 1_000).ToList();
        var recorder = environment.Session.Recorder;
        var firstToken = new LatencyHistogram();
        var overhead = new LatencyHistogram();
        var relay = new LatencyHistogram();

        await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)];
                var result = await recorder.MeasureAsync(operation ?? "chat", next => reference.Workspace.ChatAsync(reference.Assistant, question.Text, next), token);
                if (operation is null && result is { Completed: true })
                {
                    Record(firstToken, result.TimeToFirstToken);
                    Record(overhead, result.OverheadBeforeModel);
                    foreach (var delay in result.RelayDelays)
                    {
                        relay.Record(delay);
                    }
                }
            },
            cancellation);

        var stats = recorder.Stats("chat");
        var report = new LoadReport("chat", environment.Profile);
        report.Gate(Gates.ChatOverheadP95, Percentile(overhead, 95));
        report.Gate(Gates.TimeToFirstTokenP95, Percentile(firstToken, 95));
        report.Gate(Gates.RelayOverheadP95, Percentile(relay, 95));
        report.Note("chat", stats);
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
/// NFR-PERF-005 under load: the profile's users work the management API as a person in the web client would (list and
/// read datasets and documents, create, read, rename and delete an assistant, list an assistant's conversations); the 95th
/// percentile of all of them is gated.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class ManagementApiLoadScenario(LoadEnvironment environment)
{
    private static readonly string[] _operations =
    [
        "management.datasets.list", "management.dataset.get", "management.documents.list", "management.assistant.create",
        "management.assistant.get", "management.assistant.update", "management.assistant.delete", "management.conversations.list",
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
                await workspace.MeasureAsync(Name("management.datasets.list"), HttpMethod.Get, "api/v1/datasets?limit=50", null, token);
                await workspace.MeasureAsync(Name("management.dataset.get"), HttpMethod.Get, $"api/v1/datasets/{reference.Dataset}", null, token);
                await workspace.MeasureAsync(Name("management.documents.list"), HttpMethod.Get, $"api/v1/datasets/{reference.Dataset}/documents?limit=50", null, token);
                var created = await recorder.MeasureAsync(
                    Name("management.assistant.create"),
                    async next =>
                    {
                        using var request = workspace.Request(HttpMethod.Post, "api/v1/assistants");
                        request.Content = JsonContent.Create(new { name = $"load assistant {user}-{iteration}", datasets = new[] { reference.Dataset } });
                        using var client = environment.Session.Client();
                        using var response = await client.SendAsync(request, next);
                        var outcome = Outcome.FromResponse(response);
                        return new Created(outcome, outcome.Kind == OutcomeKind.Ok ? (await response.Content.ReadFromJsonAsync<JsonElement>(next)).GetProperty("id").GetString() : null);
                    },
                    token);
                if (created?.Id is { } id)
                {
                    // A change names the version it was read at (If-Match), as the web client sends it.
                    var read = await recorder.MeasureAsync(
                        Name("management.assistant.get"),
                        async next =>
                        {
                            using var request = workspace.Request(HttpMethod.Get, $"api/v1/assistants/{id}");
                            using var client = environment.Session.Client();
                            using var response = await client.SendAsync(request, next);
                            return new Read(Outcome.FromResponse(response), response.Headers.ETag?.ToString());
                        },
                        token);
                    await recorder.MeasureAsync(
                        Name("management.assistant.update"),
                        async next =>
                        {
                            using var request = workspace.Request(HttpMethod.Put, $"api/v1/assistants/{id}");
                            request.Content = JsonContent.Create(new { name = $"load assistant {user}-{iteration} renamed", datasets = new[] { reference.Dataset } });
                            request.Headers.TryAddWithoutValidation("If-Match", read?.ETag);
                            using var client = environment.Session.Client();
                            using var response = await client.SendAsync(request, next);
                            return Outcome.FromResponse(response);
                        },
                        token);
                    await workspace.MeasureAsync(Name("management.assistant.delete"), HttpMethod.Delete, $"api/v1/assistants/{id}", null, token);
                }

                await workspace.MeasureAsync(Name("management.conversations.list"), HttpMethod.Get, $"api/v1/assistants/{reference.Assistant}/conversations?limit=20", null, token);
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
