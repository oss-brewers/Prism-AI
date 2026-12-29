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

        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_GOLDEN") == "1")
        {
            var source = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Canvas", "Golden", $"{name}.mmd");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, mermaid);
        }

        File.Exists(golden).Should().BeTrue($"the golden file of '{name}' exists; set PRISM_RAG_UPDATE_GOLDEN=1 to write it");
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
    private static IReadOnlyList<string> Check(string schema, string value) => JsonSchemaChecker.Check(JsonElement.Parse(schema), JsonElement.Parse(value));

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
