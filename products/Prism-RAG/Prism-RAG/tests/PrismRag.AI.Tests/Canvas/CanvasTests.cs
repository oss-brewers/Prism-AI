using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using ValidationIssue = PrismRag.AI.Canvas.ValidationIssue;

namespace PrismRag.AI.Tests.Canvas;

[Trait("Category", "Unit")]
public sealed class CanvasSerializerTests
{
    private const string Full = """
        {
          "schemaVersion": "1.0",
          "kind": "agent",
          "variables": {
            "conversation": [ { "key": "tier", "type": "string", "default": "standard" } ],
            "environment": [ { "key": "ORDER_API_KEY", "secret": true } ]
          },
          "nodes": [
            { "id": "begin", "type": "begin", "config": { "mode": "conversational", "greeting": "Hi!" } },
            { "id": "loop", "type": "loop", "name": "Repeat", "config": { "max": 3 },
              "body": { "nodes": [ { "id": "inner", "type": "message" } ], "edges": [] } },
            { "id": "reply", "type": "message", "config": { "content": "{{answer.content}}", "ratio": 1.0 } }
          ],
          "edges": [ { "from": "begin", "to": "loop" }, { "from": "loop", "port": "done", "to": "reply" } ],
          "layout": { "begin": { "x": 0, "y": 0 } }
        }
        """;

    [Fact]
    public void A_document__survives_the_round_trip()
    {
        var document = CanvasSerializer.Deserialize(Full);

        var again = CanvasSerializer.Deserialize(CanvasSerializer.Serialize(document));

        CanvasSerializer.Serialize(again).Should().Be(CanvasSerializer.Serialize(document));
        again.Kind.Should().Be(CanvasKind.Agent);
        again.Variables.Conversation.Single().Default!.Value.GetString().Should().Be("standard");
        again.Variables.Environment.Single().Secret.Should().BeTrue();
        again.Nodes[1].Body!.Nodes.Single().Id.Should().Be("inner");
        again.Nodes[1].Name.Should().Be("Repeat");
        again.Edges[1].Port.Should().Be("done");
        again.Edges[0].SourcePort.Should().Be(CanvasEdge.DefaultPort);
        CanvasSerializer.Serialize(document).Should().Contain("\"ratio\":1.0", "a number is written as it was read");
    }

    [Theory]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent","nodes":[],"extra":1}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"a","type":"begin","colour":"red"}]}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent","nodes":[],"edges":[{"from":"a","to":"b","weight":2}]}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"robot","nodes":[]}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent"}""")]
    public void A_property_the_schema_does_not_know__or_a_missing_one__is_refused(string json)
    {
        var act = () => CanvasSerializer.Deserialize(json);

        act.Should().Throw<CanvasFormatException>();
    }

    [Theory]
    [InlineData("not json", "*not valid JSON*")]
    [InlineData("[1]", "*JSON object*")]
    [InlineData("""{"kind":"agent","nodes":[]}""", "*no schema version*")]
    [InlineData("""{"schemaVersion":"one","kind":"agent","nodes":[]}""", "*major.minor*")]
    [InlineData("""{"schemaVersion":"2.0","kind":"agent","nodes":[]}""", "*cannot read*1.0*")]
    public void A_document_that_is_not_a_canvas_of_a_known_version__is_refused(string json, string message)
    {
        var act = () => CanvasSerializer.Deserialize(json);

        act.Should().Throw<CanvasFormatException>().WithMessage(message);
    }

    [Fact]
    public void The_canonical_form__is_stable_under_property_reordering()
    {
        var first = CanvasSerializer.Deserialize("""{"schemaVersion":"1.0","kind":"pipeline","nodes":[{"id":"a","type":"begin","config":{"x":1,"y":{"b":2,"a":1}}}]}""");
        var second = CanvasSerializer.Deserialize("""{"nodes":[{"config":{"y":{"a":1,"b":2},"x":1},"type":"begin","id":"a"}],"kind":"pipeline","schemaVersion":"1.0"}""");

        CanvasSerializer.Serialize(second).Should().Be(CanvasSerializer.Serialize(first));
        CanvasSerializer.DefinitionHash(second).Should().Be(CanvasSerializer.DefinitionHash(first));
    }

    [Fact]
    public void The_hash__ignores_the_layout__and_changes_with_any_configuration()
    {
        var document = CanvasSerializer.Deserialize(Full);
        var moved = document with { Layout = JsonDocument.Parse("""{"begin":{"x":99,"y":1}}""").RootElement };
        var unlaid = document with { Layout = null };
        var changed = document with { Nodes = [document.Nodes[0] with { Config = JsonDocument.Parse("""{"mode":"conversational","greeting":"Hello!"}""").RootElement }, .. document.Nodes.Skip(1)] };

        var hash = CanvasSerializer.DefinitionHash(document);

        CanvasSerializer.DefinitionHash(moved).Should().Be(hash);
        CanvasSerializer.DefinitionHash(unlaid).Should().Be(hash);
        CanvasSerializer.DefinitionHash(changed).Should().NotBe(hash);
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
        CanvasUpgrader.SupportedVersions.Should().Equal(CanvasDocument.CurrentSchemaVersion);
    }
}

[Trait("Category", "Unit")]
public sealed class CanvasValidatorTests
{
    private readonly StubLog _log = new();

    private IReadOnlyList<ValidationIssue> Validate(CanvasDocument document, params IWorkflowNodeFactory[] more) => new CanvasValidator(Stubs.Catalog(_log, more: more)).Validate(document);

    private static IEnumerable<string> Codes(IReadOnlyList<ValidationIssue> issues) => issues.Select(issue => issue.Code);

    [Fact]
    public void A_valid_pipeline__has_no_issues()
    {
        Validate(Stubs.Pipeline(Stubs.LinearNodes, Stubs.LinearEdges)).Should().BeEmpty();
        Validate(BuiltInPipelines.Get("enriched")).Should().BeEmpty();
    }

    [Fact]
    public void No_Begin__or_two__is_an_error()
    {
        Codes(Validate(Stubs.Agent("""{"id":"m","type":"message"}""", ""))).Should().Contain(CanvasIssueCodes.BeginMissing);
        var two = Validate(Stubs.Agent("""{"id":"a","type":"begin"},{"id":"b","type":"begin"}""", """{"from":"a","to":"b"}"""));
        two.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.BeginMultiple).Which.NodeId.Should().Be("b");
    }

    [Fact]
    public void An_unreachable_node__a_duplicate_id__and_an_unknown_type__are_errors()
    {
        var issues = Validate(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"lonely","type":"message"},{"id":"lonely","type":"message"},{"id":"x","type":"mystery"}""", """{"from":"begin","to":"x"}"""));

        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.NodeUnreachable && issue.NodeId == "lonely");
        Codes(issues).Should().Contain(CanvasIssueCodes.NodeIdDuplicate);
        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.NodeTypeUnknown && issue.Message.Contains("mystery", StringComparison.Ordinal));
        issues.Should().OnlyContain(issue => issue.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void A_dangling_edge__and_a_port_the_node_lacks__are_errors()
    {
        var issues = Validate(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"s","type":"switch"},{"id":"m","type":"message"}""",
            """{"from":"begin","to":"s"},{"from":"s","port":"yes","to":"m"},{"from":"s","port":"maybe","to":"m"},{"from":"m","to":"nowhere"}"""));

        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.EdgePortUnknown && issue.Message.Contains("maybe", StringComparison.Ordinal));
        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.EdgeNodeMissing && issue.Message.Contains("nowhere", StringComparison.Ordinal));
        Codes(issues).Should().NotContain(CanvasIssueCodes.EdgePortUnknown + "yes");
    }

    [Fact]
    public void A_configuration_against_its_schema__and_a_factorys_own_check__are_errors()
    {
        var strict = new StubNodeFactory("strict", NodeCategory.Agent, _log, schema: """{"type":"object","required":["topN"],"properties":{"topN":{"type":"integer","minimum":1}},"additionalProperties":false}""");
        var picky = new StubNodeFactory("picky", NodeCategory.Agent, _log, validate: _ => ValidationOutcome.Invalid(new Abstractions.Common.ValidationIssue("model", "No such model.")));

        var issues = Validate(
            Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"a","type":"strict","config":{"topN":0,"other":1}},{"id":"b","type":"picky"}""", """{"from":"begin","to":"a"},{"from":"a","to":"b"}"""),
            strict,
            picky);

        issues.Where(issue => issue.Code == CanvasIssueCodes.ConfigInvalid).Select(issue => issue.Message).Should().Contain(message => message.Contains("/topN", StringComparison.Ordinal)).And.Contain(message => message.Contains("/other", StringComparison.Ordinal));
        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.NodeInvalid && issue.NodeId == "b" && issue.Message == "model: No such model.");
    }

    [Fact]
    public void A_node_of_another_kind__is_an_error()
    {
        Validate(Stubs.Pipeline(Stubs.LinearNodes + """,{"id":"m","type":"message"}""", Stubs.LinearEdges + """,{"from":"chunk","to":"m"}"""))
            .Should().Contain(issue => issue.Code == CanvasIssueCodes.NodeKindMismatch && issue.NodeId == "m");
    }

    [Fact]
    public void A_cycle_outside_a_loop__is_an_error__but_one_inside_a_loop_body_is_allowed()
    {
        var catalog = Stubs.Catalog(
            _log,
            [new StubContainerCompiler("loop"), new StubContainerCompiler("group")],
            more: [new StubNodeFactory("loop", NodeCategory.Agent, _log, bodyScope: VariableScopes.Loop), new StubNodeFactory("group", NodeCategory.Agent, _log)]);
        const string Body = """{"nodes":[{"id":"e","type":"message"},{"id":"x","type":"message"},{"id":"y","type":"message"}],"edges":[{"from":"e","to":"x"},{"from":"x","to":"y"},{"from":"y","to":"x"},{"from":"y","to":"gone"}]}""";
        var cycle = new CanvasValidator(catalog).Validate(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"a","type":"message"},{"id":"b","type":"message"}""", """{"from":"begin","to":"a"},{"from":"a","to":"b"},{"from":"b","to":"a"}"""));
        var loop = new CanvasValidator(catalog).Validate(Stubs.Agent($$"""{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{{Body}}}""", """{"from":"begin","to":"l"}"""));
        var group = new CanvasValidator(catalog).Validate(Stubs.Agent($$"""{"id":"begin","type":"begin"},{"id":"g","type":"group","body":{{Body}}}""", """{"from":"begin","to":"g"}"""));

        cycle.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.Cycle).Which.Message.Should().Contain("a → b → a");
        Codes(loop).Should().NotContain(CanvasIssueCodes.Cycle);
        loop.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.EdgeNodeMissing).Which.Message.Should().Contain("in its body");
        group.Should().ContainSingle(issue => issue.Code == CanvasIssueCodes.Cycle).Which.Message.Should().Contain("body of 'g'");
    }

    [Fact]
    public void Two_Parsers__no_Indexer__or_two_Transformers__break_the_pipeline_cardinality()
    {
        var twoParsers = Validate(Stubs.Pipeline(Stubs.LinearNodes + """,{"id":"p2","type":"parser"}""", Stubs.LinearEdges + """,{"from":"begin","to":"p2"}"""));
        var noIndexer = Validate(Stubs.Pipeline("""{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"chunk","type":"chunker.token"}""", """{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"}"""));
        var twoTransformers = Validate(Stubs.Pipeline(
            """{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"chunk","type":"chunker.token"},{"id":"t1","type":"transformer"},{"id":"t2","type":"transformer"},{"id":"index","type":"indexer"}""",
            """{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"},{"from":"chunk","to":"t1"},{"from":"t1","to":"t2"},{"from":"t2","to":"index"}"""));

        twoParsers.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality && issue.Message.Contains("Parser", StringComparison.Ordinal));
        noIndexer.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality && issue.Message.Contains("exactly 1 Indexer; this one has 0", StringComparison.Ordinal));
        twoTransformers.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality && issue.Message.Contains("at most 1 Transformer", StringComparison.Ordinal));
    }

    [Fact]
    public void A_chunker_before_the_Parser__or_an_Indexer_that_is_not_last__breaks_the_order()
    {
        var chunkFirst = Validate(Stubs.Pipeline(
            """{"id":"begin","type":"begin"},{"id":"chunk","type":"chunker.token"},{"id":"parse","type":"parser"},{"id":"index","type":"indexer"}""",
            """{"from":"begin","to":"chunk"},{"from":"chunk","to":"parse"},{"from":"parse","to":"index"}"""));
        var indexMiddle = Validate(Stubs.Pipeline(
            """{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"index","type":"indexer"},{"id":"chunk","type":"chunker.token"}""",
            """{"from":"begin","to":"parse"},{"from":"parse","to":"index"},{"from":"index","to":"chunk"}"""));

        chunkFirst.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineOrder && issue.NodeId == "chunk");
        indexMiddle.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineOrder && issue.NodeId == "index");
    }

    [Fact]
    public void The_catalogue__refuses_two_factories_of_one_type__and_lists_by_kind()
    {
        var act = () => new NodeCatalog([new StubNodeFactory("x", NodeCategory.Agent, _log), new StubNodeFactory("x", NodeCategory.Agent, _log)]);
        var catalog = Stubs.Catalog(_log);

        act.Should().Throw<ArgumentException>().WithMessage("*'x'*");
        catalog.For(CanvasKind.Pipeline).Select(factory => factory.Descriptor.TypeId).Should().Contain(PipelineNodeTypes.Begin).And.Contain(PipelineNodeTypes.Parser).And.NotContain("message");
        catalog.For(CanvasKind.Agent).Select(factory => factory.Descriptor.TypeId).Should().Contain("message").And.NotContain(PipelineNodeTypes.Parser);
        catalog.Factories.Should().HaveCount(9);
    }
}

[Trait("Category", "Unit")]
public sealed class CanvasCompilerTests
{
    private readonly StubLog _log = new();

    private CompiledWorkflow Compile(CanvasDocument document, NodeCatalog? catalog = null) =>
        new CanvasCompiler(catalog ?? Stubs.Catalog(_log)).Compile(document, WorkspaceId.New(), EmptyServices.Instance);

    [Fact]
    public void A_linear_pipeline__compiles_to_an_executor_per_node_with_deterministic_ids()
    {
        var document = Stubs.Pipeline(Stubs.LinearNodes, Stubs.LinearEdges);

        var compiled = Compile(document);

        compiled.NodeMap.Should().Equal(new Dictionary<string, string> { ["begin"] = "begin:begin", ["parse"] = "parser:parse", ["chunk"] = "chunker.token:chunk", ["index"] = "indexer:index" });
        compiled.DefinitionHash.Should().Be(CanvasSerializer.DefinitionHash(document));
        compiled.Workflow.ToMermaidString().Should().Contain("parser:parse").And.Contain("indexer:index");
    }

    [Fact]
    public void The_same_document__compiles_to_structurally_identical_workflows()
    {
        var document = BuiltInPipelines.Get("enriched");

        Compile(document).Workflow.ToMermaidString().Should().Be(Compile(document).Workflow.ToMermaidString());
    }

    [Fact]
    public void An_unknown_node_type__fails_naming_the_type__and_a_body_on_a_type_without_a_container_compiler_is_refused()
    {
        var unknown = () => Compile(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"x","type":"mystery"}""", """{"from":"begin","to":"x"}"""));
        var container = () => Compile(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"l","type":"message","body":{"nodes":[],"edges":[]}}""", """{"from":"begin","to":"l"}"""));

        unknown.Should().Throw<CanvasValidationException>().WithMessage("*mystery*").Which.Issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.NodeTypeUnknown);
        container.Should().Throw<CanvasValidationException>().Which.Issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.ContainerUnsupported && issue.NodeId == "l");
    }

    [Fact]
    public void A_factory_that_names_its_executor_otherwise__is_refused()
    {
        var catalog = Stubs.Catalog(_log, more: [new StubNodeFactory("odd", NodeCategory.Agent, _log, idOverride: "something-else")]);

        var act = () => Compile(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"o","type":"odd"}""", """{"from":"begin","to":"o"}"""), catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*odd:o*");
    }

    [Fact]
    public async Task The_compiled_workflow__runs_in_lockstep_and_emits_node_events_in_order()
    {
        var events = await Stubs.RunAsync(Compile(Stubs.Pipeline(Stubs.LinearNodes, Stubs.LinearEdges)));

        _log.Calls.Should().Equal("begin", "parse", "chunk", "index");
        events.OfType<NodeStartedEvent>().Select(started => (started.NodeId, started.Step)).Should().Equal(("begin", 1), ("parse", 2), ("chunk", 3), ("index", 4));
        events.OfType<NodeCompletedEvent>().Select(completed => completed.NodeId).Should().Equal("begin", "parse", "chunk", "index");
    }

    [Fact]
    public async Task A_node_with_several_ports__activates_only_the_edges_of_the_port_it_chose()
    {
        var document = Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"s","type":"switch","config":{"port":"no"}},{"id":"yes","type":"message"},{"id":"no","type":"message"},{"id":"both","type":"message"}""",
            """{"from":"begin","to":"s"},{"from":"s","port":"yes","to":"yes"},{"from":"s","port":"no","to":"no"},{"from":"no","to":"both"},{"from":"yes","to":"both"}""");

        await Stubs.RunAsync(Compile(document));

        _log.Calls.Should().Equal("begin", "s", "no", "both");
    }
}

[Trait("Category", "Unit")]
public sealed class CompiledWorkflowCacheTests
{
    private static CompiledWorkflow Compiled(string hash) =>
        new(new WorkflowBuilder(((Func<string, string>)(text => text)).BindAsExecutor("x")).Build(), hash, new Dictionary<string, string>());

    [Fact]
    public void A_hash_it_holds__is_not_compiled_again()
    {
        var cache = new CompiledWorkflowCache();
        var compilations = 0;

        var first = cache.GetOrAdd("h", () => { compilations++; return Compiled("h"); });
        var second = cache.GetOrAdd("h", () => { compilations++; return Compiled("h"); });

        second.Should().BeSameAs(first);
        compilations.Should().Be(1);
    }

    [Fact]
    public void At_capacity__the_least_recently_used_is_dropped()
    {
        var cache = new CompiledWorkflowCache(capacity: 2);
        cache.GetOrAdd("a", () => Compiled("a"));
        cache.GetOrAdd("b", () => Compiled("b"));
        cache.GetOrAdd("a", () => Compiled("a"));

        cache.GetOrAdd("c", () => Compiled("c"));
        var recompiled = false;
        cache.GetOrAdd("b", () => { recompiled = true; return Compiled("b"); });

        recompiled.Should().BeTrue("b was the least recently used");
        cache.Count.Should().Be(2);
        var act = () => new CompiledWorkflowCache(0);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}

[Trait("Category", "Unit")]
public sealed class NodeExecutorTests
{
    private readonly StubLog _log = new();

    [Fact]
    public async Task A_node__emits_started_and_completed_events_with_its_duration()
    {
        var time = new FakeTimeProvider();
        var catalog = Stubs.Catalog(_log, time);
        var compiled = new CanvasCompiler(catalog).Compile(
            Stubs.Agent("""{"id":"begin","type":"begin","config":{"advance":250}},{"id":"m","type":"message"}""", """{"from":"begin","to":"m"}"""), WorkspaceId.New(), EmptyServices.Instance);

        var events = await Stubs.RunAsync(compiled);

        events.OfType<NodeCompletedEvent>().First().Duration.Should().Be(TimeSpan.FromMilliseconds(250));
        events.OfType<NodeCompletedEvent>().First().Port.Should().Be(CanvasEdge.DefaultPort);
        events.OfType<NodeStartedEvent>().Should().HaveCount(2);
    }

    [Fact]
    public async Task Past_the_step_limit__the_run_fails_with_run_step_limit()
    {
        var catalog = Stubs.Catalog(_log, limits: new RunLimits(MaximumSteps: 2));
        var compiled = new CanvasCompiler(catalog).Compile(Stubs.Pipeline(Stubs.LinearNodes, Stubs.LinearEdges), WorkspaceId.New(), EmptyServices.Instance);

        var events = await Stubs.RunAsync(compiled);

        events.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Code.Should().Be(RunLimits.StepLimitCode);
        _log.Calls.Should().Equal("begin", "parse");
        events.Should().Contain(workflowEvent => workflowEvent is ExecutorFailedEvent || workflowEvent is WorkflowErrorEvent);
    }

    [Fact]
    public async Task An_exception_in_the_work__emits_a_failed_event()
    {
        var compiled = new CanvasCompiler(Stubs.Catalog(_log)).Compile(
            Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"fail":true}},{"id":"after","type":"message"}""", """{"from":"begin","to":"m"},{"from":"m","to":"after"}"""), WorkspaceId.New(), EmptyServices.Instance);

        var events = await Stubs.RunAsync(compiled);

        var failed = events.OfType<NodeFailedEvent>().Should().ContainSingle().Subject;
        failed.NodeId.Should().Be("m");
        failed.Code.Should().Be(RunLimits.NodeFailedCode);
        failed.Message.Should().Contain("told to fail");
        _log.Calls.Should().NotContain("after");
    }

    [Fact]
    public void Run_limits__and_their_exception__carry_their_code()
    {
        new RunLimitExceededException().Code.Should().Be(RunLimits.StepLimitCode);
        new RunLimitExceededException("x").Message.Should().Be("x");
        new RunLimitExceededException("x", new InvalidOperationException()).InnerException.Should().BeOfType<InvalidOperationException>();
        new RunLimits().MaximumSteps.Should().Be(RunLimits.DefaultMaximumSteps);
        new CanvasValidationException().Issues.Should().BeEmpty();
        new CanvasValidationException("x").Issues.Should().BeEmpty();
        new CanvasValidationException("x", new InvalidOperationException()).Issues.Should().BeEmpty();
        new CanvasFormatException().Should().NotBeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class CanvasGoldenTests
{
    public static TheoryData<string> Pipelines => [.. BuiltInPipelines.Names];

    [Theory]
    [MemberData(nameof(Pipelines))]
    public void Each_built_in_pipeline__compiles__and_its_graph_matches_the_golden_file(string name)
    {
        var compiled = new CanvasCompiler(Stubs.Catalog(new StubLog())).Compile(BuiltInPipelines.Get(name), WorkspaceId.New(), EmptyServices.Instance);
        var mermaid = compiled.Workflow.ToMermaidString().ReplaceLineEndings("\n");
        var golden = Path.Combine(AppContext.BaseDirectory, "Canvas", "Golden", $"{name}.mmd");

        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_GOLDEN") == "1")
        {
            var source = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Canvas", "Golden", $"{name}.mmd");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, mermaid);
        }

        File.Exists(golden).Should().BeTrue($"the golden file of '{name}' exists; set PRISMRAG_UPDATE_GOLDEN=1 to write it");
        mermaid.Should().Be(File.ReadAllText(golden).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void An_unknown_pipeline__is_refused()
    {
        var act = () => BuiltInPipelines.Get("nope");

        act.Should().Throw<ArgumentException>().WithMessage("*general*");
    }
}

[Trait("Category", "Unit")]
public sealed class JsonSchemaCheckerTests
{
    private static IReadOnlyList<string> Check(string schema, string value) => JsonSchemaChecker.Check(JsonDocument.Parse(schema).RootElement, JsonDocument.Parse(value).RootElement);

    [Theory]
    [InlineData("""{"type":"string","minLength":2,"maxLength":3}""", "\"a\"", "at least 2")]
    [InlineData("""{"type":"string","maxLength":3}""", "\"abcd\"", "at most 3")]
    [InlineData("""{"type":"number","minimum":1}""", "0", "at least 1")]
    [InlineData("""{"type":"number","maximum":1}""", "2", "at most 1")]
    [InlineData("""{"exclusiveMinimum":1}""", "1", "more than 1")]
    [InlineData("""{"exclusiveMaximum":1}""", "1", "less than 1")]
    [InlineData("""{"type":"integer"}""", "1.5", "integer")]
    [InlineData("""{"type":["string","null"]}""", "1", "string or null")]
    [InlineData("""{"enum":["a","b"]}""", "\"c\"", "one of")]
    [InlineData("""{"const":true}""", "false", "must be true")]
    [InlineData("""{"type":"array","minItems":1}""", "[]", "at least 1 items")]
    [InlineData("""{"type":"array","maxItems":1,"items":{"type":"boolean"}}""", "[true,false]", "at most 1 items")]
    [InlineData("""{"type":"array","items":{"type":"boolean"}}""", "[true,2]", "'/1'")]
    [InlineData("""{"type":"object","properties":{"a~b/c":{"type":"string"}}}""", """{"a~b/c":1}""", "/a~0b~1c")]
    [InlineData("""{"type":"object","additionalProperties":{"type":"number"}}""", """{"x":"y"}""", "'/x' must be number")]
    [InlineData("""false""", "1", "not allowed")]
    public void Each_keyword__reports_a_value_that_breaks_it(string schema, string value, string fault) =>
        Check(schema, value).Should().ContainSingle().Which.Should().Contain(fault);

    [Theory]
    [InlineData("""{"type":"object","required":["a"],"properties":{"a":{"type":"null"}}}""", """{"a":null}""")]
    [InlineData("""{"type":"boolean"}""", "true")]
    [InlineData("""{"type":"mystery","unknownKeyword":1}""", "1")]
    [InlineData("""true""", "{}")]
    [InlineData("""{"type":"object","additionalProperties":true}""", """{"x":1}""")]
    public void A_value_that_meets_the_schema__has_no_faults(string schema, string value) => Check(schema, value).Should().BeEmpty();
}

/// <summary>A service provider with nothing in it, as stub factories need nothing.</summary>
internal sealed class EmptyServices : IServiceProvider
{
    public static EmptyServices Instance { get; } = new();

    public object? GetService(Type serviceType) => null;
}
