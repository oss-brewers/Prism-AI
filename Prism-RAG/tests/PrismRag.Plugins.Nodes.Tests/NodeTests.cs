using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Conversations;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

internal static class J
{
    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static object Condition(string left, string op, object? right = null) => right is null ? new { kind = "condition", left, @operator = op } : new { kind = "condition", left, @operator = op, right };

    public static object Group(string logic, params object[] conditions) => new { kind = "group", logic, conditions };
}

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

    private static string Canvas(string text = "{{sys.query}}") => NodesHarness.Canvas(
        [Begin(new { mode = "task", greeting = "Hello", inputs = _form }), Node("say", "message", new { text })],
        [Edge("begin", "say")]);

    [Fact]
    public async Task Each_field_type_is_checked_and_coerced__and_the_values_are_Begins_outputs()
    {
        var run = await RunAsync(Canvas(), new AgentRunInput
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
        var optional = await RunAsync(Canvas(), new AgentRunInput { Inputs = J.Parse("""{"title":"t"}""") });
        var missing = await RunAsync(Canvas(), new AgentRunInput { Inputs = J.Parse("""{"notes":"n"}""") });
        var wrong = await RunAsync(Canvas(), new AgentRunInput { Inputs = J.Parse("""{"title":"t","count":"many","urgent":"maybe","size":"medium","report":5}""") });
        var unknown = await RunAsync(Canvas(), new AgentRunInput { Inputs = J.Parse("""{"title":"t","colour":"red"}""") });

        optional.Failures.Should().BeEmpty();
        optional.Outputs("begin").TryGetProperty("notes", out _).Should().BeFalse();
        missing.Failures.Should().ContainSingle().Which.Should().StartWith(BeginNodeFactory.InputsInvalidCode).And.Contain("'title' is required");
        wrong.Failures.Single().Should().Contain("'count' is a number").And.Contain("'urgent' is true or false").And.Contain("'size' is one of small, large").And.Contain("'report' is text");
        unknown.Failures.Single().Should().Contain("no field 'colour'");
    }

    [Fact]
    public async Task Begin_seeds_sys_and_conv_from_the_runs_input()
    {
        var canvas = NodesHarness.Canvas(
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
            History = [new HistoryMessage(HistoryMessage.User, "before")],
        });

        run.Failures.Should().BeEmpty();
        run.Content.Should().StartWith("hi|usr_1|2|blue|").And.Contain("a.txt");
    }

    [Fact]
    public void The_modes_are_in_the_descriptor__and_a_form_with_two_fields_of_a_name_a_choice_without_options_or_a_reserved_name_is_invalid()
    {
        var factory = new BeginNodeFactory();
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);

        factory.Descriptor.UiHints["modes"].Should().Be("conversational,task,webhook");
        factory.Descriptor.Category.Should().Be(NodeCategory.Agent);
        factory.Validate(new NodeDefinition("begin", "begin", J.Parse("""{"inputs":[{"name":"a","type":"text"},{"name":"a","type":"text"},{"name":"c","type":"dropdown"},{"name":"query","type":"text"}]}""")), graph)
            .Issues.Should().HaveCount(3);
        factory.Validate(new NodeDefinition("begin", "begin", J.Parse("""{"inputs":[{"name":"a","type":"text"}]}""")), graph).IsValid.Should().BeTrue();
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
        var canvas = Canvas(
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

/// <summary>Await response (FR-AGT-014), in lockstep.</summary>
[Trait("Category", "Unit")]
public sealed class AwaitResponseNodeTests
{
    private static string Canvas(object config) => NodesHarness.Canvas(
        [Begin(), Node("ask", "await-response", config), Node("say", "message", new { text = "got {{ask.answer}}" })],
        [Edge("begin", "ask"), Edge("ask", "say")]);

    [Fact]
    public async Task The_run_suspends_with_the_question__and_the_reply_is_the_answer()
    {
        JsonElement? asked = null;
        var waiting = await RunAsync(Canvas(new { prompt = "Your name, {{sys.query}}?" }), new AgentRunInput { Query = "friend" }, question =>
        {
            asked = question;
            return null;
        });
        var answered = await RunAsync(Canvas(new { prompt = "Your name?" }), reply: _ => J.Parse("\"Ada\""));

        waiting.Events.OfType<RequestInfoEvent>().Should().ContainSingle();
        asked!.Value.GetProperty("data").GetProperty("prompt").GetString().Should().Be("Your name, friend?");
        waiting.Completed.Should().NotContain(completed => completed.StartsWith("ask", StringComparison.Ordinal));
        answered.Content.Should().Be("got Ada");
        answered.Outputs("ask").GetProperty("answer").GetString().Should().Be("Ada");
    }

    [Fact]
    public async Task A_form_reply_is_checked_against_its_schema()
    {
        var schema = new { type = "object", properties = new { age = new { type = "integer" } }, required = new[] { "age" } };

        var good = await RunAsync(Canvas(new { prompt = "Age?", schema }), reply: question =>
        {
            question.GetProperty("data").GetProperty("schema").GetProperty("required")[0].GetString().Should().Be("age");
            return J.Parse("""{"age":30}""");
        });
        var bad = await RunAsync(Canvas(new { prompt = "Age?", schema }), reply: _ => J.Parse("""{"age":"old"}"""));

        good.Failures.Should().BeEmpty();
        good.Outputs("ask").GetProperty("answer").GetProperty("age").GetInt32().Should().Be(30);
        bad.Failures.Should().ContainSingle().Which.Should().StartWith(AwaitResponseNodeFactory.ReplyInvalidCode);
    }
}

/// <summary>Switch (FR-AGT-015).</summary>
[Trait("Category", "Unit")]
public sealed class SwitchNodeTests
{
    private static string Canvas(params object[] cases) => NodesHarness.Canvas(
        [
            Begin(), Node("route", "switch", new { cases }),
            Node("first", "message", new { text = "first" }), Node("second", "message", new { text = "second" }), Node("other", "message", new { text = "other" }),
        ],
        [Edge("begin", "route"), Edge("route", "first", "first"), Edge("route", "second", "second"), Edge("route", "other")]);

    [Fact]
    public async Task The_first_case_that_holds_wins__and_default_when_none_does()
    {
        var both = Canvas(
            new { name = "first", condition = J.Condition("{{sys.query}}", "contains", "a") },
            new { name = "second", condition = J.Condition("{{sys.query}}", "starts_with", "a") });

        (await RunAsync(both, new AgentRunInput { Query = "abc" })).Content.Should().Be("first");
        (await RunAsync(both, new AgentRunInput { Query = "xyz" })).Content.Should().Be("other");
        (await RunAsync(both, new AgentRunInput { Query = "xyz" })).Outputs("route").GetProperty("case").GetString().Should().Be("default");
    }

    [Fact]
    public async Task Groups_combine_with_and_and_or()
    {
        var canvas = Canvas(
            new { name = "first", condition = J.Group("and", J.Condition("{{sys.query}}", "not_empty"), J.Condition("{{sys.query}}", "ends_with", "z")) },
            new { name = "second", condition = J.Group("or", J.Condition("{{sys.query}}", "equals", "b"), J.Condition("{{sys.conversation_turns}}", "greater_than", 2)) });

        (await RunAsync(canvas, new AgentRunInput { Query = "xyz" })).Content.Should().Be("first");
        (await RunAsync(canvas, new AgentRunInput { Query = "b" })).Content.Should().Be("second");
        (await RunAsync(canvas, new AgentRunInput { Query = "q", ConversationTurns = 3 })).Content.Should().Be("second");
        (await RunAsync(canvas, new AgentRunInput { Query = "q" })).Content.Should().Be("other");
    }

    [Fact]
    public void A_case_named_as_a_port_of_every_node__twice__or_without_a_condition_is_invalid()
    {
        var factory = new SwitchNodeFactory();
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);
        var config = J.Parse("""{"cases":[{"name":"default","condition":{"kind":"condition","left":1,"operator":"equals","right":1}},{"name":"a","condition":{"kind":"nonsense"}},{"name":"a","condition":{"kind":"condition","left":1,"operator":"is_empty"}},{"name":"b"}]}""");

        factory.Validate(new NodeDefinition("route", "switch", config), graph).Issues.Should().HaveCount(4);
        factory.Descriptor.ConfiguredOutputs.Should().Be("cases");
    }
}

/// <summary>Text (FR-AGT-023).</summary>
[Trait("Category", "Unit")]
public sealed class TextNodeTests
{
    [Fact]
    public async Task A_text_is_split_by_several_delimiters__and_values_are_merged_by_a_template()
    {
        var canvas = Canvas(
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
        var run = await RunAsync(Canvas([Begin(), Node("split", "text", new { operation = "split", text = "{{sys.query}}" })], [Edge("begin", "split")]));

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
        var canvas = Canvas(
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
        async Task<string> Failure(object assignment) => (await RunAsync(Canvas(
            [Begin(), Node("assign", "variable-assigner", new { assignments = new[] { assignment } })], [Edge("begin", "assign")], _variables))).Failures.Single();

        (await Failure(new { variable = "conv.count", operation = "set", value = "text" })).Should().StartWith(VariableAssignerNodeFactory.AssignmentInvalidCode);
        (await Failure(new { variable = "conv.name", operation = "add", value = 1 })).Should().Contain("add takes a number");
        (await Failure(new { variable = "conv.count", operation = "append", value = 1 })).Should().Contain("append takes");
        (await Failure(new { variable = "loop.index", operation = "set", value = 1 })).Should().Contain("not in a loop");
    }

    [Fact]
    public void The_operations_follow_the_types()
    {
        JsonElement Number(decimal value) => JsonSerializer.SerializeToElement(value);

        VariableAssignerNodeFactory.Apply("add", default, Number(2), null).Value!.Value.GetDecimal().Should().Be(2);
        VariableAssignerNodeFactory.Apply("append", default, J.Parse("1"), null).Value!.Value.GetArrayLength().Should().Be(1);
        VariableAssignerNodeFactory.Apply("append", J.Parse("\"a\""), null, "string").Problem.Should().NotBeNull();
        VariableAssignerNodeFactory.Apply("clear", J.Parse("[1]"), null, null).Value!.Value.GetArrayLength().Should().Be(0);
        VariableAssignerNodeFactory.Apply("set", J.Parse("1"), J.Parse("null"), "number").Problem.Should().BeNull();
        VariableAssignerNodeFactory.Apply("set", J.Parse("1"), null, "number").Problem.Should().NotBeNull();
        VariableAssignerNodeFactory.Apply("multiply", J.Parse("1"), Number(2), "number").Problem.Should().Contain("not an operation");
        VariableAssignerNodeFactory.Apply("add", J.Parse("{}"), Number(2), "object").Problem.Should().NotBeNull();
        VariableAssignerNodeFactory.Target("conv.a").Should().Be(("conv", "a"));
        VariableAssignerNodeFactory.Target("sys.query").Should().BeNull();
        VariableAssignerNodeFactory.Target("conv.").Should().BeNull();
        VariableAssignerNodeFactory.Target("nodot").Should().BeNull();
        new VariableAssignerNodeFactory().Validate(new NodeDefinition("a", "variable-assigner", J.Parse("""{"assignments":[{"variable":"env.x","operation":"set"},{"operation":"set"}]}""")), new GraphValidationContext(NodeCategory.Agent, [], []))
            .Issues.Should().HaveCount(2);
    }
}

/// <summary>Variable aggregator (FR-AGT-027).</summary>
[Trait("Category", "Unit")]
public sealed class VariableAggregatorNodeTests
{
    [Fact]
    public async Task The_value_of_the_branch_that_ran_is_taken()
    {
        var canvas = Canvas(
            [
                Begin(),
                Node("route", "switch", new { cases = new[] { new { name = "left", condition = J.Condition("{{sys.query}}", "equals", "l") } } }),
                Node("l", "text", new { operation = "merge", text = "from left" }),
                Node("r", "text", new { operation = "merge", text = "from right" }),
                Node("join", "variable-aggregator", new { sources = new[] { "{{l.text}}", "{{r.text}}" } }),
            ],
            [Edge("begin", "route"), Edge("route", "l", "left"), Edge("route", "r"), Edge("l", "join"), Edge("r", "join")]);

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
