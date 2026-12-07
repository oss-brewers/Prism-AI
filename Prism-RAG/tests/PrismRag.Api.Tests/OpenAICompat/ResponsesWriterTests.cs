using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.Api.OpenAICompat;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Api.Tests.OpenAICompat;

/// <summary>
/// The Responses-style endpoint's items (FR-API-011): a run's reasoning, tool calls and their outputs, and its answer,
/// in the order the run made them, whole or as the event stream.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ResponsesWriterTests
{
    private static readonly AgentId _agent = new(Guid.Parse("019a0000-0000-7000-8000-0000000000aa"));
    private static readonly RunId _run = new(Guid.Parse("019a0000-0000-7000-8000-0000000000cc"));
    private static readonly Guid _session = Guid.Parse("019a0000-0000-7000-8000-0000000000dd");

    [Fact]
    public void A_run_with_reasoning_and_a_tool__gives_reasoning__function_call__its_output__then_the_message()
    {
        var writer = Writer(Scripted());
        foreach (var runEvent in Scripted())
        {
            writer.Read(runEvent);
        }

        var response = JsonDocument.Parse(writer.Response().ToJsonString()).RootElement;
        var output = response.GetProperty("output").EnumerateArray().ToList();

        response.GetProperty("status").GetString().Should().Be("completed");
        output.Select(item => item.GetProperty("type").GetString()).Should().Equal("reasoning", "function_call", "function_call_output", "message");
        output[0].GetProperty("summary")[0].GetProperty("text").GetString().Should().Be("Look it up first.");
        output[1].GetProperty("name").GetString().Should().Be("search");
        output[1].GetProperty("call_id").GetString().Should().Be("call-1");
        JsonDocument.Parse(output[1].GetProperty("arguments").GetString()!).RootElement.GetProperty("q").GetString().Should().Be("hours");
        output[2].GetProperty("call_id").GetString().Should().Be("call-1");
        output[2].GetProperty("output").GetString().Should().Be("9 to 5");
        output[3].GetProperty("content")[0].GetProperty("text").GetString().Should().Be("Open 9 to 5.");
        response.GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().Be(15);
        response.GetProperty("conversation_id").GetString().Should().Be(_session.ToString());
        response.GetProperty("run_id").GetString().Should().Be(_run.ToString());
    }

    [Fact]
    public void A_run_that_waits__is_incomplete__and_its_message_names_the_request_and_the_route()
    {
        IReadOnlyList<RunEventDto> events = [Event(RunEventTypes.InputRequested, new { requestId = "req-1" })];
        var writer = Writer(events);
        writer.Read(events[0]);

        var response = JsonDocument.Parse(writer.Response().ToJsonString()).RootElement;

        response.GetProperty("status").GetString().Should().Be("incomplete");
        response.GetProperty("incomplete_details").GetProperty("reason").GetString().Should().Be("waiting_for_input");
        response.GetProperty("output")[0].GetProperty("content")[0].GetProperty("text").GetString().Should().Contain("req-1").And.Contain($"/api/v1/agents/{_agent}/runs/{_run}/responses");
    }

    [Fact]
    public void A_run_that_fails__is_failed__with_its_error()
    {
        IReadOnlyList<RunEventDto> events = [Event(RunEventTypes.RunFailed, new { code = "run.failed", detail = "The model is not available." })];
        var writer = Writer(events);
        writer.Read(events[0]);

        var response = JsonDocument.Parse(writer.Response().ToJsonString()).RootElement;

        response.GetProperty("status").GetString().Should().Be("failed");
        response.GetProperty("error").GetProperty("message").GetString().Should().Be("The model is not available.");
        writer.Failure.Should().NotBeNull();
    }

    [Fact]
    public async Task The_stream__opens_and_closes_each_item__and_numbers_every_event()
    {
        var writer = Writer(Scripted());
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;

        await writer.WriteAsync(context.Response, TestContext.Current.CancellationToken);
        var text = System.Text.Encoding.UTF8.GetString(body.ToArray());
        var events = text.Split('\n').Where(line => line.StartsWith("data: {", StringComparison.Ordinal)).Select(line => JsonDocument.Parse(line[6..]).RootElement).ToList();
        var types = events.Select(e => e.GetProperty("type").GetString()).ToList();

        context.Response.ContentType.Should().Be("text/event-stream");
        types.Should().ContainInOrder(
            "response.created", "response.in_progress", "response.output_item.added", "response.reasoning_summary_text.delta",
            "response.reasoning_summary_text.done", "response.output_item.done", "response.output_item.added", "response.output_item.done",
            "response.output_item.added", "response.output_item.done", "response.output_item.added", "response.content_part.added",
            "response.output_text.delta", "response.output_text.done", "response.output_item.done", "response.completed");
        events.Select(e => e.GetProperty("sequence_number").GetInt32()).Should().Equal(Enumerable.Range(0, events.Count));
        text.TrimEnd().Should().EndWith("data: [DONE]");
    }

    [Theory]
    [InlineData("""{"input":"Hi"}""", "Hi")]
    [InlineData("""{"input":[{"role":"user","content":"Hi"}]}""", "Hi")]
    [InlineData("""{"input":[{"role":"user","content":[{"type":"input_text","text":"Hi "},{"type":"input_text","text":"there"}]}]}""", "Hi there")]
    [InlineData("""{"input":[{"role":"assistant","content":"Hi"}]}""", null)]
    [InlineData("""{"input":"  "}""", null)]
    [InlineData("""{"input":[]}""", null)]
    [InlineData("""{}""", null)]
    public void The_question__is_the_input_text__or_the_last_users_message(string body, string? question) =>
        ResponsesEndpoint.Question(JsonDocument.Parse(body).RootElement).Should().Be(question);

    private static ResponsesWriter Writer(IReadOnlyList<RunEventDto> events) =>
        new($"agent/{_agent}", _agent, new AgentCompletionRun(_run, _session, Stream(events)), 1_765_000_000);

    private static IReadOnlyList<RunEventDto> Scripted() =>
        [
            Event(RunEventTypes.ReasoningDelta, new { text = "Look it up " }),
            Event(RunEventTypes.ReasoningDelta, new { text = "first." }),
            Event(RunEventTypes.ToolStarted, new { callId = "call-1", name = "search", arguments = new { q = "hours" } }),
            Event(RunEventTypes.ToolCompleted, new { callId = "call-1", result = "9 to 5" }),
            Event(RunEventTypes.ContentDelta, new { text = "Open " }),
            Event(RunEventTypes.ContentDelta, new { text = "9 to 5." }),
            Event(RunEventTypes.NodeCompleted, new { usage = new { inputTokens = 10, outputTokens = 5 } }),
            Event(RunEventTypes.RunCompleted, new { }),
        ];

    private static RunEventDto Event(string type, object data) =>
        new(_run, 0, new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), type, "agent", JsonSerializer.SerializeToElement(data));

    private static async IAsyncEnumerable<RunEventDto> Stream(IReadOnlyList<RunEventDto> events, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var runEvent in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return runEvent;
        }
    }
}
