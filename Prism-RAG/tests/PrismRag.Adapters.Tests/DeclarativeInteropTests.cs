using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows.Declarative;
using Microsoft.Extensions.AI;
using PrismRag.Adapters.Declarative;
using PrismRag.AI.Canvas;

namespace PrismRag.Adapters.Tests;

/// <summary>
/// The declarative-workflow adapter (ADR-010): a canvas of the supported subset goes to the framework's format, which the
/// framework builds, and back unchanged; everything outside the subset is reported, in either direction.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DeclarativeInteropTests
{
    private const string Supported = """
        {
          "schemaVersion": "1.0",
          "kind": "agent",
          "variables": { "conversation": [ { "key": "name", "type": "string" }, { "key": "tries", "type": "string" } ] },
          "nodes": [
            { "id": "begin", "type": "begin", "config": { "mode": "conversational" } },
            { "id": "remember", "type": "variable-assigner", "config": { "assignments": [ { "variable": "conv.name", "operation": "set", "value": "{{sys.query}}" } ] } },
            { "id": "count", "type": "variable-assigner", "config": { "assignments": [ { "variable": "conv.tries", "operation": "set", "value": 3 } ] } },
            { "id": "greet", "type": "message", "config": { "text": "Hello {{conv.name}}, you have {{conv.tries}} tries." } },
            { "id": "ask", "type": "await-response", "config": { "prompt": "Which order, {{conv.name}}?" } },
            { "id": "confirm", "type": "message", "config": { "text": "Order {{ask.answer}} is on its way." } }
          ],
          "edges": [
            { "from": "begin", "to": "remember" },
            { "from": "remember", "to": "count" },
            { "from": "count", "to": "greet" },
            { "from": "greet", "to": "ask" },
            { "from": "ask", "to": "confirm" }
          ]
        }
        """;

    [Fact]
    public void A_canvas_of_the_supported_subset__goes_to_the_declarative_format__and_comes_back_unchanged()
    {
        var canvas = CanvasSerializer.Deserialize(Supported);

        var exported = DeclarativeInterop.Export(canvas);
        var imported = DeclarativeInterop.Import(exported.Yaml);

        exported.Issues.Should().BeEmpty();
        imported.Issues.Should().BeEmpty();
        CanvasSerializer.DefinitionHash(imported.Canvas!).Should().Be(CanvasSerializer.DefinitionHash(canvas), "the round trip gives back the same definition:\n{0}\n{1}", exported.Yaml, CanvasSerializer.Serialize(imported.Canvas!));
    }

    [Fact]
    public void The_exported_workflow__is_one_the_framework_builds()
    {
        var exported = DeclarativeInterop.Export(CanvasSerializer.Deserialize(Supported));

        var build = () => DeclarativeWorkflowBuilder.Build<string>(new StringReader(exported.Yaml), new DeclarativeWorkflowOptions(new NoAgents()));

        build.Should().NotThrow(exported.Yaml);
        exported.Yaml.Should().Contain("kind: SendActivity").And.Contain("kind: SetVariable").And.Contain("kind: Question").And.Contain("=System.LastMessage.Text").And.Contain("{Local.name}").And.Contain("Local.ask_answer");
    }

    [Fact]
    public void Constructs_outside_the_subset__are_left_out_of_the_export__and_each_is_reported()
    {
        var canvas = CanvasSerializer.Deserialize("""
            {
              "schemaVersion": "1.0", "kind": "agent",
              "nodes": [
                { "id": "begin", "type": "begin", "config": { "mode": "task", "greeting": "Hi", "inputs": [ { "name": "x", "type": "text" } ] } },
                { "id": "think", "type": "agent", "config": { "model": "m" } },
                { "id": "route", "type": "switch", "config": { "cases": [] } },
                { "id": "say", "type": "message", "config": { "text": "{{ think.content | upcase }} {% if x %}y{% endif %}", "attachments": [ { "name": "a", "blobKey": "b" } ] } },
                { "id": "more", "type": "variable-assigner", "config": { "assignments": [ { "variable": "conv.list", "operation": "append", "value": "x" }, { "variable": "conv.mixed", "operation": "set", "value": "a {{sys.query}} b" }, { "variable": "conv.obj", "operation": "set", "value": { "a": 1 } } ] } },
                { "id": "form", "type": "await-response", "config": { "prompt": "Fill in", "schema": { "type": "object" } } },
                { "id": "alone", "type": "message", "config": { "text": "never reached" } }
              ],
              "edges": [
                { "from": "begin", "to": "think" }, { "from": "think", "to": "route" }, { "from": "route", "to": "say" },
                { "from": "route", "to": "alone", "port": "case-2" }, { "from": "say", "to": "more" }, { "from": "more", "to": "form" }
              ]
            }
            """);

        var exported = DeclarativeInterop.Export(canvas);

        exported.Issues.Select(issue => (issue.Element, issue.Construct)).Should().Contain(
        [
            ("begin", "mode"), ("begin", "greeting"), ("begin", "inputs"), ("think", "agent"), ("route", "switch"), ("route", "branch"),
            ("say", "attachments"), ("say", "template"), ("more", "append"), ("more", "template"), ("more", "value"), ("form", "schema"), ("alone", "message"),
        ]);
        exported.Yaml.Should().Contain("id: say").And.Contain("id: form").And.NotContain("id: think").And.NotContain("never reached");
    }

    [Fact]
    public void A_workflow_with_branches_jumps_and_agents__imports_its_supported_actions__and_reports_the_rest()
    {
        const string yaml = """
            kind: Workflow
            trigger:
              kind: OnConversationStart
              id: workflow_demo
              actions:
                - kind: SetVariable
                  id: set_project
                  variable: Local.OriginalInput
                  value: =System.LastMessage.Text
                - kind: InvokeAzureAgent
                  id: ask_agent
                  agent:
                    name: StudentAgent
                - kind: Question
                  id: question_confirm
                  property: Local.ConfirmedInput
                  prompt:
                    kind: Message
                    text:
                      - "CONFIRM:"
                  entity:
                    kind: NumberPrebuiltEntity
                - kind: ConditionGroup
                  id: check_completion
                  conditions:
                    - condition: =Local.OriginalInput <> Local.ConfirmedInput
                      id: check_confirm
                      actions:
                        - kind: GotoAction
                          id: goto_again
                          actionId: question_confirm
                - kind: SendActivity
                  id: sendActivity_confirmed
                  activity: |-
                    You entered {Local.OriginalInput}, confirmed as {Local.ConfirmedInput}, at {Now()}.
                - kind: EndConversation
                  id: end
            """;

        var imported = DeclarativeInterop.Import(yaml);
        var canvas = imported.Canvas!;

        canvas.Nodes.Select(node => (node.Id, node.Type)).Should().Equal(("begin", "begin"), ("set_project", "variable-assigner"), ("question_confirm", "await-response"), ("sendActivity_confirmed", "message"));
        canvas.Edges.Select(edge => (edge.From, edge.To)).Should().Equal(("begin", "set_project"), ("set_project", "question_confirm"), ("question_confirm", "sendActivity_confirmed"));
        canvas.Nodes[3].Config.GetProperty("text").GetString().Should().Be("You entered {{conv.OriginalInput}}, confirmed as {{question_confirm.answer}}, at {Now()}.");
        canvas.Nodes[1].Config.GetProperty("assignments")[0].GetProperty("value").GetString().Should().Be("{{sys.query}}");
        canvas.Variables.Conversation.Select(variable => variable.Key).Should().Equal("OriginalInput");
        imported.Issues.Select(issue => (issue.Element, issue.Construct)).Should().BeEquivalentTo(
            [("ask_agent", "InvokeAzureAgent"), ("question_confirm", "NumberPrebuiltEntity"), ("check_completion", "ConditionGroup"), ("sendActivity_confirmed", "expression")]);
    }

    [Theory]
    [InlineData("value: 42", 42.0)]
    [InlineData("value: =7", 7.0)]
    [InlineData("value: true", true)]
    [InlineData("value: =false", false)]
    [InlineData("value: plain text", "plain text")]
    [InlineData("value: '=\"a \"\"quoted\"\" text\"'", "a \"quoted\" text")]
    public void A_set_variable__imports_its_literal(string value, object expected)
    {
        var imported = DeclarativeInterop.Import($"""
            kind: Workflow
            trigger:
              kind: OnConversationStart
              id: t
              actions:
                - kind: SetVariable
                  id: set
                  variable: Local.x
                  {value}
            """);

        imported.Issues.Should().BeEmpty();
        var given = imported.Canvas!.Nodes[1].Config.GetProperty("assignments")[0].GetProperty("value");
        object? actual = given.ValueKind switch
        {
            JsonValueKind.Number => given.GetDouble(),
            JsonValueKind.True or JsonValueKind.False => given.GetBoolean(),
            _ => given.GetString(),
        };
        actual.Should().Be(expected);
    }

    [Fact]
    public void A_literal_that_starts_with_an_equals_sign__survives_the_round_trip_as_text()
    {
        var canvas = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"agent","variables":{"conversation":[{"key":"x","type":"string"}]},
             "nodes":[{"id":"begin","type":"begin","config":{"mode":"conversational"}},
                      {"id":"set","type":"variable-assigner","config":{"assignments":[{"variable":"conv.x","operation":"set","value":"=1+1 \"quoted\""}]}}],
             "edges":[{"from":"begin","to":"set"}]}
            """);

        var back = DeclarativeInterop.Import(DeclarativeInterop.Export(canvas).Yaml);

        back.Canvas!.Nodes[1].Config.GetProperty("assignments")[0].GetProperty("value").GetString().Should().Be("=1+1 \"quoted\"");
    }

    [Fact]
    public void A_text_of_several_lines_with_quotes__survives_the_round_trip()
    {
        const string text = "Line one: it's {{conv.x}}\n\n  indented \"two\"\nlast";
        var canvas = new CanvasDocument
        {
            Kind = CanvasKind.Agent,
            Variables = new CanvasVariables { Conversation = [new CanvasVariable("x")] },
            Nodes = [new CanvasNode("begin", "begin") { Config = JsonDocument.Parse("""{"mode":"conversational"}""").RootElement.Clone() }, new CanvasNode("say", "message") { Config = JsonSerializer.SerializeToElement(new { text }) }],
            Edges = [new CanvasEdge("begin", "say")],
        };

        var exported = DeclarativeInterop.Export(canvas);
        var back = DeclarativeInterop.Import(exported.Yaml);

        back.Issues.Should().BeEmpty(exported.Yaml);
        back.Canvas!.Nodes[1].Config.GetProperty("text").GetString().Should().Be(text, exported.Yaml);
    }

    [Theory]
    [InlineData("SetVariable", "variable: Global.x\n      value: 1", "SetVariable")]
    [InlineData("SetVariable", "variable: Local.x\n      value: =Upper(Local.y)", "expression")]
    [InlineData("SetVariable", "variable: Local.x", "value")]
    [InlineData("SendActivity", "activity:\n        kind: AdaptiveCard", "SendActivity")]
    public void An_action_it_cannot_carry__is_left_out_and_reported(string kind, string body, string construct)
    {
        var imported = DeclarativeInterop.Import($"""
            kind: Workflow
            trigger:
              kind: OnConversationStart
              id: t
              actions:
                - kind: {kind}
                  id: act
                  {body}
            """);

        imported.Canvas!.Nodes.Should().ContainSingle();
        imported.Issues.Should().ContainSingle().Which.Construct.Should().Be(construct);
    }

    [Theory]
    [InlineData("kind: AdaptiveDialog\nbeginDialog: {}")]
    [InlineData("just text")]
    [InlineData("kind: Workflow")]
    public void A_document_that_is_not_a_declarative_workflow__gives_no_canvas(string yaml)
    {
        var imported = DeclarativeInterop.Import(yaml);

        imported.Canvas.Should().BeNull();
        imported.Issues.Should().ContainSingle();
    }

    [Fact]
    public void Another_trigger__and_repeated_ids__are_imported_as_a_conversation_with_unique_nodes()
    {
        var imported = DeclarativeInterop.Import("""
            kind: Workflow
            trigger:
              kind: OnActivity
              id: t
              actions:
                - kind: SendActivity
                  id: say
                  activity: One
                - kind: SendActivity
                  id: say
                  activity:
                    kind: Message
                    text:
                      - Two
                - kind: SendActivity
                  id: begin
                  activity: Three
            """);

        imported.Canvas!.Nodes.Select(node => node.Id).Should().Equal("begin", "say", "say_2", "action_begin");
        imported.Canvas.Nodes[2].Config.GetProperty("text").GetString().Should().Be("Two");
        imported.Issues.Should().ContainSingle().Which.Construct.Should().Be("OnActivity");
    }

    [Fact]
    public void A_pipeline__and_a_canvas_without_begin__export_nothing__and_say_why()
    {
        var pipeline = DeclarativeInterop.Export(new CanvasDocument { Kind = CanvasKind.Pipeline, Nodes = [new CanvasNode("begin", "begin")] });
        var headless = DeclarativeInterop.Export(new CanvasDocument { Kind = CanvasKind.Agent, Nodes = [new CanvasNode("say", "message")] });

        pipeline.Issues.Should().ContainSingle().Which.Construct.Should().Be("pipeline");
        headless.Issues.Should().ContainSingle().Which.Construct.Should().Be("begin");
        pipeline.Yaml.Should().Contain("actions: []");
    }

    [Fact]
    public void A_chain_that_loops_back__is_exported_up_to_the_loop()
    {
        var canvas = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"agent",
             "nodes":[{"id":"begin","type":"begin"},{"id":"a","type":"message","config":{"text":"A"}},{"id":"b","type":"message","config":{"text":"B {{other.thing}}"}}],
             "edges":[{"from":"begin","to":"a"},{"from":"a","to":"b"},{"from":"b","to":"a"}]}
            """);

        var exported = DeclarativeInterop.Export(canvas);

        exported.Issues.Select(issue => issue.Construct).Should().BeEquivalentTo(["cycle", "reference"]);
        exported.Yaml.Should().Contain("activity: A").And.Contain("B {{other.thing}}");
    }

    [Fact]
    public async Task The_routes__convert_both_ways__and_refuse_what_they_cannot_read()
    {
        await using var host = await AdapterHost.StartAsync(AdapterHost.Enabled(DeclarativeAdapterPlugin.PluginId), TestContext.Current.CancellationToken);
        using var canvas = JsonDocument.Parse(Supported);

        using var export = await host.Client.PostAsJsonAsync(new Uri("http://localhost/api/v1/agents/declarative:export"), new { canvas = canvas.RootElement }, TestContext.Current.CancellationToken);
        var exported = await export.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        using var import = await host.Client.PostAsJsonAsync(new Uri("http://localhost/api/v1/agents/declarative:import"), new { yaml = exported.GetProperty("yaml").GetString() }, TestContext.Current.CancellationToken);
        var imported = await import.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        using var notWorkflow = await host.Client.PostAsJsonAsync(new Uri("http://localhost/api/v1/agents/declarative:import"), new { yaml = "kind: Other" }, TestContext.Current.CancellationToken);
        using var empty = await host.Client.PostAsJsonAsync(new Uri("http://localhost/api/v1/agents/declarative:import"), new { yaml = " " }, TestContext.Current.CancellationToken);
        using var badCanvas = await host.Client.PostAsJsonAsync(new Uri("http://localhost/api/v1/agents/declarative:export"), new { canvas = new { kind = "agent" } }, TestContext.Current.CancellationToken);

        export.StatusCode.Should().Be(HttpStatusCode.OK);
        exported.GetProperty("issues").GetArrayLength().Should().Be(0);
        import.StatusCode.Should().Be(HttpStatusCode.OK);
        CanvasSerializer.DefinitionHash(CanvasSerializer.Deserialize(imported.GetProperty("canvas").GetRawText())).Should().Be(CanvasSerializer.DefinitionHash(CanvasSerializer.Deserialize(Supported)));
        notWorkflow.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        badCanvas.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badCanvas.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(DeclarativeErrorCodes.Invalid);
    }

    // The framework builds a workflow without calling an agent; one that runs it would need a provider that does.
    private sealed class NoAgents : ResponseAgentProvider
    {
        public override Task<string> CreateConversationAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override Task<ChatMessage> CreateMessageAsync(string conversationId, ChatMessage conversationMessage, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override IAsyncEnumerable<AgentResponseUpdate> InvokeAgentAsync(string agentId, string? agentVersion, string? conversationId, IEnumerable<ChatMessage>? messages, IDictionary<string, object?>? inputArguments, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override Task<ChatMessage> GetMessageAsync(string conversationId, string messageId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override IAsyncEnumerable<ChatMessage> GetMessagesAsync(string conversationId, int? limit = null, string? after = null, string? before = null, bool newestFirst = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
