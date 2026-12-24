using System.Text.Json;
using Prism.Agents.Definition;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.1: the agent definition and its builder (design 04, section 2; AGT-1).</summary>
[Trait("Category", "Unit")]
public sealed class AgentDefinitionTests
{
    private sealed record Resolution(string Summary, bool Refunded);

    [Fact]
    public void The_builder_yields_the_definition_given()
    {
        var provider = new FakeContextProvider();
        var definition = new AgentBuilder("support")
            .WithVersion("7")
            .WithDescription("Resolves order problems.")
            .WithInstructions("You resolve order problems.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .WithFallback("openai/gpt-5", "ollama/llama4")
            .WithParameters(p => p with { Temperature = 0.2f, MaxOutputTokens = 800 })
            .AddTool(Agents.FindOrder, ToolRisk.ReadOnly)
            .AddTool(Agents.Refund, ToolRisk.Destructive, tool => tool.Timeout = TimeSpan.FromSeconds(20))
            .AddContextProvider(provider)
            .RequireApproval(rule => rule.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads").ExpiresAfter(TimeSpan.FromHours(4)))
            .WithLimits(limits => limits with { MaxSteps = 12 })
            .WithOutput<Resolution>()
            .Build();

        (definition.Name, definition.Version, definition.Description, definition.Instructions).Should()
            .Be(("support", "7", "Resolves order problems.", "You resolve order problems."));
        definition.Model.Should().Be(new ModelTarget.Model(new ModelRef("anthropic", "claude-sonnet-5-5")));
        definition.FallbackModels.Should().Equal(new ModelRef("openai", "gpt-5"), new ModelRef("ollama", "llama4"));
        (definition.Parameters.Temperature, definition.Parameters.MaxOutputTokens).Should().Be((0.2f, 800));
        definition.Tools.Select(t => (t.Name, t.Descriptor.Risk)).Should().Equal(("find_order", ToolRisk.ReadOnly), ("refund_order", ToolRisk.Destructive));
        definition.Tools[1].Descriptor.Timeout.Should().Be(TimeSpan.FromSeconds(20));
        definition.Tools[0].Function.Should().BeSameAs(Agents.FindOrder);
        definition.Context.Providers.Should().Equal(provider);
        definition.Approvals.Rules.Should().ContainSingle().Which.Should().Be(new ApprovalRule
        {
            MinimumRisk = ToolRisk.Destructive,
            Approvers = ["group:support-leads"],
            Expiry = TimeSpan.FromHours(4),
        });
        definition.Limits.Should().Be(RunLimits.Default with { MaxSteps = 12 });
        definition.Output!.Name.Should().Be(nameof(Resolution));
        definition.Output.Mode.Should().Be(OutputMode.Native);
        definition.Output.Schema.GetProperty("properties").TryGetProperty("summary", out _).Should().BeTrue();
    }

    [Fact]
    public void A_route_or_a_target_can_be_the_model()
    {
        Agents.Support().UseRoute("fast").Build().Model.Should().Be(new ModelTarget.Route("fast"));
        Agents.Support().UseModel(new ModelTarget.Default(ModelKind.Chat)).Build().Model.Should().Be(new ModelTarget.Default(ModelKind.Chat));
    }

    [Fact]
    public void A_definition_is_immutable_and_equal_by_value()
    {
        AgentDefinition Make() => Agents.Support()
            .WithParameters(p => p with { Additional = new Dictionary<string, JsonElement> { ["top_k"] = JsonElement.Parse("40") } })
            .AddTool(Agents.FindOrder, ToolRisk.ReadOnly)
            .WithOutput("answer", JsonElement.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}"""), OutputMode.Validated)
            .RequireApproval(rule => rule.ForTool("find_order").AssignTo("user:ana"))
            .Build();

        var first = Make();
        var second = Make();
        second.Should().Be(first);
        second.GetHashCode().Should().Be(first.GetHashCode());
        (first with { Instructions = "Other." }).Should().NotBe(first);

        var fallbacks = new[] { new ModelRef("a", "b") };
        var tools = new List<ToolBinding>(first.Tools);
        var changed = first with { FallbackModels = fallbacks, Tools = tools };
        fallbacks[0] = new ModelRef("x", "y");
        tools.Clear();
        changed.FallbackModels.Should().Equal([new ModelRef("a", "b")], "the definition keeps a copy of what it was given");
        changed.Tools.Should().ContainSingle();
        ((IList<ToolBinding>)changed.Tools).IsReadOnly.Should().BeTrue();
    }

    [Fact]
    public void Every_option_has_the_default_of_design_04_section_2()
    {
        var definition = new AgentDefinition { Name = "support", Instructions = "Help.", Model = new ModelRef("scripted", "helper") };
        definition.Version.Should().BeNull();
        definition.Description.Should().BeNull();
        definition.FallbackModels.Should().BeEmpty();
        definition.Parameters.Should().Be(new ModelParameters());
        definition.Tools.Should().BeEmpty();
        definition.Approvals.Should().Be(ApprovalPolicy.None);
        definition.Output.Should().BeNull();
        definition.Limits.Should().Be(RunLimits.Default);
        definition.Context.Providers.Should().BeEmpty();
        new AgentBuilder("support").WithInstructions("Help.").UseModel("scripted/helper").Build().Should().Be(definition);
    }

    [Fact]
    public void Build_without_a_model_fails()
    {
        var build = () => new AgentBuilder("support").WithInstructions("Help.").Build();
        var error = build.Should().Throw<AgentConfigurationException>().Which;
        error.Agent.Should().Be("support");
        error.Errors.Should().ContainSingle().Which.Setting.Should().Be("Model");
        error.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
    }

    [Fact]
    public void Model_parameters_are_overridden_field_by_field()
    {
        var agent = new ModelParameters { Temperature = 0.2f, TopP = 0.9f, Additional = new Dictionary<string, JsonElement> { ["a"] = JsonElement.Parse("1"), ["b"] = JsonElement.Parse("2") } };
        var run = agent.OverriddenBy(new ModelParameters { Temperature = 0.7f, Seed = 3, Additional = new Dictionary<string, JsonElement> { ["b"] = JsonElement.Parse("5") } });
        (run.Temperature, run.TopP, run.Seed).Should().Be((0.7f, 0.9f, 3L));
        run.Additional.ToDictionary(p => p.Key, p => p.Value.GetInt32()).Should().BeEquivalentTo(new Dictionary<string, int> { ["a"] = 1, ["b"] = 5 });
        agent.OverriddenBy(null).Should().BeSameAs(agent);
        new ModelParameters { StopSequences = ["x"] }.Should().Be(new ModelParameters { StopSequences = ["x"] });
        new ModelParameters { StopSequences = ["x"] }.Should().NotBe(new ModelParameters());
    }

    private sealed class FakeContextProvider : Microsoft.Agents.AI.AIContextProvider
    {
        protected override ValueTask<Microsoft.Agents.AI.AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Microsoft.Agents.AI.AIContext());
    }
}
