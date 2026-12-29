using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Compilation;
using Prism.Workflows.Dsl.Validation;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>T12.1 (STU-FLW-9; STU-DEP-4, STU-DEP-10): a flow that uses only what Prism AI Workflow's document format expresses is written as such a
/// document, which Prism AI Workflow's own validator accepts; a flow that does not names each node that prevents it, with the reason. With
/// <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c> the committed document is written again, for review.</summary>
public sealed class WorkflowDocumentExportTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "fixtures");

    private static CanvasDocument Golden(string path) => CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, path))).Document!;

    private static DslParseResult Validate(string text) => DslParser.Parse(text, new DslEnvironment { EnforceEgress = true });

    [Fact]
    public void An_exportable_golden_flow_gives_the_committed_document_and_Prism_AI_Workflow_accepts_it()
    {
        var export = WorkflowDocumentExporter.Export(Golden("workflow-export/order-settlement.flow.json"), "order-settlement", "3.0.0", "Settles an order once finance approves.");

        export.Blockers.Should().BeEmpty();
        export.IsExportable.Should().BeTrue();
        var text = export.Text!;
        var committed = Path.Combine(Folder, "workflow-export", "order-settlement" + WorkflowDocumentExporter.FileSuffix);
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), "order-settlement" + WorkflowDocumentExporter.FileSuffix), text);
        }
        else
        {
            File.ReadAllText(committed).ReplaceLineEndings("\n").Should().Be(text, "the export changed: review it, then write it again with PRISM_STUDIO_UPDATE_GOLDEN=1");
        }

        var parsed = Validate(text);
        parsed.IsValid.Should().BeTrue(parsed.Validation.Describe());
        parsed.Validation.Diagnostics.Should().BeEmpty(parsed.Validation.Describe());
        DslSchemaValidator.Validate(JsonNode.Parse(text)).Should().BeEmpty();
        parsed.Document!.Name.Should().Be("order-settlement");
        parsed.Document.Start.Should().Be("fetch-order");
        parsed.Document.Nodes.Select(n => n.Id).Should().Equal("fetch-order", "summarise", "approve", "cool-off", "settle", "settle-small", "report-missing", "await-receipt");
    }

    [Fact]
    public void An_unexportable_golden_flow_names_the_node_and_the_reason()
    {
        var triage = WorkflowDocumentExporter.Export(Golden("canvases/flow-triage.json"), "flow-triage", "1.0.0");

        triage.IsExportable.Should().BeFalse();
        triage.Document.Should().BeNull();
        triage.Text.Should().BeNull();
        triage.Blockers.Should().Contain(b => b.Node == "triage" && b.Reason.Contains("STU-DEP-10", StringComparison.Ordinal));
        triage.Blockers.Should().Contain(b => b.Node == "begin" && b.Reason.Contains("conversational", StringComparison.Ordinal));
        triage.Blockers.Should().Contain(b => b.Node == "bill" && b.Reason.Contains("conversation", StringComparison.Ordinal));
        triage.Blockers.Should().OnlyContain(b => b.Node != null && b.Reason.Length > 0);

        var loop = WorkflowDocumentExporter.Export(Golden("canvases/flow-loop.json"), "flow-loop", "1.0.0");
        loop.Blockers.Should().Contain(b => b.Node == "repeat" && b.Reason.Contains("no loop", StringComparison.Ordinal));
    }

    [Fact]
    public void A_design_of_another_kind_or_a_bad_name_is_refused_as_a_whole()
    {
        var agent = new CanvasDocument { Kind = CanvasKind.Agent, Nodes = [] };
        WorkflowDocumentExporter.Export(agent, "a", "1.0.0").Blockers.Should().ContainSingle().Which.Node.Should().BeNull();

        var flow = Flow([Http("call", "https://api.example.com/x")], [("begin", "call", null)]);
        var bad = WorkflowDocumentExporter.Export(flow, "Bad Name", "one");
        bad.Blockers.Select(b => b.Reason).Should().Contain(r => r.Contains("not a document's name", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("not a semantic version", StringComparison.Ordinal));

        var none = new CanvasDocument { Kind = CanvasKind.Flow, Nodes = [Node("call", "http-request", """{"url":"https://a.example"}""")] };
        WorkflowDocumentExporter.Export(none, "n", "1.0.0").Blockers.Should().ContainSingle().Which.Reason.Should().Contain("one begin node");
    }

    [Fact]
    public void The_start_must_lead_to_one_step()
    {
        Reasons(Flow([], [])).Should().Contain(("begin", "Nothing follows the start."));
        var two = Flow([Http("a", "https://a.example"), Http("b", "https://b.example")], [("begin", "a", null), ("begin", "b", null)]);
        Reasons(two).Should().Contain(r => r.Node == "begin" && r.Reason.Contains("leads to several", StringComparison.Ordinal));
        var first = Flow([Node("route", "switch", """{"cases":[{"name":"x","rule":{"left":"a","operator":"equals","right":"a"}}]}"""), Http("a", "https://a.example")],
            [("begin", "route", null), ("route", "a", "x")]);
        Reasons(first).Should().Contain(r => r.Node == "route" && r.Reason.Contains("a switch is not one", StringComparison.Ordinal));
    }

    [Fact]
    public void The_begin_form_becomes_the_context_and_a_file_field_is_refused()
    {
        var flow = Flow([Http("a", "https://a.example")], [("begin", "a", null)],
            beginConfig: """{"mode":"webhook","inputs":[{"name":"note","type":"paragraph"},{"name":"flag","type":"boolean"},{"name":"blob","type":"json"},{"name":"choice","type":"dropdown"}]}""");
        var export = WorkflowDocumentExporter.Export(flow, "f", "1.0.0");
        export.Blockers.Should().BeEmpty();
        var context = export.Document!["context"]!.AsObject();
        context["properties"]!["flag"]!["type"]!.GetValue<string>().Should().Be("boolean");
        context["properties"]!["choice"]!.AsObject().ContainsKey("enum").Should().BeFalse();
        context.ContainsKey("required").Should().BeFalse();
        Validate(export.Text!).IsValid.Should().BeTrue();

        var file = Flow([Http("a", "https://a.example")], [("begin", "a", null)], beginConfig: """{"mode":"task","inputs":[{"name":"upload","type":"file"}]}""");
        Reasons(file).Should().Contain(r => r.Node == "begin" && r.Reason.Contains("'upload' is a file", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("agent", "STU-DEP-10")]
    [InlineData("team", "STU-DEP-10")]
    [InlineData("subflow", "STU-DEP-4")]
    [InlineData("iteration", "STU-DEP-4")]
    [InlineData("code", "no code")]
    [InlineData("tool", "catalogue tool")]
    [InlineData("variable-assigner", "no variables")]
    [InlineData("plugin-thing", "not one of the node kinds")]
    public void A_node_without_a_counterpart_is_named_with_its_reason(string type, string reason)
    {
        var flow = Flow([Node("step", type, "{}")], [("begin", "step", null)]);
        Reasons(flow).Should().Contain(r => r.Node == "step" && r.Reason.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void A_node_id_failure_handling_and_a_join_are_refused()
    {
        var flow = Flow(
            [Node("Call_One", "http-request", """{"url":"https://a.example","onError":{"retries":2}}"""), Http("b", "https://b.example"),
             Node("c", "http-request", """{"url":"https://c.example","onError":{"action":"branch"}}"""), Http("d", "https://d.example")],
            [("begin", "Call_One", null), ("Call_One", "b", null), ("c", "b", null), ("c", "d", "error")]);
        var reasons = Reasons(flow);
        reasons.Should().Contain(r => r.Node == "Call_One" && r.Reason.Contains("not a document's node id", StringComparison.Ordinal));
        reasons.Should().Contain(r => r.Node == "Call_One" && r.Reason.Contains("handling of a failure", StringComparison.Ordinal));
        reasons.Should().Contain(r => r.Node == "b" && r.Reason.Contains("Several paths join here", StringComparison.Ordinal));
        reasons.Should().Contain(r => r.Node == "c" && r.Reason.Contains("error path", StringComparison.Ordinal));
    }

    [Fact]
    public void A_model_needs_a_named_model_and_no_structured_fields()
    {
        Reasons(Flow([Node("m", "model", """{"prompt":"Hi"}""")], [("begin", "m", null)]))
            .Should().Contain(r => r.Node == "m" && r.Reason.Contains("default model", StringComparison.Ordinal));
        Reasons(Flow([Node("m", "model", """{"model":{"target":"route:fast","temperature":0.2},"prompt":"Hi","output":{"answer":{"type":"text"}}}""")], [("begin", "m", null)]))
            .Should().Contain(r => r.Reason.Contains("chosen with settings", StringComparison.Ordinal))
            .And.Contain(r => r.Reason.Contains("structured output", StringComparison.Ordinal));

        var plain = Export(Flow([Node("m", "model", """{"model":"openai/gpt-4o"}""")], [("begin", "m", null)]));
        plain["nodes"]![0]!["prompt"]!.GetValue<string>().Should().Be("{{ $ctx.query }}");
    }

    [Fact]
    public void A_request_needs_a_plain_host_no_credential_and_a_json_response()
    {
        var flow = Flow([Node("h", "http-request", """{"url":"https://{{env.host}}/x","credential":"crm","responseType":"text","timeoutMs":1500,"method":"DELETE"}""")],
            [("begin", "h", null)], environment: [new CanvasEnvironmentVariable("host") { Value = "api.example.com" }]);
        var reasons = Reasons(flow);
        reasons.Should().Contain(r => r.Reason.Contains("credential", StringComparison.Ordinal))
            .And.Contain(r => r.Reason.Contains("as text", StringComparison.Ordinal))
            .And.Contain(r => r.Reason.Contains("name its host plainly", StringComparison.Ordinal));

        var ok = Export(Flow([Node("h", "http-request", """{"url":"https://API.example.com/x","timeoutMs":1500,"method":"PUT","headers":{"X-Region":"{{env.region}}"}}""")],
            [("begin", "h", null)], environment: [new CanvasEnvironmentVariable("region") { Value = "eu" }]));
        var node = ok["nodes"]![0]!;
        node["timeoutSeconds"]!.GetValue<int>().Should().Be(2);
        node["method"]!.GetValue<string>().Should().Be("PUT");
        node["headers"]!["X-Region"]!.GetValue<string>().Should().Be("eu", "a plain environment value is written in");
        node["allowedHosts"]![0]!.GetValue<string>().Should().Be("api.example.com");
    }

    [Fact]
    public void References_reach_the_start_and_the_previous_node_only()
    {
        var flow = Flow(
            [Http("a", "https://a.example"), Http("b", "https://b.example"),
             Node("c", "http-request", """{"url":"https://c.example","body":"{{a.body}} {{b.headers}} {{conv.ticket}} {{env.key}} {{env.none}} {{sys.user}} {{begin.files}} {{b[\"x y\"]}} {{b.body | upcase}}"}""")],
            [("begin", "a", null), ("a", "b", null), ("b", "c", null)],
            environment: [new CanvasEnvironmentVariable("key", Secret: true) { Credential = "crm" }]);
        var reasons = Reasons(flow);
        reasons.Should().Contain(r => r.Node == "c" && r.Reason.Contains("uses template tags or filters", StringComparison.Ordinal));

        var each = Flow(
            [Http("a", "https://a.example"), Http("b", "https://b.example"),
             Node("c", "http-request", """{"url":"https://c.example","body":"{{a.body}} {{b.headers}} {{conv.ticket}} {{env.key}} {{env.none}} {{sys.user}} {{begin.files}} {{b.body[\"x y\"]}}"}""")],
            [("begin", "a", null), ("a", "b", null), ("b", "c", null)],
            environment: [new CanvasEnvironmentVariable("key", Secret: true) { Credential = "crm" }]);
        var found = Reasons(each).Where(r => r.Node == "c").Select(r => r.Reason).ToList();
        found.Should().Contain(r => r.Contains("{{a.body}} reads the node 'a'", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{b.headers}} reads an output", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{conv.ticket}} reads a variable", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{env.key}} reads a secret", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{env.none}} reads no plain value", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{sys.user}} has no counterpart", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("{{begin.files}} has no counterpart", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("quoted name", StringComparison.Ordinal));
    }

    [Fact]
    public void A_wait_events_payload_and_an_index_are_read_as_data()
    {
        var document = Export(Flow(
            [Node("w", "wait-event", """{"topic":"orders.paid"}"""), Node("h", "http-request", """{"url":"https://a.example/{{w.event.lines[0].sku}}"}""")],
            [("begin", "w", null), ("w", "h", null)]));
        document["nodes"]![1]!["url"]!.GetValue<string>().Should().Be("https://a.example/{{ $.lines[0].sku }}");
    }

    [Fact]
    public void Rules_become_conditions_on_the_edges_with_the_first_case_winning()
    {
        var flow = Flow(
            [Http("a", "https://a.example"),
             Node("route", "switch", """
                {"cases":[
                  {"name":"vip","rule":{"all":[{"left":"{{a.body.tier}}","operator":"equals","right":"Gold","ignoreCase":true},{"left":"{{a.status}}","operator":"lt","right":-1.5}]}},
                  {"name":"text","rule":{"any":[{"left":"{{a.body.note}}","operator":"contains","right":"x"},{"left":"{{a.body.note}}","operator":"not_contains","right":"y"},
                    {"left":"{{a.body.note}}","operator":"starts_with","right":"a\"b"},{"left":"{{a.body.note}}","operator":"ends_with","right":"z"},
                    {"left":"{{a.body.note}}","operator":"matches","right":"^[a-z]+$"},{"left":"{{a.body.flag}}","operator":"not_equals","right":true},
                    {"left":"{{a.body.flag}}","operator":"equals","right":false},{"left":"{{a.body.none}}","operator":"gte","right":3},
                    {"left":"{{a.status}}","operator":"lte","right":"{{env.limit}}"}]}}
                ]}
                """),
             Http("b", "https://b.example"), Http("c", "https://c.example"), Http("d", "https://d.example")],
            [("begin", "a", null), ("a", "route", null), ("route", "b", "vip"), ("route", "c", "text"), ("route", "d", "else")],
            environment: [new CanvasEnvironmentVariable("limit") { Value = "5" }]);
        var export = WorkflowDocumentExporter.Export(flow, "routes", "1.0.0");
        export.Blockers.Should().BeEmpty();
        var edges = export.Document!["edges"]!.AsArray();
        var vip = edges.Single(e => e!["to"]!.GetValue<string>() == "b")!["when"]!.GetValue<string>();
        vip.Should().Be("(lower($.body.tier) == lower(\"Gold\")) && ($.status < -1.5)");
        var text = edges.Single(e => e!["to"]!.GetValue<string>() == "c")!["when"]!.GetValue<string>();
        text.Should().StartWith("((contains($.body.note, \"x\")) || (!contains($.body.note, \"y\")) || (startsWith($.body.note, \"a\\\"b\"))")
            .And.Contain("matches($.body.note, \"^[a-z]+$\")").And.Contain("$.body.flag != true").And.Contain("$.body.flag == false")
            .And.Contain("$.body.none >= 3").And.Contain("$.status <= \"5\"").And.EndWith("&& (!(" + vip + "))");
        edges.Single(e => e!["to"]!.GetValue<string>() == "d")!["when"]!.GetValue<string>().Should().StartWith("(!(");
        Validate(export.Text!).IsValid.Should().BeTrue(Validate(export.Text!).Validation.Describe());
    }

    [Fact]
    public void Two_cases_to_one_step_and_a_switch_after_a_switch_combine_their_conditions()
    {
        var flow = Flow(
            [Http("a", "https://a.example"),
             Node("one", "switch", """{"cases":[{"name":"x","rule":{"left":"{{a.status}}","operator":"equals","right":1}},{"name":"y","rule":{"left":"{{a.status}}","operator":"equals","right":2}}]}"""),
             Node("two", "switch", """{"cases":[{"name":"z","rule":{"left":"{{a.status}}","operator":"equals","right":3}}]}"""),
             Http("b", "https://b.example"), Http("c", "https://c.example")],
            [("begin", "a", null), ("a", "one", null), ("one", "b", "x"), ("one", "two", "y"), ("two", "c", "z")]);
        var export = WorkflowDocumentExporter.Export(flow, "combined", "1.0.0");
        export.Blockers.Should().BeEmpty();
        var edges = export.Document!["edges"]!.AsArray();
        edges.Single(e => e!["to"]!.GetValue<string>() == "c")!["when"]!.GetValue<string>().Should().Contain("$.status == 2").And.Contain("$.status == 3");

        var twice = Flow(
            [Http("a", "https://a.example"),
             Node("one", "switch", """{"cases":[{"name":"x","rule":{"left":"{{a.status}}","operator":"equals","right":1}},{"name":"y","rule":{"left":"{{a.status}}","operator":"equals","right":2}}]}"""),
             Http("b", "https://b.example")],
            [("begin", "a", null), ("a", "one", null), ("one", "b", "x"), ("one", "b", "y")]);
        var joined = Export(twice);
        joined["edges"]!.AsArray().Where(e => e!["to"]!.GetValue<string>() == "b").Should().ContainSingle()
            .Which!["when"]!.GetValue<string>().Should().Contain(" || ", "two cases of one switch that lead to one step are one edge");
    }

    [Fact]
    public void A_rule_the_expressions_cannot_write_is_refused()
    {
        static CanvasDocument Routed(string rule) => Flow(
            [Http("a", "https://a.example"), Node("route", "switch", $$"""{"cases":[{"name":"x","rule":{{rule}}}]}"""), Http("b", "https://b.example")],
            [("begin", "a", null), ("a", "route", null), ("route", "b", "x")]);

        Reasons(Routed("""{"left":"{{a.status}}","operator":"in","right":[1,2]}""")).Should().Contain(r => r.Reason.Contains("list or an object", StringComparison.Ordinal));
        Reasons(Routed("""{"left":"{{a.status}}","operator":"is_empty"}""")).Should().Contain(r => r.Reason.Contains("'is_empty'", StringComparison.Ordinal));
        Reasons(Routed("""{"left":"{{a.body.x}}","operator":"matches","right":"{{a.body.pattern}}"}""")).Should().Contain(r => r.Reason.Contains("pattern read from the run", StringComparison.Ordinal));
        Reasons(Routed("""{"left":"Order {{a.body.x}}","operator":"equals","right":"x"}""")).Should().Contain(r => r.Reason.Contains("mixes text and references", StringComparison.Ordinal));
        Reasons(Routed("""{"left":"{{a.status}}","operator":"bogus","right":1}""")).Should().Contain(r => r.Reason.Contains("no rule a document can read", StringComparison.Ordinal));
        Reasons(Routed("""{"left":"{{a.status}}","operator":"equals","right":1e30}""")).Should().Contain(r => r.Reason.Contains("beyond what", StringComparison.Ordinal));
    }

    [Fact]
    public void An_approval_becomes_a_gated_node_and_its_other_ports_are_refused()
    {
        var document = Export(Flow([Node("ok", "approval", """{"title":"Go?","assignees":["user:ada","role:admin"],"onExpiry":"approve","allowModification":true}"""), Http("b", "https://b.example")],
            [("begin", "ok", null), ("ok", "b", "approved")]));
        var gate = document["nodes"]![0]!["gate"]!;
        gate["onExpiry"]!["action"]!.GetValue<string>().Should().Be("autoApprove");
        gate["allowModification"]!.GetValue<bool>().Should().BeTrue();
        gate["reason"]!.GetValue<string>().Should().Be("Go?");
        Export(Flow([Node("ok", "approval", """{"title":"Go?","assignees":["user:ada"],"onExpiry":"fail"}""")], [("begin", "ok", null)]))["nodes"]![0]!["gate"]!["onExpiry"]!["action"]!
            .GetValue<string>().Should().Be("deadStop");

        var refused = Flow(
            [Node("ok", "approval", """{"title":"Approve {{begin.query}}?","details":"{{begin.query}}","assignees":["ada"],"expiresAfter":"soon"}"""), Http("b", "https://b.example"), Http("c", "https://c.example")],
            [("begin", "ok", null), ("ok", "b", "approved"), ("ok", "c", "rejected")]);
        var reasons = Reasons(refused).Where(r => r.Node == "ok").Select(r => r.Reason).ToList();
        reasons.Should().Contain(r => r.Contains("port 'rejected'", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("What it asks is a template", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("details for the approvers", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("'ada' is not a document's principal", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("'soon' is not a duration", StringComparison.Ordinal));

        var long_ = Flow([Node("ok", "approval", $$"""{"title":"{{new string('x', 300)}}","assignees":["user:ada"]}""")], [("begin", "ok", null)]);
        Reasons(long_).Should().Contain(r => r.Reason.Contains("longer than the 256", StringComparison.Ordinal));
    }

    [Fact]
    public void A_delay_and_a_wait_take_fixed_durations_and_a_topic()
    {
        Reasons(Flow([Node("d", "delay", """{"until":"{{begin.when}}"}""")], [("begin", "d", null)])).Should().Contain(r => r.Reason.Contains("waits until a time", StringComparison.Ordinal));
        Reasons(Flow([Node("d", "delay", "{}")], [("begin", "d", null)])).Should().Contain(r => r.Reason.Contains("names no duration", StringComparison.Ordinal));

        var wait = Flow([Node("w", "wait-event", """{"topic":"orders paid","match":{"left":"a","operator":"equals","right":"a"},"timeout":"later"}"""), Http("b", "https://b.example")],
            [("begin", "w", null), ("w", "b", "timeout")]);
        Reasons(wait).Where(r => r.Node == "w").Select(r => r.Reason).Should().Contain(r => r.Contains("topic 'orders paid'", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("by a rule", StringComparison.Ordinal)).And.Contain(r => r.Contains("'later' is not a duration", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("port 'timeout'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("00:15:00", "PT15M")]
    [InlineData("08:00:00", "PT8H")]
    [InlineData("1.00:00:00", "P1D")]
    [InlineData("2.03:04:05", "P2DT3H4M5S")]
    [InlineData("00:00:00", "PT0S")]
    [InlineData("00:00:30", "PT30S")]
    [InlineData("01:00:30", "PT1H30S")]
    [InlineData("nonsense", null)]
    [InlineData(null, null)]
    public void Durations_are_written_in_ISO_8601(string? studio, string? iso) => WorkflowDocumentExporter.Duration(studio).Should().Be(iso);

    [Fact]
    public void A_draft_is_versioned_by_its_hash() =>
        WorkflowDocumentExporter.DraftVersion("0123456789abcdef0123").Should().Be("0.0.0-draft.0123456789abcdef");

    // ---- helpers -------------------------------------------------------------------------------------------------------------------------

    private static CanvasNode Node(string id, string type, string config) => new(id, type) { Config = JsonElement.Parse(config) };

    private static CanvasNode Http(string id, string url) => Node(id, "http-request", $$"""{"url":"{{url}}"}""");

    private static CanvasDocument Flow(IReadOnlyList<CanvasNode> nodes, IReadOnlyList<(string From, string To, string? Port)> edges, string beginConfig = """{"mode":"task"}""",
        IReadOnlyList<CanvasEnvironmentVariable>? environment = null) => new()
        {
            Kind = CanvasKind.Flow,
            Variables = new CanvasVariables { Environment = environment ?? [] },
            Nodes = [Node("begin", "begin", beginConfig), .. nodes],
            Edges = [.. edges.Select(e => new CanvasEdge(e.From, e.To) { Port = e.Port })],
        };

    private static JsonObject Export(CanvasDocument flow)
    {
        var export = WorkflowDocumentExporter.Export(flow, "flow", "1.0.0");
        export.Blockers.Should().BeEmpty();
        var parsed = Validate(export.Text!);
        parsed.IsValid.Should().BeTrue(parsed.Validation.Describe());
        return export.Document!;
    }

    private static List<(string? Node, string Reason)> Reasons(CanvasDocument flow)
    {
        var export = WorkflowDocumentExporter.Export(flow, "flow", "1.0.0");
        export.IsExportable.Should().BeFalse();
        return [.. export.Blockers.Select(b => (b.Node, b.Reason))];
    }

    private static string SourceFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tests", "fixtures", "workflow-export")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "tests", "fixtures", "workflow-export");
    }
}
