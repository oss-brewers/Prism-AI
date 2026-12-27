using System.Reflection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using ValidationIssue = PrismRag.AI.Canvas.ValidationIssue;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>A catalogue for the agent-kind rules: a retrieval node with typed outputs, a node with typed fields, and containers.</summary>
internal static class AgentCatalog
{
    public static NodeCatalog Create(StubLog log) => Stubs.Catalog(
        log,
        [new StubContainerCompiler("loop"), new StubContainerCompiler("iteration"), new StubContainerCompiler("group")],
        more:
        [
            new StubNodeFactory("retrieval", NodeCategory.Agent, log, values: [new NodeValue("formalized_content", NodeValueTypes.String), new NodeValue("results", NodeValueTypes.Array), new NodeValue("count", NodeValueTypes.Number)]),
            new StubNodeFactory("typed", NodeCategory.Agent, log, schema: """{"type":"object","properties":{"text":{"type":"string"},"topN":{"type":"integer"},"flag":{"type":"boolean"},"items":{"type":"array"},"meta":{"type":"object"},"list":{"type":"array","items":{"type":"integer"}},"loose":{}}}"""),
            new StubNodeFactory("loop", NodeCategory.Agent, log, bodyScope: VariableScopes.Loop, bodyValues: [new NodeValue("index", NodeValueTypes.Number)]),
            new StubNodeFactory("iteration", NodeCategory.Agent, log, bodyScope: VariableScopes.Item, bodyValues: [new NodeValue("item", NodeValueTypes.Object)]),
            new StubNodeFactory("group", NodeCategory.Agent, log),
        ]);
}

[Trait("Category", "Unit")]
public sealed class ReferenceValidatorTests
{
    private const string Variables = """{"conversation":[{"key":"tier","type":"string"},{"key":"limit","type":"number"}],"environment":[{"key":"API_KEY","secret":true}]}""";

    private readonly StubLog _log = new();

    private IReadOnlyList<ValidationIssue> Validate(string nodes, string edges, string variables = Variables) =>
        new CanvasValidator(AgentCatalog.Create(_log)).Validate(Stubs.Agent(variables, nodes, edges));

    private IReadOnlyList<ValidationIssue> Read(string config, string extraNodes = "", string extraEdges = "") => Validate(
        $$"""{"id":"begin","type":"begin"},{"id":"kb","type":"retrieval"},{"id":"use","type":"typed","config":{{config}}}{{extraNodes}}""",
        $$"""{"from":"begin","to":"kb"},{"from":"kb","to":"use"}{{extraEdges}}""");

    [Fact]
    public void Valid_references__have_no_issues()
    {
        Read("""{"text":"Q: {{sys.query}} {{kb.formalized_content}} {{conv.tier}} {% for r in kb.results %}{{ r.title }}{% endfor %}","topN":"{{kb.count}}","items":"{{kb.results}}","flag":true,"meta":{"auth":"Bearer {{env.API_KEY}}"},"loose":"{{kb.results[0].title}}"}""")
            .Should().BeEmpty();
    }

    [Fact]
    public void A_reference_to_a_missing_node__is_reported_with_the_node_that_reads_it()
    {
        var issue = Read("""{"text":"{{ghost.content}}"}""").Should().ContainSingle().Which;

        issue.Should().Match<ValidationIssue>(found => found.NodeId == "use" && found.Code == CanvasIssueCodes.ReferenceUnknown && found.Severity == IssueSeverity.Error);
        issue.Message.Should().Contain("config.text").And.Contain("'ghost'");
    }

    [Fact]
    public void A_reference_to_a_missing_output__is_reported_with_the_outputs_there_are()
    {
        var issue = Read("""{"text":"{{kb.answer}}"}""").Should().ContainSingle().Which;

        issue.Code.Should().Be(CanvasIssueCodes.ReferenceOutputMissing);
        issue.Message.Should().Contain("'formalized_content', 'results', 'count'");
    }

    [Fact]
    public void A_reference_downstream__or_to_itself__is_rejected()
    {
        var downstream = Validate(
            """{"id":"begin","type":"begin"},{"id":"use","type":"typed","config":{"text":"{{kb.formalized_content}}"}},{"id":"kb","type":"retrieval"}""",
            """{"from":"begin","to":"use"},{"from":"use","to":"kb"}""");
        var self = Validate("""{"id":"begin","type":"begin"},{"id":"kb","type":"retrieval","config":{"q":"{{kb.count}}"}}""", """{"from":"begin","to":"kb"}""");
        var sibling = Validate(
            """{"id":"begin","type":"begin"},{"id":"kb","type":"retrieval"},{"id":"use","type":"typed","config":{"text":"{{kb.formalized_content}}"}}""",
            """{"from":"begin","to":"kb"},{"from":"begin","to":"use"}""");

        downstream.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceNotUpstream).Which.NodeId.Should().Be("use");
        self.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceNotUpstream);
        sibling.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceNotUpstream, "a node on a parallel branch may not have run");
    }

    [Theory]
    [InlineData("""{"topN":"{{kb.formalized_content}}"}""", "string", "integer")]
    [InlineData("""{"flag":"{{kb.count}}"}""", "number", "boolean")]
    [InlineData("""{"items":"{{conv.tier}}"}""", "string", "array")]
    [InlineData("""{"meta":"{{kb.results}}"}""", "array", "object")]
    [InlineData("""{"text":"{{kb.results}}"}""", "array", "string")]
    [InlineData("""{"list":["{{kb.formalized_content}}"]}""", "string", "integer")]
    [InlineData("""{"topN":"{{env.API_KEY}}"}""", "string", "integer")]
    public void A_whole_reference_of_a_type_the_field_does_not_accept__is_a_mismatch(string config, string valueType, string fieldType)
    {
        var issue = Read(config).Should().ContainSingle().Which;

        issue.Code.Should().Be(CanvasIssueCodes.ReferenceTypeMismatch);
        issue.Message.Should().Contain($"type {valueType}").And.Contain($"type {fieldType}");
    }

    [Theory]
    [InlineData("""{"text":"{{kb.count}}"}""")]
    [InlineData("""{"text":"{{conv.limit}}"}""")]
    [InlineData("""{"topN":"{{conv.limit}}"}""")]
    [InlineData("""{"topN":"{{sys.conversation_turns}}"}""")]
    [InlineData("""{"items":"{{sys.files}}"}""")]
    [InlineData("""{"loose":"{{kb.results}}"}""")]
    [InlineData("""{"topN":"{{kb.results[0].score}}"}""")]
    [InlineData("""{"topN":"n = {{kb.formalized_content}}"}""")]
    public void A_fitting_type__any_type__or_text_with_a_reference__is_accepted(string config)
    {
        Read(config).Where(issue => issue.Code == CanvasIssueCodes.ReferenceTypeMismatch).Should().BeEmpty();
    }

    [Theory]
    [InlineData("{{sys.mood}}", "is not a system variable")]
    [InlineData("{{conv.missing}}", "conversation variable")]
    [InlineData("{{env.OTHER}}", "environment variable")]
    [InlineData("{{env.API_KEY.deeper}}", "environment variable")]
    [InlineData("{{sys}}", "is not a system variable")]
    public void An_unknown_variable_of_a_scope__is_reported(string reference, string message)
    {
        Read($$"""{"text":"{{reference}}"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceUnknown).Which.Message.Should().Contain(message);
    }

    [Fact]
    public void Loop_variables__are_visible_only_inside_the_loop()
    {
        var inside = Validate(
            """{"id":"begin","type":"begin"},{"id":"kb","type":"retrieval"},{"id":"l","type":"loop","config":{"variables":[{"name":"answer","type":"string"}]},"body":{"nodes":[{"id":"step","type":"typed","config":{"text":"{{loop.answer}} #{{loop.index}} {{kb.formalized_content}}","topN":"{{loop.index}}"}}],"edges":[]}}""",
            """{"from":"begin","to":"kb"},{"from":"kb","to":"l"}""");
        var outside = Read("""{"text":"{{loop.index}}"}""");
        var undeclared = Validate(
            """{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"step","type":"typed","config":{"text":"{{loop.ghost}}"}}],"edges":[]}}""",
            """{"from":"begin","to":"l"}""");
        var nestedInGroup = Validate(
            """{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"g","type":"group","body":{"nodes":[{"id":"deep","type":"typed","config":{"topN":"{{loop.index}}"}}],"edges":[]}}],"edges":[]}}""",
            """{"from":"begin","to":"l"}""");

        inside.Should().BeEmpty();
        outside.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceScope).Which.Message.Should().Contain("a loop");
        undeclared.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceUnknown).Which.Message.Should().Contain("loop 'l'");
        nestedInGroup.Should().BeEmpty("a loop's variables reach the containers inside it");
    }

    [Fact]
    public void The_item__is_visible_only_inside_an_iteration__and_the_body_is_not_visible_outside()
    {
        var inside = Validate(
            """{"id":"begin","type":"begin"},{"id":"it","type":"iteration","body":{"nodes":[{"id":"step","type":"typed","config":{"text":"{{item.name}}","meta":"{{item}}"}}],"edges":[]}},{"id":"after","type":"typed","config":{"text":"{{step.content}}"}}""",
            """{"from":"begin","to":"it"},{"from":"it","to":"after"}""");

        inside.Should().ContainSingle().Which.Should().Match<ValidationIssue>(issue => issue.NodeId == "after" && issue.Code == CanvasIssueCodes.ReferenceNotUpstream);
        Read("""{"text":"{{item.name}}"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceScope).Which.Message.Should().Contain("an iteration");
    }

    [Fact]
    public void A_body_node__reads_the_nodes_upstream_of_its_container()
    {
        Validate(
            """{"id":"begin","type":"begin"},{"id":"kb","type":"retrieval"},{"id":"g","type":"group","body":{"nodes":[{"id":"first","type":"retrieval"},{"id":"second","type":"typed","config":{"text":"{{kb.formalized_content}} {{first.formalized_content}}"}}],"edges":[{"from":"first","to":"second"}]}}""",
            """{"from":"begin","to":"kb"},{"from":"kb","to":"g"}""")
            .Should().BeEmpty();
    }

    [Fact]
    public void A_malformed_reference__or_a_template_that_does_not_parse__is_reported()
    {
        Read("""{"text":"Hi {{sys.query"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ReferenceMalformed).Which.Message.Should().Contain("position 3");
        Read("""{"text":"{% if sys.query %}no end"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.TemplateInvalid);
        Read("""{"text":"{% include 'x' %}"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.TemplateInvalid).Which.Message.Should().Contain("include");
        Read("""{"text":"{{ sys.query | shell }}"}""").Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.TemplateInvalid).Which.Message.Should().Contain("shell");
    }

    [Fact]
    public void A_history_reference__in_a_mode_without_a_conversation__is_reported()
    {
        var task = Validate("""{"id":"begin","type":"begin","config":{"mode":"task"}},{"id":"use","type":"typed","config":{"text":"H: {{sys.history}}","topN":"{{sys.conversation_turns}}"}}""", """{"from":"begin","to":"use"}""", "{}");
        var chat = Validate("""{"id":"begin","type":"begin","config":{"mode":"conversational"}},{"id":"use","type":"typed","config":{"text":"H: {{sys.history}}","items":"{{sys.history}}"}}""", """{"from":"begin","to":"use"}""", "{}");

        task.Where(issue => issue.Code == CanvasIssueCodes.BeginMode).Should().HaveCount(2).And.OnlyContain(issue => issue.NodeId == "use");
        chat.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "string", true)]
    [InlineData("string", NodeValueTypes.Any, true)]
    [InlineData("string", NodeValueTypes.Boolean, true)]
    [InlineData("number", NodeValueTypes.Number, true)]
    [InlineData("integer", NodeValueTypes.String, false)]
    [InlineData("object", NodeValueTypes.Object, true)]
    [InlineData("null", NodeValueTypes.String, false)]
    public void Field_types__accept_the_value_types_that_fit(string? field, string value, bool accepted)
    {
        ReferenceValidator.Accepts(field, value).Should().Be(accepted);
    }
}

[Trait("Category", "Unit")]
public sealed class CanvasValidatorAgentTests
{
    private readonly StubLog _log = new();

    private IReadOnlyList<ValidationIssue> Validate(string nodes, string edges, string variables = "{}") =>
        new CanvasValidator(AgentCatalog.Create(_log)).Validate(Stubs.Agent(variables, nodes, edges));

    [Fact]
    public void A_pipeline_stage_s_placeholders__are_not_canvas_references()
    {
        var pipeline = Stubs.Pipeline(
            """{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"chunk","type":"chunker.token"},{"id":"enrich","type":"transformer","config":{"prompts":{"keywords":"Mine: {{ chunks }}"}}},{"id":"index","type":"indexer"}""",
            """{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"},{"from":"chunk","to":"enrich"},{"from":"enrich","to":"index"}""");

        new CanvasValidator(AgentCatalog.Create(_log)).Validate(pipeline).Should().BeEmpty();
    }

    [Fact]
    public void A_Begin_inside_a_body__is_an_error()
    {
        Validate("""{"id":"begin","type":"begin"},{"id":"g","type":"group","body":{"nodes":[{"id":"b2","type":"begin"}],"edges":[]}}""", """{"from":"begin","to":"g"}""")
            .Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.BeginInBody).Which.NodeId.Should().Be("b2");
    }

    [Fact]
    public void An_unknown_Begin_mode__is_an_error__and_conversation_variables_without_a_conversation_a_warning()
    {
        var unknown = Validate("""{"id":"begin","type":"begin","config":{"mode":"batch"}}""", string.Empty);
        var task = Validate("""{"id":"begin","type":"begin","config":{"mode":"webhook"}}""", string.Empty, """{"conversation":[{"key":"tier"}]}""");

        unknown.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.BeginMode).Which.Should().Match<ValidationIssue>(issue => issue.NodeId == "begin" && issue.Severity == IssueSeverity.Error && issue.Message.Contains("conversational, task, webhook"));
        task.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.BeginMode).Which.Severity.Should().Be(IssueSeverity.Warning);
    }

    [Fact]
    public void A_node_id_used_twice_anywhere__or_the_name_of_a_scope__is_an_error()
    {
        var twice = Validate("""{"id":"begin","type":"begin"},{"id":"x","type":"message"},{"id":"g","type":"group","body":{"nodes":[{"id":"x","type":"message"}],"edges":[]}}""", """{"from":"begin","to":"x"},{"from":"x","to":"g"}""");
        var reserved = Validate("""{"id":"begin","type":"begin"},{"id":"sys","type":"message"},{"id":"nodes","type":"message"}""", """{"from":"begin","to":"sys"},{"from":"sys","to":"nodes"}""");

        twice.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.NodeIdDuplicate).Which.NodeId.Should().Be("x");
        reserved.Where(issue => issue.Code == CanvasIssueCodes.NodeIdReserved).Select(issue => issue.NodeId).Should().Equal("sys", "nodes");
    }

    [Fact]
    public void A_malformed_error_policy__is_an_error()
    {
        Validate("""{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"onError":{"retries":99,"action":"explode"}}}""", """{"from":"begin","to":"m"}""")
            .Where(issue => issue.Code == CanvasIssueCodes.ErrorPolicyInvalid).Should().HaveCount(2).And.OnlyContain(issue => issue.NodeId == "m");
    }

    [Fact]
    public void An_error_edge__needs_a_branching_policy__and_a_branching_policy_wants_an_error_edge()
    {
        var withoutPolicy = Validate("""{"id":"begin","type":"begin"},{"id":"m","type":"message"},{"id":"h","type":"message"}""", """{"from":"begin","to":"m"},{"from":"m","port":"error","to":"h"}""");
        var withPolicy = Validate("""{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"onError":{"action":"branch"}}},{"id":"h","type":"message"}""", """{"from":"begin","to":"m"},{"from":"m","port":"error","to":"h"}""");
        var unconnected = Validate("""{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"onError":{"action":"branch"}}}""", """{"from":"begin","to":"m"}""");

        withoutPolicy.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.EdgePortUnknown).Which.Message.Should().Contain("branch");
        withPolicy.Should().BeEmpty();
        unconnected.Should().ContainSingle().Which.Should().Match<ValidationIssue>(issue => issue.Code == CanvasIssueCodes.ErrorPortUnconnected && issue.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void A_configuration_value_that_is_a_reference__is_left_to_the_reference_checks()
    {
        var catalog = Stubs.Catalog(_log, more: [new StubNodeFactory("strict", NodeCategory.Agent, _log, schema: """{"type":"object","properties":{"topN":{"type":"integer","minimum":1}},"additionalProperties":false}"""), new StubNodeFactory("counter", NodeCategory.Agent, _log, values: [new NodeValue("n", NodeValueTypes.Number)])]);
        var document = Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"c","type":"counter"},{"id":"s","type":"strict","config":{"topN":"{{c.n}}","onError":{"action":"fail"}}}""", """{"from":"begin","to":"c"},{"from":"c","to":"s"}""");
        var text = Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"s","type":"strict","config":{"topN":"top {{sys.query}}"}}""", """{"from":"begin","to":"s"}""");

        new CanvasValidator(catalog).Validate(document).Should().BeEmpty("the reference is a number and the error policy is not part of the schema");
        new CanvasValidator(catalog).Validate(text).Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ConfigInvalid, "text with a reference is text");
    }

    [Fact]
    public void A_container_needs_a_compiler__a_body__and_one_entry_from_which_its_nodes_are_reached()
    {
        var noBody = Validate("""{"id":"begin","type":"begin"},{"id":"l","type":"loop"}""", """{"from":"begin","to":"l"}""");
        var empty = Validate("""{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[],"edges":[]}}""", """{"from":"begin","to":"l"}""");
        var twoEntries = Validate("""{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"a","type":"message"},{"id":"b","type":"message"}],"edges":[]}}""", """{"from":"begin","to":"l"}""");
        var unreachable = Validate("""{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"}],"edges":[{"from":"a","to":"b"},{"from":"c","to":"c2"}]}}""", """{"from":"begin","to":"l"}""");

        noBody.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ContainerBodyMissing).Which.NodeId.Should().Be("l");
        empty.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ContainerEntry).Which.Message.Should().Contain("no entry");
        twoEntries.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.ContainerEntry).Which.Message.Should().Contain("2 entries (a, b)");
        unreachable.Should().Contain(issue => issue.Code == CanvasIssueCodes.ContainerEntry);
        Validate("""{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"}],"edges":[{"from":"a","to":"b"},{"from":"b","to":"c"},{"from":"c","to":"b"}]}}""", """{"from":"begin","to":"l"}""")
            .Should().BeEmpty("a cycle inside a loop body, behind its single entry, is allowed");
    }

    [Fact]
    public void A_body_node_not_reached_from_the_entry__is_unreachable()
    {
        var catalog = AgentCatalog.Create(_log);
        var document = Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"l","type":"group","body":{"nodes":[{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"}],"edges":[{"from":"a","to":"b"},{"from":"c","to":"b"},{"from":"a","to":"c"},{"from":"b","to":"a"}]}}""", """{"from":"begin","to":"l"}""");

        new CanvasValidator(catalog).Validate(document).Should().Contain(issue => issue.Code == CanvasIssueCodes.ContainerEntry || issue.Code == CanvasIssueCodes.Cycle);
    }

    [Theory]
    [InlineData("""{"conversation":[{"key":"a"},{"key":"a"}]}""", "Two conversation variables")]
    [InlineData("""{"environment":[{"key":"K"},{"key":"K"}]}""", "Two environment variables")]
    [InlineData("""{"conversation":[{"key":"a","type":"date"}]}""", "the type 'date'")]
    [InlineData("""{"conversation":[{"key":"a","type":"number","default":"ten"}]}""", "is not a number")]
    public void A_badly_declared_variable__is_an_error(string variables, string message)
    {
        Validate("""{"id":"begin","type":"begin"}""", string.Empty, variables)
            .Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.VariableInvalid).Which.Message.Should().Contain(message);
    }

    [Fact]
    public async Task The_resource_checker__adds_its_issues_when_a_draft_is_validated()
    {
        var checker = new FakeResourceChecker(new ValidationIssue("answer", IssueSeverity.Error, CanvasIssueCodes.ModelMissing, "The model 'gpt-x' is not enabled."));
        var validator = new CanvasValidator(AgentCatalog.Create(_log));
        var document = Stubs.Agent("""{"id":"begin","type":"begin"}""", string.Empty);
        var workspace = WorkspaceId.New();

        var with = await validator.ValidateAsync(document, workspace, checker, TestContext.Current.CancellationToken);
        var without = await validator.ValidateAsync(document, workspace, null, TestContext.Current.CancellationToken);

        with.Should().ContainSingle().Which.Code.Should().Be(CanvasIssueCodes.ModelMissing);
        without.Should().BeEmpty();
        checker.Asked.Should().Be((document, workspace));
    }

    [Fact]
    public void Every_issue_code__is_stable__distinct_and_named_for_the_canvas()
    {
        var codes = typeof(CanvasIssueCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (string)field.GetValue(null)!).ToList();

        codes.Should().OnlyHaveUniqueItems().And.OnlyContain(code => System.Text.RegularExpressions.Regex.IsMatch(code, "^canvas\\.[a-z_]+$"));
        codes.Should().HaveCountGreaterThanOrEqualTo(32);
    }

    private sealed class FakeResourceChecker(params ValidationIssue[] issues) : ICanvasResourceChecker
    {
        public (CanvasDocument, WorkspaceId)? Asked { get; private set; }

        public ValueTask<IReadOnlyList<ValidationIssue>> CheckAsync(CanvasDocument document, WorkspaceId workspace, CancellationToken cancellationToken)
        {
            Asked = (document, workspace);
            return new(issues);
        }
    }
}
