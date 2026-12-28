using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Apps.OpenAi;
using Prism.Studio.Apps.Running;

namespace Prism.Studio.Apps.Tests.OpenAi;

/// <summary>Studio's events as OpenAI's shapes (T9.5; L07, section 9), over the events the projectors give.</summary>
internal static class Scripts
{
    public static readonly RunId Run = new("run_01JG7QX");

    public static readonly WorkspaceId Acme = new("acme");

    public static StudioEvent E(string type, object data, string id = "1.0") => new(id, type, JsonSerializer.SerializeToElement(data));

    public static StudioEvent Delta(string text, string type = "content.delta") => new(string.Empty, type, JsonSerializer.SerializeToElement(new { text }));

    public static OpenAiTurn Turn(bool inline = true, bool reasoning = false) => new() { Model = "app/answers", Slug = "answers", Text = "Hours?", InlineCitations = inline, IncludeReasoning = reasoning };

    public static IReadOnlyList<StudioEvent> WithTool() =>
    [
        E("run.started", new { runId = Run.Value }),
        Delta("Look it up ", "reasoning.delta"),
        Delta("first.", "reasoning.delta"),
        E("tool.started", new { toolCallId = "call-1", name = "search", arguments = new { q = "hours" } }),
        E("tool.completed", new { toolCallId = "call-1", status = "ok", result = "9 to 5" }),
        Delta("Open "),
        Delta("9 to 5 [ID:1]."),
        E("usage", new { usage = new { inputTokens = 10, outputTokens = 5 }, cost = 0.01m }),
        E("citations", new { citations = new[] { new { start = 0, end = 12, sources = new[] { 1 } } }, sources = new[] { new { id = 1, documentName = "Hours.pdf" } } }),
        E("message.completed", new { text = "Open 9 to 5." }),
        E("run.completed", new { runId = Run.Value }),
    ];

    public static string Body(Microsoft.AspNetCore.Http.IResult result)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.RequestServices = new ServiceCollection().AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance).BuildServiceProvider();
        using var body = new MemoryStream();
        context.Response.Body = body;
        result.ExecuteAsync(context).GetAwaiter().GetResult();
        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    public static List<JsonElement> Data(IEnumerable<string> frames) =>
        [.. frames.SelectMany(f => f.Split('\n')).Where(l => l.StartsWith("data: {", StringComparison.Ordinal)).Select(l => JsonElement.Parse(l[6..]))];
}

/// <summary>T9.5: a run as a chat completion: the deltas as chunks, the citations inline as <c>[n]</c> with the structured form in
/// <c>prism.citations</c>, reasoning only when asked for, <c>usage</c> from the run, a parked run's request in <c>prism.pending</c>, and a failure as
/// OpenAI's error object with the run's code.</summary>
[Trait("Category", "Unit")]
public sealed class ChatCompletionWriterTests
{
    private static (ChatCompletionWriter Writer, List<string> Frames) Read(IReadOnlyList<StudioEvent> events, OpenAiTurn turn, RunComponent component = RunComponent.Agents)
    {
        var writer = new ChatCompletionWriter(turn, new OpenAiAnswer(Scripts.Run, null, Scripts.Acme, component), 1_765_000_000);
        var frames = new List<string>(writer.Opening());
        foreach (var item in events)
        {
            frames.AddRange(writer.Read(item));
            if (writer.Answer.Ended)
            {
                break;
            }
        }

        frames.AddRange(writer.Closing());
        return (writer, frames);
    }

    [Fact]
    public void A_completion_has_the_final_text_with_citations_inline_its_usage_and_prism_citations()
    {
        var (writer, _) = Read(Scripts.WithTool(), Scripts.Turn());

        var completion = JsonElement.Parse(Scripts.Body(writer.Whole()));

        completion.GetProperty("object").GetString().Should().Be("chat.completion");
        completion.GetProperty("id").GetString().Should().Be("chatcmpl-run01JG7QX");
        var message = completion.GetProperty("choices")[0].GetProperty("message");
        message.GetProperty("content").GetString().Should().Be("Open 9 to 5.[1]");
        message.TryGetProperty("reasoning_content", out _).Should().BeFalse("reasoning is left out unless include_reasoning asks for it");
        completion.GetProperty("usage").GetProperty("prompt_tokens").GetInt64().Should().Be(10);
        completion.GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().Be(15);
        completion.GetProperty("prism.citations").GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Hours.pdf");
        completion.GetProperty("prism.run").GetString().Should().Be(Scripts.Run.Value);
    }

    [Fact]
    public void A_stream_rewrites_the_models_markers_and_gives_reasoning_only_when_asked()
    {
        var (_, plain) = Read(Scripts.WithTool(), Scripts.Turn());
        var (_, bare) = Read(Scripts.WithTool(), Scripts.Turn(inline: false, reasoning: true));

        string Content(List<string> frames) => string.Concat(Scripts.Data(frames).Where(c => c.GetProperty("choices").GetArrayLength() > 0)
            .Select(c => c.GetProperty("choices")[0].GetProperty("delta")).Where(d => d.TryGetProperty("content", out _)).Select(d => d.GetProperty("content").GetString()));

        Content(plain).Should().Be("Open 9 to 5 [1].");
        Content(bare).Should().Be("Open 9 to 5 .");
        Scripts.Data(plain).Should().NotContain(c => c.GetRawText().Contains("reasoning_content", StringComparison.Ordinal));
        Scripts.Data(bare).Should().Contain(c => c.GetRawText().Contains("reasoning_content", StringComparison.Ordinal));
        var last = Scripts.Data(plain)[^1];
        last.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        last.GetProperty("usage").GetProperty("completion_tokens").GetInt64().Should().Be(5);
        plain[^1].Should().Be("data: [DONE]\n\n");
    }

    [Fact]
    public void A_run_that_fails_is_an_error_object_with_its_code_whole_and_streamed()
    {
        IReadOnlyList<StudioEvent> events = [Scripts.Delta("Part"), Scripts.E("run.failed", new { code = "model.unavailable", message = "The model is not available.", retryable = true })];
        var (writer, frames) = Read(events, Scripts.Turn());

        var error = JsonElement.Parse(Scripts.Body(writer.Whole())).GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("model.unavailable");
        error.GetProperty("message").GetString().Should().Be("The model is not available.");
        error.GetProperty("type").GetString().Should().Be("api_error");
        Scripts.Data(frames)[^1].GetProperty("error").GetProperty("code").GetString().Should().Be("model.unavailable");
        frames[^1].Should().Be("data: [DONE]\n\n");
    }

    [Fact]
    public void A_flow_that_parks_ends_after_its_suspension_with_the_text_so_far_and_prism_pending()
    {
        IReadOnlyList<StudioEvent> events =
        [
            Scripts.E("input.requested", new { requestId = "req/1", nodeId = "ask", question = "Which order?" }),
            Scripts.E("run.suspended", new { reason = "input" }),
            Scripts.E("message.completed", new { text = "I need one thing." }),
            Scripts.E("run.completed", new { }),
        ];
        var (writer, _) = Read(events, Scripts.Turn(), RunComponent.Workflow);

        var completion = JsonElement.Parse(Scripts.Body(writer.Whole()));
        completion.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        var pending = completion.GetProperty("prism.pending");
        pending.GetProperty("requestId").GetString().Should().Be("req/1");
        pending.GetProperty("inboxId").GetString().Should().StartWith("wf:");
        pending.GetProperty("answer").GetString().Should().Be($"/api/v1/workspaces/acme/runs/{Scripts.Run.Value}/inputs/req%2F1");
        writer.Answer.Ended.Should().BeTrue();
    }
}

/// <summary>T9.5, moved from Prism-RAG's Responses-style endpoint: a run's reasoning, tool calls and their outputs, and its answer, as response
/// items in the order the run made them, whole or as the event stream with every event numbered; a parked run is incomplete with
/// <c>prism.pending</c>, a failed one failed with its error.</summary>
[Trait("Category", "Unit")]
public sealed class ResponsesWriterTests
{
    private static ResponsesWriter Writer(IReadOnlyList<StudioEvent> events, out List<string> frames)
    {
        var writer = new ResponsesWriter(Scripts.Turn(), new OpenAiAnswer(Scripts.Run, null, Scripts.Acme), 1_765_000_000);
        frames = [.. writer.Opening()];
        foreach (var item in events)
        {
            frames.AddRange(writer.Read(item));
            if (writer.Answer.Ended)
            {
                break;
            }
        }

        frames.AddRange(writer.Closing());
        return writer;
    }

    [Fact]
    public void A_run_with_reasoning_and_a_tool_gives_reasoning_function_call_its_output_then_the_message()
    {
        var response = JsonElement.Parse(Writer(Scripts.WithTool(), out _).Response().ToJsonString());
        var output = response.GetProperty("output").EnumerateArray().ToList();

        response.GetProperty("status").GetString().Should().Be("completed");
        output.Select(item => item.GetProperty("type").GetString()).Should().Equal("reasoning", "function_call", "function_call_output", "message");
        output[0].GetProperty("summary")[0].GetProperty("text").GetString().Should().Be("Look it up first.");
        output[1].GetProperty("name").GetString().Should().Be("search");
        output[1].GetProperty("call_id").GetString().Should().Be("call-1");
        JsonElement.Parse(output[1].GetProperty("arguments").GetString()!).GetProperty("q").GetString().Should().Be("hours");
        output[2].GetProperty("output").GetString().Should().Be("9 to 5");
        output[3].GetProperty("content")[0].GetProperty("text").GetString().Should().Be("Open 9 to 5.[1]");
        response.GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().Be(15);
        response.GetProperty("prism.run").GetString().Should().Be(Scripts.Run.Value);
    }

    [Fact]
    public void A_run_that_waits_is_incomplete_with_prism_pending()
    {
        var response = JsonElement.Parse(Writer([Scripts.E("approval.requested", new { requestId = "req-1", tool = "refund" })], out _).Response().ToJsonString());

        response.GetProperty("status").GetString().Should().Be("incomplete");
        response.GetProperty("prism.pending").GetProperty("kind").GetString().Should().Be("approval");
        response.GetProperty("prism.pending").GetProperty("tool").GetString().Should().Be("refund");
    }

    [Fact]
    public void A_run_that_fails_is_failed_with_its_error()
    {
        var response = JsonElement.Parse(Writer([Scripts.E("run.failed", new { code = "run.failed", message = "The model is not available." })], out _).Response().ToJsonString());

        response.GetProperty("status").GetString().Should().Be("failed");
        response.GetProperty("error").GetProperty("message").GetString().Should().Be("The model is not available.");
        response.GetProperty("output").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void The_stream_opens_and_closes_each_item_and_numbers_every_event()
    {
        Writer(Scripts.WithTool(), out var frames);
        var events = Scripts.Data(frames);

        events.Select(e => e.GetProperty("type").GetString()).Should().ContainInOrder(
            "response.created", "response.in_progress", "response.output_item.added", "response.reasoning_summary_text.delta",
            "response.reasoning_summary_text.done", "response.output_item.done", "response.output_item.added", "response.output_item.done",
            "response.output_item.added", "response.output_item.done", "response.output_item.added", "response.content_part.added",
            "response.output_text.delta", "response.output_text.done", "response.content_part.done", "response.output_item.done", "response.completed");
        events.Select(e => e.GetProperty("sequence_number").GetInt32()).Should().Equal(Enumerable.Range(0, events.Count));
        frames.Should().AllSatisfy(f => f.Should().StartWith("event: "));
    }
}

/// <summary>Moved from Prism-RAG's OpenAI-compatible routes: the model's <c>[ID:n]</c> markers rewritten as <c>[n]</c> while an answer streams, or
/// left out when the request asks for <c>citations: none</c>.</summary>
[Trait("Category", "Unit")]
public sealed class MarkerRewriterTests
{
    private static string Rewrite(bool keep, params string[] chunks)
    {
        var rewriter = new MarkerRewriter(keep);
        return string.Concat(chunks.Select(rewriter.Push)) + rewriter.Flush();
    }

    [Theory]
    [InlineData("Leave is 25 days [ID:1].", "Leave is 25 days [1].")]
    [InlineData("Two [ID:1][ID:12].", "Two [1][12].")]
    [InlineData("No markers.", "No markers.")]
    [InlineData("A [link] and [ID] and [ID:x].", "A [link] and [ID] and [ID:x].")]
    public void Markers_are_rewritten_and_other_brackets_kept(string text, string rewritten) =>
        Rewrite(true, text).Should().Be(rewritten);

    [Theory]
    [InlineData("Leave [", "ID:1].")]
    [InlineData("Leave [I", "D:1].")]
    [InlineData("Leave [ID", ":1].")]
    [InlineData("Leave [ID:", "1].")]
    [InlineData("Leave [ID:1", "].")]
    public void A_marker_split_over_chunks_is_written_whole_or_left_out(string first, string second)
    {
        Rewrite(true, first, second).Should().Be("Leave [1].");
        Rewrite(false, first, second).Should().Be("Leave .");
    }

    [Fact]
    public void The_start_of_a_marker_is_held_back_until_the_next_chunk_and_written_at_the_end()
    {
        var rewriter = new MarkerRewriter();

        rewriter.Push("Leave [ID").Should().Be("Leave ");
        rewriter.Flush().Should().Be("[ID");
        rewriter.Push("[").Should().BeEmpty();
        rewriter.Push("x]").Should().Be("[x]");
        FluentActions.Invoking(() => rewriter.Push(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Citations_are_inserted_after_their_spans_and_a_text_without_them_is_kept()
    {
        var citations = JsonSerializer.SerializeToElement(new { citations = new object[] { new { start = 0, end = 5, sources = new[] { 1, 2 } }, new { start = 6, end = 99, sources = new[] { 3 } } } });

        InlineCitations.Insert("Hello world", citations).Should().Be("Hello[1][2] world[3]");
        InlineCitations.Insert("Hello", null).Should().Be("Hello");
    }
}
