using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Prism.Studio.Planes;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.6: the real context plane's new members over HTTP against a stand-in for Prism-RAG's routes: <c>AnswerAsync</c> reads
/// <c>POST /answers</c> as a stream of events and ends on <c>answer.completed</c>, an error event is Prism-RAG's error and a stream cut short is
/// unavailable; a retrieval sends the conversation, the documents and the page; a memory write sends its idempotency key.</summary>
[Trait("Category", "Unit")]
public sealed class ContextPlaneAnswerTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<(string Path, JsonNode Body, string? Accept, string? Key)> _seen = new();
    private WebApplication? _rag;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _rag = builder.Build();
        _rag.MapPost("/rag/v1/answers", async (HttpContext http) =>
        {
            var body = await Read(http);
            http.Response.ContentType = "text/event-stream";
            var question = body["question"]!.GetValue<string>();
            var frames = question switch
            {
                "fail" => "event: error\ndata: {\"code\":\"answer.model_unavailable\",\"detail\":\"No model.\"}\n\n",
                "cut" => "event: content.delta\ndata: {\"text\":\"Half\"}\n\n",
                _ => ": comment\n\nevent: retrieval.completed\ndata: {\"strategy\":\"hybrid\"}\n\nevent: noise\ndata: not json\n\nevent: content.delta\ndata: {\"text\":\"Annual leave\"}\n\n"
                     + "event: answer.completed\ndata: {\"text\":\"Annual leave.\",\"citations\":[],\"sources\":[]}\n\nevent: content.delta\ndata: {\"text\":\"after\"}\n\n",
            };
            await http.Response.WriteAsync(frames);
        });
        _rag.MapPost("/rag/v1/retrieval", async (HttpContext http) =>
        {
            await Read(http);
            return Results.Json(new { chunks = Array.Empty<object>(), strategy = "hybrid" });
        });
        _rag.MapPost("/rag/v1/memories/{id}/messages", async (HttpContext http) =>
        {
            await Read(http);
            return Results.Json(new { memory = "m", messages = new[] { "1" } }, statusCode: 202);
        });
        await _rag.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_rag is not null)
        {
            await _rag.DisposeAsync();
        }
    }

    private async Task<JsonNode> Read(HttpContext http)
    {
        var body = JsonNode.Parse(await new StreamReader(http.Request.Body).ReadToEndAsync(http.RequestAborted))!;
        _seen.Enqueue((http.Request.Path, body, http.Request.Headers.Accept.ToString(), http.Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 } key ? key : null));
        return body;
    }

    private PlaneRig Rig() => PlaneRig.Create(new Uri(_rag!.Urls.First() + "/"));

    [Fact]
    public async Task An_answer_is_read_as_its_events_until_it_completes_with_what_narrows_it()
    {
        await using var rig = Rig();

        var events = new List<ContextAnswerEvent>();
        await foreach (var e in rig.Plane.AnswerAsync(PlaneRig.Ana, "main", new ContextAnswerRequest("leave", ["ds_1"])
        {
            Template = "kb@sha256:1",
            TopN = 4,
            History = [new ContextTurn("user", "Hi")],
            Documents = ["doc_1"],
        }, KnowledgeRig.Ct))
        {
            events.Add(e);
        }

        events.Select(e => e.Type).Should().Equal(ContextAnswerEvents.RetrievalCompleted, ContextAnswerEvents.ContentDelta, ContextAnswerEvents.Completed);
        events[1].Text.Should().Be("Annual leave");
        events[0].Text.Should().BeNull();
        var (path, body, accept, _) = _seen.Single();
        (path, accept).Should().Be(("/rag/v1/answers", "text/event-stream"));
        (body["stream"]!.GetValue<bool>(), body["template"]!.GetValue<string>(), body["settings"]!["topN"]!.GetValue<int>()).Should().Be((true, "kb@sha256:1", 4));
        (body["history"]![0]!["text"]!.GetValue<string>(), body["documents"]![0]!.GetValue<string>()).Should().Be(("Hi", "doc_1"));
    }

    [Fact]
    public async Task An_error_event_is_prism_rags_error_and_a_stream_cut_short_is_unavailable()
    {
        await using var rig = Rig();

        var failed = async () => { await foreach (var _ in rig.Plane.AnswerAsync(PlaneRig.Ana, "main", new ContextAnswerRequest("fail", ["ds_1"]), KnowledgeRig.Ct)) { } };
        var cut = async () => { await foreach (var _ in rig.Plane.AnswerAsync(PlaneRig.Ana, "main", new ContextAnswerRequest("cut", ["ds_1"]), KnowledgeRig.Ct)) { } };

        (await failed.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be("answer.model_unavailable");
        (await cut.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.ContextUnavailable);
    }

    [Fact]
    public async Task A_retrieval_sends_the_conversation_documents_and_page_and_a_memory_write_its_key()
    {
        await using var rig = Rig();
        var memory = Guid.NewGuid().ToString();

        await rig.Plane.RetrieveAsync(PlaneRig.Ana, "main", new ContextRetrievalRequest("leave", ["ds_1"]) { History = [new ContextTurn("assistant", "Yes")], Documents = ["doc_2"], Offset = 10 },
            KnowledgeRig.Ct);
        await rig.Plane.WriteMemoryAsync(PlaneRig.Ana, "main", memory, [new ContextMemoryMessage("user", "Tea.")], "run_1/remember/2/0", KnowledgeRig.Ct);
        await rig.Plane.WriteMemoryAsync(PlaneRig.Ana, "main", memory, [new ContextMemoryMessage("user", "Coffee.")], KnowledgeRig.Ct);
        await rig.Plane.WriteMemoryAsync(PlaneRig.Ana, "main", memory, [], "run_1/remember/3/0", KnowledgeRig.Ct);

        var seen = _seen.ToList();
        seen.Should().HaveCount(3, "a write of no message is not sent");
        (seen[0].Body["offset"]!.GetValue<int>(), seen[0].Body["history"]![0]!["role"]!.GetValue<string>(), seen[0].Body["documents"]![0]!.GetValue<string>())
            .Should().Be((10, "assistant", "doc_2"));
        seen[1].Key.Should().Be("run_1/remember/2/0");
        seen[2].Key.Should().BeNull();
    }
}
