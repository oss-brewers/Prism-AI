using System.Diagnostics;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Api.Tests.Telemetry;

/// <summary>
/// The shape of the traces (NFR-OBS-002, NFR-OBS-003; WP-9.8), read from what the host hands its exporters: a chat turn
/// is one trace from the request through retrieval to the model call, an ingestion run continues the trace of the upload
/// across the queue, and the model calls carry the generative-AI attributes and the workspace.
/// </summary>
[Trait("Category", "Integration")]
[Collection(TelemetryDatabaseCollection.Name)]
public sealed class TraceShapeTests(PostgresFixture server) : IAsyncLifetime
{
    private TelemetryHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await TelemetryHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_retrieval__is_one_trace_spanning_the_search_and_its_model_calls()
    {
        using var owner = await _host.OwnerAsync();
        await _host.UploadAsync(owner, "leave.txt", "Parental leave lasts twenty weeks and may be shared between parents.");
        await _host.SettledAsync(owner);

        var (_, trace) = await _host.AskAsync(owner, "How long is parental leave?");

        // The request's span is recorded when it stops, which can be just after the client has read the response.
        await Eventually.BecomesTrueAsync(
            () => _host.Capture.Trace(trace).Any(IsChat) && _host.Capture.Trace(trace).Any(IsServer),
            "the chat span of the keyword analysis and the request's span",
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);
        var spans = _host.Capture.Trace(trace);
        spans.Should().Contain(span => span.Kind == ActivityKind.Server, "the request starts the trace");
        spans.Should().Contain(span => span.Source.Name == "Prism.Rag.Retrieval" && span.DisplayName == "retrieve");
        spans.Should().Contain(span => Operation(span) == "embeddings", "the question is embedded for retrieval");
        var chat = spans.First(IsChat);
        chat.Source.Name.Should().Be(TelemetryCatalog.GatewayMeter);
        chat.GetTagItem("gen_ai.request.model").Should().Be("scripted-chat");
        chat.GetTagItem("gen_ai.provider.name").Should().Be("scripted", "a model call names its provider");
        chat.GetTagItem("gen_ai.usage.input_tokens").Should().NotBeNull();
        chat.GetTagItem("gen_ai.usage.output_tokens").Should().NotBeNull();
        chat.GetTagItem(TelemetryAttributes.Workspace).Should().Be(_host.Team);

        // Every span of the request belongs to the one trace: the retrieval and the model call are its descendants.
        var ids = spans.Select(span => span.SpanId).ToHashSet();
        var retrieval = spans.First(span => span.DisplayName == "retrieve");
        ids.Should().Contain(retrieval.ParentSpanId);
        ids.Should().Contain(chat.ParentSpanId);
    }

    [Fact]
    public async Task An_ingestion_run__continues_the_trace_of_its_upload_across_the_queue()
    {
        using var owner = await _host.OwnerAsync();
        var (_, trace) = await _host.UploadAsync(owner, "canteen.txt", "The canteen opens at eight and closes at three.");
        (await _host.SettledAsync(owner)).Should().OnlyContain(status => status == "succeeded");

        await Eventually.BecomesTrueAsync(
            () => _host.Capture.Trace(trace).Any(span => span.Source.Name == "Prism.Rag.Jobs") && _host.Capture.Trace(trace).Any(span => Operation(span) == "embeddings") && _host.Capture.Trace(trace).Any(IsServer),
            "the upload's span and the ingestion's job and embedding spans in its trace",
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);
        var spans = _host.Capture.Trace(trace);
        spans.Should().Contain(span => span.Kind == ActivityKind.Server, "the upload starts the trace");
        spans.Where(span => span.Source.Name == "Prism.Rag.Jobs").Should().OnlyContain(span => span.Kind == ActivityKind.Consumer);
        spans.Should().Contain(span => span.Source.Name == "Prism.Rag.Runs", "the run, executed apart from the job that started it, continues the trace");
        var embeddings = spans.First(span => Operation(span) == "embeddings");
        embeddings.GetTagItem("gen_ai.request.model").Should().Be("scripted-embed");
        embeddings.GetTagItem(TelemetryAttributes.Workspace).Should().Be(_host.Team);
    }

    private static string? Operation(Activity span) => span.GetTagItem(TelemetryAttributes.GenAiOperation) as string;

    private static bool IsChat(Activity span) => Operation(span) == "chat";

    private static bool IsServer(Activity span) => span.Kind == ActivityKind.Server;
}
