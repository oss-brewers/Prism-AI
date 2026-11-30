using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>The edges of the canvas runtime that the scenario tests do not reach.</summary>
[Trait("Category", "Unit")]
public sealed class CanvasEdgeTests
{
    private readonly StubLog _log = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_exception__keeps_its_message__cause_and_code()
    {
        var cause = new InvalidOperationException("cause");

        new CanvasValidationException().Issues.Should().BeEmpty();
        new CanvasValidationException("m").Message.Should().Be("m");
        new CanvasValidationException("m", cause).InnerException.Should().BeSameAs(cause);
        new VariableNotFoundException().Message.Should().Contain("no value");
        new VariableNotFoundException("m").Scope.Should().BeEmpty();
        new VariableNotFoundException("m", cause).Key.Should().BeEmpty();
        new TemplateException().Code.Should().Be(TemplateException.SyntaxCode);
        new TemplateException("m").Code.Should().Be(TemplateException.SyntaxCode);
        new TemplateException("m", cause).InnerException.Should().BeSameAs(cause);
        new NodeFailedException().Code.Should().Be(RunLimits.NodeFailedCode);
        new NodeFailedException("m").Message.Should().Be("m");
        new NodeFailedException("m", cause).Code.Should().Be(RunLimits.NodeFailedCode);
        new RunLimitExceededException().Code.Should().Be(RunLimits.StepLimitCode);
        new RunLimitExceededException("m").Code.Should().Be(RunLimits.StepLimitCode);
        new RunLimitExceededException("m", cause).InnerException.Should().BeSameAs(cause);
    }

    [Fact]
    public async Task An_envelope_the_store_does_not_know__reads_as_no_value__and_a_blob_without_a_store_fails()
    {
        var context = new FakeWorkflowContext();
        await context.QueueStateUpdateAsync("odd", J.Parse("""{"other":1}"""), VariableScopes.Nodes, Cancellation);
        await context.QueueStateUpdateAsync("plain", J.Of("not an envelope"), VariableScopes.Nodes, Cancellation);
        var run = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        await new VariableStore(context, new InMemoryBlobStore(), run).SetOutputsAsync("big", J.Of(new string('x', 70_000)), Cancellation);

        (await new VariableStore(context).GetOutputsAsync("odd", Cancellation)).Should().BeNull();
        (await new VariableStore(context).GetOutputsAsync("plain", Cancellation)).Should().BeNull();
        var act = async () => await new VariableStore(context).GetOutputsAsync("big", Cancellation);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*no blob store*");
    }

    [Theory]
    [InlineData("1e300", "1e299", 1)]
    [InlineData("79228162514264337593543950336", "1", 1)]
    [InlineData("1e400", "1", null)]
    [InlineData("\"1e300\"", "1e300", 0)]
    public void Numbers_beyond_a_decimal__still_compare(string left, string right, int? order)
    {
        if (order is { } expected)
        {
            ConditionEvaluator.Evaluate(J.Parse(left), ConditionOperator.GreaterThan, J.Parse(right)).Should().Be(expected > 0);
            ConditionEvaluator.Evaluate(J.Parse(left), ConditionOperator.Equal, J.Parse(right)).Should().Be(expected == 0);
        }
        else
        {
            ConditionEvaluator.Evaluate(J.Parse(left), ConditionOperator.GreaterThan, J.Parse(right)).Should().BeFalse("a number no double holds cannot be ordered");
        }
    }

    [Fact]
    public async Task A_condition_node_of_an_unknown_kind__is_refused()
    {
        var act = async () => await ConditionEvaluator.EvaluateAsync(new OtherCondition(), (value, _) => new(value), Cancellation);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("{% for i in (1..5) %}{{ i }}{% endfor %}", 0)]
    [InlineData("{% if a.b <= 3 and c != 4 or d <> 5 and e >= 1 %}x{% endif %}", 4)]
    [InlineData("{% assign x = a | append: b, c %}", 3)]
    public void Ranges__comparisons_and_arguments__are_read(string text, int references)
    {
        var parsed = ReferenceParser.Parse(text);

        parsed.Errors.Should().BeEmpty();
        parsed.References.Should().HaveCount(references);
    }

    [Theory]
    [InlineData("{{ a[0]x }}", "cannot appear")]
    [InlineData("{{ a % b }}", "cannot appear")]
    [InlineData("{{ a.b[ }}", "not closed")]
    public void A_stray_character_in_or_after_a_path__is_an_error(string text, string message)
    {
        ReferenceParser.Parse(text).Errors.Should().ContainSingle().Which.Message.Should().Contain(message);
    }

    [Fact]
    public void A_reference_reads_as_it_is_written()
    {
        new IndexSegment(3).ToString().Should().Be("[3]");
        new PropertySegment("name").ToString().Should().Be("name");
        new VariableReference("kb", [new IndexSegment(0)], 0).Name.Should().BeNull();
        ParsedText.Plain.Filters.Should().BeEmpty();
    }

    [Fact]
    public void Body_nodes_cut_off_from_the_entry_of_a_loop__are_unreachable()
    {
        var document = Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"l","type":"loop","body":{"nodes":[{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"}],"edges":[{"from":"b","to":"c"},{"from":"c","to":"b"}]}}""",
            """{"from":"begin","to":"l"}""");

        new CanvasValidator(AgentCatalog.Create(_log)).Validate(document).Where(issue => issue.Code == CanvasIssueCodes.NodeUnreachable).Select(issue => issue.NodeId)
            .Should().BeEquivalentTo(["b", "c"]);
    }

    [Fact]
    public void An_error_edge_of_a_node_whose_policy_is_malformed__is_refused_as_well()
    {
        var issues = new CanvasValidator(AgentCatalog.Create(_log)).Validate(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"onError":{"action":"branch","retries":-1}}},{"id":"h","type":"message"}""",
            """{"from":"begin","to":"m"},{"from":"m","port":"error","to":"h"}"""));

        issues.Select(issue => issue.Code).Should().Contain([CanvasIssueCodes.ErrorPolicyInvalid, CanvasIssueCodes.EdgePortUnknown]);
    }

    [Theory]
    [InlineData("string", "\"x\"", true)]
    [InlineData("number", "1.5", true)]
    [InlineData("boolean", "true", true)]
    [InlineData("object", "{}", true)]
    [InlineData("array", "[]", true)]
    [InlineData("string", "null", true)]
    [InlineData("boolean", "\"yes\"", false)]
    [InlineData("array", "{}", false)]
    public void A_conversation_variable_s_default__fits_its_type(string type, string value, bool fits)
    {
        var issues = new CanvasValidator(AgentCatalog.Create(_log)).Validate(Stubs.Agent($$"""{"conversation":[{"key":"v","type":"{{type}}","default":{{value}}}]}""", """{"id":"begin","type":"begin"}""", string.Empty));

        issues.Any(issue => issue.Code == CanvasIssueCodes.VariableInvalid).Should().Be(!fits);
    }

    [Fact]
    public async Task A_node_built_without_its_definition__is_given_empty_inputs()
    {
        var context = new FakeWorkflowContext();
        var executor = new Bare("bare:n", "n");

        await executor.HandleAsync(new NodeActivation("begin", CanvasEdge.DefaultPort, 1), context, Cancellation);

        executor.Seen!.Value.GetRawText().Should().Be("{}");
        context.Messages.Should().ContainSingle().Which.Should().Be(new NodeActivation("n", CanvasEdge.DefaultPort, 2));
    }

    private sealed record OtherCondition : ConditionNode;

    private sealed class Bare(string executorId, string nodeId) : NodeExecutor(executorId, nodeId)
    {
        public JsonElement? Seen { get; private set; }

        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            Seen = execution.Inputs;
            execution.Attempt.Should().Be(1);
            execution.Run.Should().BeNull();
            execution.Activation.Step.Should().Be(1);
            return new(NodeResult.Default);
        }
    }
}
