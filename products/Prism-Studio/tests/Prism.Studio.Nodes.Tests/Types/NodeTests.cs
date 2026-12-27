using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;


/// <summary>Begin (FR-AGT-010): its form checked and coerced, <c>sys</c> and <c>conv</c> seeded, its mode written.</summary>
[Trait("Category", "Unit")]
public sealed class BeginNodeTests
{
    private static readonly object[] _form =
    [
        new { name = "title", type = "text", required = true },
        new { name = "notes", type = "paragraph" },
        new { name = "size", type = "dropdown", options = new[] { "small", "large" } },
        new { name = "count", type = "number" },
        new { name = "urgent", type = "boolean" },
        new { name = "report", type = "file" },
        new { name = "extra", type = "json" },
    ];

    private static string Flow(string text = "{{sys.query}}") => NodesHarness.Flow(
        [Begin(new { mode = "task", greeting = "Hello", inputs = _form }), Node("say", "message", new { text })],
        [Edge("begin", "say")]);

    [Fact]
    public async Task Each_field_type_is_checked_and_coerced__and_the_values_are_Begins_outputs()
    {
        var run = await RunAsync(Flow(), new AgentRunInput
        {
            Query = "go",
            Inputs = J.Parse("""{"title":7,"notes":"n","size":"large","count":"3.5","urgent":"true","report":"att_1","extra":{"a":[1]}}"""),
        });

        run.Failures.Should().BeEmpty();
        var outputs = run.Outputs("begin");
        outputs.GetProperty("title").GetString().Should().Be("7");
        outputs.GetProperty("count").GetDecimal().Should().Be(3.5m);
        outputs.GetProperty("urgent").GetBoolean().Should().BeTrue();
        outputs.GetProperty("size").GetString().Should().Be("large");
        outputs.GetProperty("extra").GetProperty("a")[0].GetInt32().Should().Be(1);
        outputs.GetProperty("mode").GetString().Should().Be("task");
        outputs.GetProperty("greeting").GetString().Should().Be("Hello");
    }

    [Fact]
    public async Task An_optional_field_may_be_left_out__but_a_required_one__a_wrong_value_or_an_unknown_input_fails_the_run()
    {
        var optional = await RunAsync(Flow(), new AgentRunInput { Inputs = J.Parse("""{"title":"t"}""") });
        var missing = await RunAsync(Flow(), new AgentRunInput { Inputs = J.Parse("""{"notes":"n"}""") });
        var wrong = await RunAsync(Flow(), new AgentRunInput { Inputs = J.Parse("""{"title":"t","count":"many","urgent":"maybe","size":"medium","report":5}""") });
        var unknown = await RunAsync(Flow(), new AgentRunInput { Inputs = J.Parse("""{"title":"t","colour":"red"}""") });

        optional.Failures.Should().BeEmpty();
        optional.Outputs("begin").TryGetProperty("notes", out _).Should().BeFalse();
        missing.Failures.Should().ContainSingle().Which.Should().StartWith(BeginNodeFactory.InputsInvalidCode).And.Contain("'title' is required");
        wrong.Failures.Single().Should().Contain("'count' is a number").And.Contain("'urgent' is true or false").And.Contain("'size' is one of small, large").And.Contain("'report' is text");
        unknown.Failures.Single().Should().Contain("no field 'colour'");
    }

    [Fact]
    public async Task Begin_seeds_sys_and_conv_from_the_runs_input()
    {
        var canvas = NodesHarness.Flow(
            [Begin(), Node("say", "message", new { text = "{{sys.query}}|{{sys.user_id}}|{{sys.conversation_turns}}|{{conv.colour}}|{{sys.files}}" })],
            [Edge("begin", "say")],
            new { conversation = new[] { new { key = "colour", type = "string" } } });

        var run = await RunAsync(canvas, new AgentRunInput
        {
            Query = "hi",
            UserId = "usr_1",
            ConversationTurns = 2,
            Variables = J.Parse("""{"colour":"blue"}"""),
            Files = [new AgentRunFile("f1", "a.txt", "text/plain", 3)],
            History = [new HistoryMessage("user", "before")],
        });

        run.Failures.Should().BeEmpty();
        run.Content.Should().StartWith("hi|usr_1|2|blue|").And.Contain("a.txt");
    }

}

/// <summary>Message (FR-AGT-013).</summary>
[Trait("Category", "Unit")]
public sealed class MessageNodeTests
{
    [Fact]
    public async Task A_message_renders_its_references__streams_them_in_pieces__and_hands_over_its_files()
    {
        var longText = string.Join(' ', Enumerable.Repeat("word", 40));
        var canvas = Flow(
            [Begin(), Node("say", "message", new { text = "Dear {{sys.query}}, " + longText, attachments = new object[] { new { name = "r.pdf", mediaType = "application/pdf", blobKey = "ws/x/run/y/r.pdf", sizeBytes = 10 } } })],
            [Edge("begin", "say")]);

        var run = await RunAsync(canvas, new AgentRunInput { Query = "Ada" });

        run.Content.Should().Be("Dear Ada, " + longText);
        run.Deltas.Should().HaveCountGreaterThan(1).And.OnlyContain(piece => piece.Length <= MessageNodeFactory.PieceLength);
        run.Outputs("say").GetProperty("text").GetString().Should().Be("Dear Ada, " + longText);
        var file = run.Events.OfType<NodeAttachmentEvent>().Should().ContainSingle().Subject;
        (file.Name, file.MediaType, file.BlobKey, file.SizeBytes).Should().Be(("r.pdf", "application/pdf", "ws/x/run/y/r.pdf", 10L));
    }

    [Fact]
    public void A_text_is_cut_at_spaces_into_pieces_that_together_are_the_text()
    {
        MessageNodeFactory.Pieces(string.Empty).Should().BeEmpty();
        MessageNodeFactory.Pieces("short").Should().Equal("short");
        var unbroken = new string('x', 150);
        MessageNodeFactory.Pieces(unbroken).Should().Equal(new string('x', 64), new string('x', 64), new string('x', 22));
        var spaced = string.Join(' ', Enumerable.Repeat("abcdefghij", 12));
        string.Concat(MessageNodeFactory.Pieces(spaced)).Should().Be(spaced);
        MessageNodeFactory.Pieces(spaced).Take(1).Single().Should().EndWith(" ");
    }
}

/// <summary>Switch (FR-AGT-015).</summary>
[Trait("Category", "Unit")]
public sealed class SwitchNodeTests
{
    private static string Flow(params object[] cases) => NodesHarness.Flow(
        [
            Begin(), Node("route", "switch", new { cases }),
            Node("first", "message", new { text = "first" }), Node("second", "message", new { text = "second" }), Node("other", "message", new { text = "other" }),
        ],
        [Edge("begin", "route"), Edge("route", "first", "first"), Edge("route", "second", "second"), Edge("route", "other", "else")]);

    [Fact]
    public async Task The_first_case_that_holds_wins__and_default_when_none_does()
    {
        var both = Flow(
            new { name = "first", rule = J.Condition("{{sys.query}}", "contains", "a") },
            new { name = "second", rule = J.Condition("{{sys.query}}", "starts_with", "a") });

        (await RunAsync(both, new AgentRunInput { Query = "abc" })).Content.Should().Be("first");
        (await RunAsync(both, new AgentRunInput { Query = "xyz" })).Content.Should().Be("other");
        (await RunAsync(both, new AgentRunInput { Query = "xyz" })).Outputs("route").GetProperty("case").GetString().Should().Be("else");
    }

    [Fact]
    public async Task Groups_combine_with_and_and_or()
    {
        var canvas = Flow(
            new { name = "first", rule = J.Group("and", J.Condition("{{sys.query}}", "not_empty"), J.Condition("{{sys.query}}", "ends_with", "z")) },
            new { name = "second", rule = J.Group("or", J.Condition("{{sys.query}}", "equals", "b"), J.Condition("{{sys.conversation_turns}}", "greater_than", 2)) });

        (await RunAsync(canvas, new AgentRunInput { Query = "xyz" })).Content.Should().Be("first");
        (await RunAsync(canvas, new AgentRunInput { Query = "b" })).Content.Should().Be("second");
        (await RunAsync(canvas, new AgentRunInput { Query = "q", ConversationTurns = 3 })).Content.Should().Be("second");
        (await RunAsync(canvas, new AgentRunInput { Query = "q" })).Content.Should().Be("other");
    }

}

/// <summary>Text (FR-AGT-023).</summary>
[Trait("Category", "Unit")]
public sealed class TextNodeTests
{
    [Fact]
    public async Task A_text_is_split_by_several_delimiters__and_values_are_merged_by_a_template()
    {
        var canvas = Flow(
            [Begin(), Node("split", "text", new { operation = "split", text = "{{sys.query}}", delimiters = new[] { ",", ";" }, removeEmpty = true }),
             Node("merge", "text", new { operation = "merge", text = "{{split.items}} from {{sys.user_id}}" })],
            [Edge("begin", "split"), Edge("split", "merge")]);

        var run = await RunAsync(canvas, new AgentRunInput { Query = "a,b;;c", UserId = "me" });

        run.Outputs("split").GetProperty("items").EnumerateArray().Select(item => item.GetString()).Should().Equal("a", "b", "c");
        run.Outputs("merge").GetProperty("text").GetString().Should().EndWith(" from me").And.Contain("a");
    }

    [Fact]
    public void Splitting_empty_text_gives_nothing__a_new_line_splits_without_delimiters__and_empty_parts_stay_unless_left_out()
    {
        TextNodeFactory.Split(string.Empty, [","], removeEmpty: false).Should().BeEmpty();
        TextNodeFactory.Split("a\nb", [], removeEmpty: false).Should().Equal("a", "b");
        TextNodeFactory.Split("a,,b", [",", string.Empty], removeEmpty: false).Should().Equal("a", string.Empty, "b");
    }

    [Fact]
    public async Task An_empty_text_splits_into_no_items()
    {
        var run = await RunAsync(Flow([Begin(), Node("split", "text", new { operation = "split", text = "{{sys.query}}" })], [Edge("begin", "split")]));

        run.Outputs("split").GetProperty("items").GetArrayLength().Should().Be(0);
    }
}

/// <summary>Variable assigner (FR-AGT-026).</summary>
[Trait("Category", "Unit")]
public sealed class VariableAssignerNodeTests
{
    private static readonly object _variables = new
    {
        conversation = new object[]
        {
            new { key = "count", type = "number", @default = 1 },
            new { key = "items", type = "array" },
            new { key = "name", type = "string", @default = "a" },
        },
    };

    [Fact]
    public async Task Each_operation_changes_conversation_variables()
    {
        var canvas = Flow(
            [Begin(), Node("assign", "variable-assigner", new
            {
                assignments = new object[]
                {
                    new { variable = "conv.count", operation = "add", value = 4 },
                    new { variable = "conv.count", operation = "subtract", value = 2 },
                    new { variable = "conv.items", operation = "append", value = "x" },
                    new { variable = "conv.items", operation = "append", value = "{{sys.query}}" },
                    new { variable = "conv.name", operation = "set", value = "b" },
                    new { variable = "conv.name", operation = "append", value = "c" },
                },
            }), Node("clear", "variable-assigner", new { assignments = new object[] { new { variable = "conv.items", operation = "clear" } } })],
            [Edge("begin", "assign"), Edge("assign", "clear")],
            _variables);

        var run = await RunAsync(canvas, new AgentRunInput { Query = "q" });

        run.Failures.Should().BeEmpty();
        run.Events.OfType<ConversationVariableSetEvent>().Where(set => set.Key == "count").Select(set => set.Value.GetDecimal()).Should().Equal(4m, 2m);
        run.Events.OfType<ConversationVariableSetEvent>().Where(set => set.Key == "items").Select(set => set.Value.GetRawText()).Should().Equal("[\"x\"]", "[\"x\",\"q\"]", "[]");
        run.Conversation["name"].GetString().Should().Be("bc");
    }

    [Fact]
    public async Task A_change_the_type_refuses__or_a_loop_variable_outside_a_loop__fails_the_node()
    {
        async Task<string> Failure(object assignment) => (await RunAsync(Flow(
            [Begin(), Node("assign", "variable-assigner", new { assignments = new[] { assignment } })], [Edge("begin", "assign")], _variables))).Failures.Single();

        (await Failure(new { variable = "conv.count", operation = "set", value = "text" })).Should().StartWith(VariableAssignerNodeFactory.AssignmentInvalidCode);
        (await Failure(new { variable = "conv.name", operation = "add", value = 1 })).Should().Contain("add takes a number");
        (await Failure(new { variable = "conv.count", operation = "append", value = 1 })).Should().Contain("append takes");
        (await Failure(new { variable = "loop.index", operation = "set", value = 1 })).Should().Contain("not in a loop");
    }

}

/// <summary>Variable aggregator (FR-AGT-027).</summary>
[Trait("Category", "Unit")]
public sealed class VariableAggregatorNodeTests
{
    [Fact]
    public async Task The_value_of_the_branch_that_ran_is_taken()
    {
        var canvas = Flow(
            [
                Begin(),
                Node("route", "switch", new { cases = new[] { new { name = "left", rule = J.Condition("{{sys.query}}", "equals", "l") } } }),
                Node("l", "text", new { operation = "merge", text = "from left" }),
                Node("r", "text", new { operation = "merge", text = "from right" }),
                Node("join", "variable-aggregator", new { sources = new[] { "{{l.text}}", "{{r.text}}" } }),
            ],
            [Edge("begin", "route"), Edge("route", "l", "left"), Edge("route", "r", "else"), Edge("l", "join"), Edge("r", "join")]);

        (await RunAsync(canvas, new AgentRunInput { Query = "l" })).Outputs("join").GetProperty("value").GetString().Should().Be("from left");
        (await RunAsync(canvas, new AgentRunInput { Query = "x" })).Outputs("join").GetProperty("value").GetString().Should().Be("from right");
    }

    [Fact]
    public void When_every_source_is_empty__the_value_is_null()
    {
        VariableAggregatorNodeFactory.First(J.Parse("""[null,"",[]]""")).ValueKind.Should().Be(JsonValueKind.Null);
        VariableAggregatorNodeFactory.First(J.Parse("""{}""")).ValueKind.Should().Be(JsonValueKind.Null);
        VariableAggregatorNodeFactory.First(J.Parse("""[null,0]""")).GetInt32().Should().Be(0);
    }
}
