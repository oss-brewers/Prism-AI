using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Documents;
using PrismRag.Agents.Application;
using PrismRag.AI.Canvas;
using PrismRag.AI.Conversations;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>The parts of agent runs that need no host: Begin's form, the run's input, the trace, and the helpers of the module.</summary>
[Trait("Category", "Unit")]
public sealed class RunPartsTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static CanvasDocument WithBegin(string config) => CanvasSerializer.Deserialize($$"""{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin","config":{{config}} }],"edges":[]}""");

    [Fact]
    public void Begins_form_is_read_from_its_configuration__and_a_canvas_without_one_has_no_fields()
    {
        var fields = BeginInputForm.Fields(WithBegin("""{"inputs":[{"name":"a"},{"name":"b","type":"dropdown","required":true,"options":["x",1,"y"]},{"type":"text"},"loose"]}"""));

        fields.Select(field => field.Name).Should().Equal("a", "b");
        fields[0].Should().BeEquivalentTo(new { Type = "text", Required = false, Options = Array.Empty<string>() });
        fields[1].Should().BeEquivalentTo(new { Name = "b", Type = "dropdown", Required = true, Options = new[] { "x", "y" } });
        BeginInputForm.Fields(WithBegin("""{"inputs":"none"}""")).Should().BeEmpty();
        BeginInputForm.Fields(WithBegin("{}")).Should().BeEmpty();
        BeginInputForm.Fields(CanvasSerializer.Deserialize("""{"schemaVersion":"1.0","kind":"agent","nodes":[],"edges":[]}""")).Should().BeEmpty();
        BeginInputForm.Types.Should().HaveCount(7);
    }

    [Fact]
    public void Every_field_type_is_checked__a_missing_optional_field_or_a_null_passes__and_inputs_that_are_not_an_object_are_refused()
    {
        BeginInputField[] fields =
        [
            new("text", "text", false, []), new("paragraph", "paragraph", false, []), new("file", "file", false, []),
            new("number", "number", false, []), new("flag", "boolean", false, []), new("choice", "dropdown", false, ["a", "b"]), new("data", "json", false, []),
        ];

        BeginInputForm.Check(fields, Json("""{"text":"t","paragraph":"p","file":"f","number":1.5,"flag":false,"choice":"b","data":{"any":[1]}}""")).Should().BeEmpty();
        BeginInputForm.Check(fields, Json("""{"text":null}""")).Should().BeEmpty();
        BeginInputForm.Check(fields, default).Should().BeEmpty();
        BeginInputForm.Check(fields, Json("""{"text":[],"paragraph":{},"file":[],"number":"one","flag":"no","choice":"c"}""")).Select(failure => failure.Key)
            .Should().Equal("inputs.text", "inputs.paragraph", "inputs.file", "inputs.number", "inputs.flag", "inputs.choice");
        BeginInputForm.Check(fields, Json("[1]")).Should().ContainSingle().Which.Key.Should().Be("inputs");
    }

    [Fact]
    public void A_runs_input_round_trips__and_an_input_that_is_not_an_object_reads_as_empty()
    {
        var input = new AgentRunInput
        {
            Query = "q",
            Files = [new AgentRunFile("f1", "a.txt", "text/plain", 3)],
            History = [new HistoryMessage(HistoryMessage.User, "hi")],
            ConversationTurns = 2,
            UserId = "usr_1",
            Session = Guid.Empty,
        };

        AgentRunInput.From(input.ToJson()).Should().BeEquivalentTo(input, options => options.Excluding(found => found.Inputs).Excluding(found => found.Variables));
        AgentRunInput.From(Json("[]")).Query.Should().BeNull();
    }

    [Fact]
    public void The_trace_follows_the_nodes__waiting__failing_and_handled__and_the_transcript_keeps_content_and_the_last_value_of_each_variable()
    {
        var run = RunId.New();
        HostEvent Custom(long sequence, object data, Type type) =>
            new(run, sequence, _at.AddSeconds(sequence), HostEventKinds.Custom, "x:node", JsonSerializer.SerializeToElement(new { type = type.FullName, data }));
        var events = new List<HostEvent>
        {
            new(run, 1, _at, HostEventKinds.RunStarted, null, Json("{}")),
            Custom(2, new { NodeId = "a", Step = 1 }, typeof(NodeStartedEvent)),
            Custom(3, new { NodeId = "a", Port = "default", Duration = "00:00:00.250", Inputs = "{}", Outputs = "{\"x\":1}" }, typeof(NodeCompletedEvent)),
            Custom(4, new { NodeId = "b", Step = 2 }, typeof(NodeStartedEvent)),
            Custom(5, new { NodeId = "b", Code = "node.transient", Message = "retry", Duration = "00:00:00.100", Handled = true }, typeof(NodeFailedEvent)),
            Custom(6, new { NodeId = "b", Port = "error", Duration = "00:00:00.300", Usage = new { InputTokens = 3, OutputTokens = 4 } }, typeof(NodeCompletedEvent)),
            Custom(7, new { NodeId = "c", Step = 3 }, typeof(NodeStartedEvent)),
            new(run, 8, _at, HostEventKinds.Request, null, Json("""{"requestId":"r1","portId":"input:c"}""")),
            Custom(9, new { NodeId = "d", Step = 4 }, typeof(NodeStartedEvent)),
            Custom(10, new { NodeId = "d", Code = "node.failed", Message = "boom", Duration = "bad", Handled = false }, typeof(NodeFailedEvent)),
            Custom(11, new { Key = "k", Value = 1 }, typeof(ConversationVariableSetEvent)),
            Custom(12, new { Key = "k", Value = 2 }, typeof(ConversationVariableSetEvent)),
            new(run, 13, _at, HostEventKinds.Custom, null, Json("""{"type":"other","data":[]}""")),
            new(run, 14, _at, HostEventKinds.Request, null, Json("""{"portId":"bare"}""")),
            new(run, 15, _at, HostEventKinds.AgentUpdate, "agent:d", Json("""{"Contents":[{"$type":"text","Text":"Hel"},{"$type":"text","Text":"lo"}]}""")),
        };

        var trace = RunTraceBuilder.Build(events);
        var transcript = RunTraceBuilder.Transcript(events);

        trace.Select(entry => (entry.NodeId, entry.Status)).Should().Equal(("a", "completed"), ("b", "completed"), ("c", "waiting"), ("d", "failed"));
        trace[0].DurationMs.Should().Be(250);
        trace[0].Outputs.Should().Be("{\"x\":1}");
        trace[1].Port.Should().Be("error");
        trace[1].Error!.Value.GetProperty("handled").GetBoolean().Should().BeTrue();
        trace[1].Usage!.Value.GetProperty("InputTokens").GetInt32().Should().Be(3);
        trace[3].Error!.Value.GetProperty("message").GetString().Should().Be("boom");
        trace[3].DurationMs.Should().BeNull();
        transcript.Content.Should().Be("Hello");
        transcript.Variables["k"].GetInt32().Should().Be(2);
    }

    [Fact]
    public void A_summary_is_cut_at_its_length_with_an_ellipsis()
    {
        RunTraceBuilder.Summary(JsonSerializer.SerializeToElement(new string('x', 3000))).Should().HaveLength(RunTraceBuilder.SummaryLength + 1).And.EndWith("…");
        RunTraceBuilder.Summary(default).Should().BeEmpty();
        RunTraceBuilder.Summary(Json("[1]")).Should().Be("[1]");
    }

    [Fact]
    public void Every_run_status_has_its_name__a_summary_that_is_not_json_is_text__and_a_trigger_gives_the_mode()
    {
        Enum.GetValues<RunStatus>().Select(AgentRuns.StatusName).Should().Equal("queued", "running", "suspended", "succeeded", "failed", "cancelled", "expired");
        AgentRuns.Parse("cut {\"x\"…").GetString().Should().StartWith("cut");
        AgentRuns.Parse("{\"x\":1}").GetProperty("x").GetInt32().Should().Be(1);
        RunTriggers.ModeOf(RunTriggers.Test).Should().Be("test");
        RunTriggers.ModeOf(RunTriggers.Debug).Should().Be("debug");
        RunTriggers.ModeOf(null).Should().Be("published");
    }

    [Fact]
    public void A_debug_canvas_is_kept_an_hour()
    {
        var clock = new FakeTimeProvider(_at);
        var canvases = new DebugCanvases(clock);
        var first = canvases.Add(WithBegin("{}"));

        clock.Advance(TimeSpan.FromHours(2));
        var second = canvases.Add(WithBegin("""{"mode":"task"}"""));

        canvases.Find(first).Should().BeNull();
        canvases.Find(second).Should().NotBeNull();
    }

    [Fact]
    public async Task A_limited_stream_counts_what_it_reads__and_refuses_to_read_past_its_limit()
    {
        await using var under = new LimitedStream(new MemoryStream(Encoding.UTF8.GetBytes("abc")), 3);
        await using var over = new LimitedStream(new MemoryStream(Encoding.UTF8.GetBytes("abcd")), 3);
        var buffer = new byte[16];

        (await under.ReadAsync(buffer, TestContext.Current.CancellationToken)).Should().Be(3);
        under.BytesRead.Should().Be(3);
        under.Position.Should().Be(3);
        (under.CanRead, under.CanSeek, under.CanWrite).Should().Be((true, false, false));
        var read = () => over.Read(buffer, 0, buffer.Length);
        read.Should().Throw<LimitedStream.TooLongException>();
        var unsupported = new Action[] { () => _ = under.Length, () => under.Position = 0, () => under.Seek(0, SeekOrigin.Begin), () => under.SetLength(1), () => under.Write(buffer, 0, 1) };
        unsupported.Should().AllSatisfy(action => action.Should().Throw<NotSupportedException>());
        await under.FlushAsync(TestContext.Current.CancellationToken);
        new LimitedStream.TooLongException("m", new IOException()).InnerException.Should().NotBeNull();
    }

    [Fact]
    public void The_text_of_a_parsed_document_is_its_blocks_text__a_blank_line_between()
    {
        var document = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "txt", ParserId = "test" },
            Blocks =
            [
                new HeadingBlock(1, "Title") { Order = 0 }, new ParagraphBlock("Body") { Order = 0 }, new ListItemBlock(0, false, "Item") { Order = 0 }, new CodeBlock("cs", "code();") { Order = 0 },
                new HeaderFooterBlock(true, "Header") { Order = 0 }, new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(1), null, "Spoken") { Order = 0 },
                new FormulaBlock("x^2") { Order = 0 }, new FormulaBlock("y", "why") { Order = 0 }, new FigureBlock("img", Caption: "Figure") { Order = 0 }, new FigureBlock("img2") { Order = 0 },
                new TableBlock("<table/>", [], "Caption") { Order = 0 }, new TableBlock("<table></table>", []) { Order = 0 }, new ParagraphBlock(" ") { Order = 0 },
            ],
        };

        Attachments.TextOf(document).Split("\n\n").Should().Equal("Title", "Body", "Item", "code();", "Header", "Spoken", "x^2", "why", "Figure", "Caption\n<table/>", "<table></table>");
    }
}
